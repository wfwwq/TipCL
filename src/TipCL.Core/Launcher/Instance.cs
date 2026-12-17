// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/Instance.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.Collections.Generic;
using System.IO;

namespace TipCL.Core.Launcher;

public class Instance
{
	public string name;

	public string path;

	public bool is_root;

	// Never reinterpret a stale external instance as a managed folder after detach.
	internal readonly string ExternalId;
	public bool IsExternal => ExternalId != null;
	internal PyDict External => ExternalInstances.RequireLink(this);

	public string GameDataPath => IsExternal
		? ExternalInstances.GameDirectory(this, External.Get("version")) : path;

	private string Meta_Path => PPath.Join(path, ".instance.json");

	public Instance(object name = null)
	{
		if (name == null)
		{
			name = Config.CONFIG.Get("default_instance", "");
		}
		string text = Instances.ResolveName(name);
		this.name = ((text.Length > 0) ? text : Instances.RootName());
		var link = this.name == Instances.RootName() ? null : ExternalInstances.Find(this.name);
		ExternalId = link?.Get("id") as string;
		path = Instances.GetInstancePath(this.name, link);
		is_root = new PPath(path).Equals(new PPath(Config.CONFIG.instances_dir).Resolve());
	}

	public void Create(PyDict meta = null)
	{
		ExternalInstances.RequireManaged(this);
		if (is_root)
		{
			EnsureStandardDirs();
			if (!LocalFs.IsFile(Meta_Path))
			{
				Utils.WriteJson(Meta_Path, NewMeta(name, meta));
			}
			return;
		}
		if (LocalFs.IsDir(path))
		{
			throw new InstanceError(Py.Fmt("实例 {0} 已存在。", name));
		}
		Initialize(path, name, meta);
	}

	private static void Initialize(string path, string name, PyDict meta)
	{
		Utils.EnsureDir(path);
		string[] sTANDARD_DIRS = Instances._STANDARD_DIRS;
		foreach (string text in sTANDARD_DIRS)
		{
			Utils.EnsureDir(PPath.Join(path, text));
		}
		Utils.WriteJson(PPath.Join(path, ".instance.json"), NewMeta(name, meta));
	}

	// The approved name also identifies the AI undo checkpoint. Never silently pick a new
	// name, resolve a missing child to a single-root game, or expose a partial instance.
	internal static Instance CreateCopy(string name, PyDict meta, Action<string> copy)
	{
		if (Instances.UniqueInstanceName(name) != name)
			throw new InstanceError(I18nCore.Tr("目标实例已变更，请重新确认。"));
		string dest = Instances.GetInstancePath(name, null);
		SaveSafety.RejectLink(dest);
		string staging = Path.Combine(Path.GetDirectoryName(dest)!, ".clone-" + Guid.NewGuid().ToString("N"));
		string content = Path.Combine(staging, "content");
		Directory.CreateDirectory(content);
		try
		{
			copy(content);
			Initialize(content, name, meta);
			if (Instances.UniqueInstanceName(name) != name)
				throw new InstanceError(I18nCore.Tr("目标实例已变更，请重新确认。"));
			Directory.Move(content, dest);
			return new Instance(name);
		}
		finally
		{
			Utils.RemoveTree(staging);
		}
	}

	public void Delete()
	{
		if (IsExternal) { ExternalInstances.Detach(this); return; }
		if (is_root)
		{
			throw new InstanceError("游戏目录不能删除，请到「版本管理」里逐个卸载版本。");
		}
		if (!LocalFs.IsDir(path))
		{
			throw new InstanceError(Py.Fmt("实例 {0} 不存在。", name));
		}
		// 以前是 RemoveTree 静默吞错:只读的 .instance.json / 被占用的 config 删不掉时界面照样当成功,
		// 实例目录残留一半。现在清属性 + 重试,仍删不掉就把第一个卡住的位置和原因报出来。
		(string path, Exception error)? left = Utils.ForceRemoveTree(path);
		bool gone = !LocalFs.Exists(path);
		if (Py.Eq(Config.CONFIG.Get("default_instance"), name))
		{
			Config.CONFIG.Set("default_instance", "");
			Config.CONFIG.Save();
		}
		if (!gone && left.HasValue)
		{
			string why = (left.Value.error is UnauthorizedAccessException) ? I18nCore.Tr("拒绝访问(可能是权限不足,或文件被别的程序占用)") : (left.Value.error is IOException) ? I18nCore.Tr("文件正被其他程序占用") : left.Value.error.Message;
			throw new InstanceError(Py.Fmt(I18nCore.Tr("实例 {0} 没有删干净:{1}\n卡住的位置:{2}\n请先关掉正在运行的游戏和占用这些文件的程序(资源管理器预览、同步盘、杀毒软件),再重试;如果这个文件夹是以管理员身份创建的,请用管理员身份运行 TipCL 再删。"), name, why, left.Value.path));
		}
	}

	public void Rename(object new_name)
	{
		if (IsExternal)
		{
			ExternalInstances.Rename(this, Py.S(new_name));
			name = Py.S(new_name);
			return;
		}
		if (is_root)
		{
			throw new InstanceError("游戏目录不能重命名，请到设置里改「游戏目录」。");
		}
		if (ExternalInstances.Find(new_name) != null) throw new InstanceError(I18nCore.Tr("实例名称已被外部实例使用"));
		string instancePath = Instances.GetInstancePath(new_name, null);
		if (LocalFs.Exists(instancePath))
		{
			throw new InstanceError(Py.Fmt("实例 {0} 已存在。", new_name));
		}
		if (!LocalFs.Exists(path))
		{
			throw new FileNotFoundError("[Errno 2] No such file or directory: " + Py.Repr(path) + " -> " + Py.Repr(instancePath));
		}
		if (LocalFs.IsDir(path))
		{
			Directory.Move(PPath.Abs(path), PPath.Abs(instancePath));
		}
		else
		{
			File.Move(PPath.Abs(path), PPath.Abs(instancePath));
		}
		if (Py.Eq(Config.CONFIG.Get("default_instance"), name))
		{
			Config.CONFIG.Set("default_instance", new_name);
			Config.CONFIG.Save();
		}
		name = Py.Str(new_name);
		path = instancePath;
		SetMeta("name", new_name);
	}

	private static PyDict NewMeta(string name, PyDict meta)
	{
		PyDict pyDict = PyDict.Of("name", name, "mc_version", null, "modpack", null, "java", "自动选择");
		if (meta != null)
		{
			foreach (KeyValuePair<string, object> metum in meta)
			{
				pyDict[metum.Key] = metum.Value;
			}
		}
		return pyDict;
	}

	public PyDict Meta()
	{
		if (IsExternal) return External;
		object obj = Utils.ReadJson(Meta_Path, new PyDict());
		if (!Py.Truthy(obj))
		{
			return new PyDict();
		}
		return (obj as PyDict) ?? new PyDict();
	}

	public void SetMeta(string key, object value)
	{
		if (IsExternal) { ExternalInstances.SetMeta(this, key, value); return; }
		PyDict pyDict = Meta();
		pyDict[key] = value;
		Utils.WriteJson(Meta_Path, pyDict);
	}

	public string JavaPref()
	{
		object obj = Meta()["java"];
		if (obj == null)
		{
			return "自动选择";
		}
		string text = Py.Strip(Py.Str(obj));
		if (text == null || text.Length != 0)
		{
			switch (text)
			{
			case "自动选择":
			case "auto":
			case "default":
				break;
			default:
				return text;
			}
		}
		return "自动选择";
	}

	public void SetJavaPref(object value)
	{
		string text = Py.Strip(Py.S(value));
		if (text.Length == 0)
		{
			text = "自动选择";
		}
		if (text == "auto" || text == "default")
		{
			text = "自动选择";
		}
		SetMeta("java", text);
	}

	public string VersionsDir()
	{
		return PPath.Join(path, "versions");
	}

	// Never mix a locally imported client's executable dependencies with other
	// instances, even when sharing is enabled in the global settings.
	private bool PrivateClient => !is_root && Meta()["private_client"] is true;

	public string LibrariesDir()
	{
		if (IsExternal || (Py.Truthy(Config.CONFIG.Get("shared_libraries")) && PrivateClient)) return PPath.Join(path, "libraries");
		return Config.CONFIG.LibrariesDir(path);
	}

	public string AssetsDir()
	{
		if (IsExternal || (Py.Truthy(Config.CONFIG.Get("shared_assets")) && PrivateClient)) return PPath.Join(path, "assets");
		return Config.CONFIG.AssetsDir(path);
	}

	public void EnsureStandardDirs()
	{
		if (IsExternal) return;
		string[] sTANDARD_DIRS = Instances._STANDARD_DIRS;
		foreach (string text in sTANDARD_DIRS)
		{
			Utils.EnsureDir(PPath.Join(path, text));
		}
	}

	public List<object> InstalledIds()
	{
		if (IsExternal)
		{
			string id = Py.S(External.Get("version"));
			return HasVersion(id) ? new List<object> { id } : new List<object>();
		}
		List<object> list = new List<object>();
		foreach (string item in LocalFs.SortedChildren(VersionsDir()))
		{
			if (LocalFs.IsDir(item))
			{
				string text = new PPath(item).Name;
				if (LocalFs.IsFile(PPath.Join(item, text + ".json")))
				{
					list.Add(text);
				}
			}
		}
		return list;
	}

	public object VersionJson(string version_id)
	{
		if (IsExternal) return LauncherDiscovery.VersionJson(path, version_id);
		return Utils.ReadJson(PPath.Join(VersionsDir(), version_id, version_id + ".json"));
	}

	/// <summary>
	/// 版本是否**装完**：版本 json 在,而且客户端 jar 找得到 —— 自己的 <c>&lt;id&gt;.jar</c>,
	/// 或 <c>jar</c> / <c>inheritsFrom</c> 指向的父版本目录里的 jar(与 McLauncher._client_jar_path 同一套顺序)。
	/// 只认 json 会把「json 已落盘、jar 还没下完」的半成品当成已安装:安装器跳过补装,
	/// 启动时才报「客户端 jar 缺失」,用户除了重装没有别的出路。
	/// </summary>
	public bool IsVersionComplete(string version_id)
	{
		if (string.IsNullOrEmpty(version_id))
		{
			return false;
		}
		Queue<string> pending = new Queue<string>();
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		pending.Enqueue(version_id);
		while (pending.Count > 0)
		{
			string text = pending.Dequeue();
			if (string.IsNullOrEmpty(text) || !seen.Add(text))
			{
				continue;
			}
			PyDict pyDict = VersionJson(text) as PyDict;
			if (!Py.Truthy(pyDict))
			{
				return false;
			}
			if (LocalFs.IsFile(PPath.Join(VersionsDir(), text, text + ".jar")))
			{
				return true;
			}
			object obj = pyDict.Get("jar");
			object obj2 = pyDict.Get("inheritsFrom");
			if (!Py.Truthy(obj) && !Py.Truthy(obj2))
			{
				return false;
			}
			if (Py.Truthy(obj))
			{
				pending.Enqueue(Py.Str(obj));
			}
			if (Py.Truthy(obj2))
			{
				pending.Enqueue(Py.Str(obj2));
			}
		}
		return false;
	}

	/// <summary>
	/// 版本定义在不在。Installer 现在**最后一步**才写这个 json(见 Installer._install_json),
	/// 所以「json 在」本身就等于「这个版本装完了」,新装的版本不会再出现 json 在、jar 没有的半成品。
	/// 需要较真文件是否齐(装 loader 前补全父版本、启动前提示修复)的调用方用 <see cref="IsVersionComplete"/> ——
	/// 那是给老版本安装器留下的半成品准备的。
	/// </summary>
	public bool HasVersion(string version_id)
	{
		if (IsExternal && version_id != Py.S(External.Get("version"))) return false;
		return LocalFs.IsFile(PPath.Join(VersionsDir(), version_id, version_id + ".json"));
	}
}
