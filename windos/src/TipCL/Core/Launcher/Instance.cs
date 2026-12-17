using System;
using System.Collections.Generic;
using System.IO;

namespace TipCL.Core.Launcher;

public class Instance
{
	public string name;

	public string path;

	public bool is_root;

	private string Meta_Path => PPath.Join(path, ".instance.json");

	public Instance(object name = null)
	{
		if (name == null)
		{
			name = Config.CONFIG.Get("default_instance", "");
		}
		string text = Instances.ResolveName(name);
		this.name = ((text.Length > 0) ? text : Instances.RootName());
		path = Instances.GetInstancePath(this.name);
		is_root = new PPath(path).Equals(new PPath(Config.CONFIG.instances_dir).Resolve());
	}

	public void Create(PyDict meta = null)
	{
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
		foreach (string subdir in Instances._STANDARD_DIRS)
			Utils.EnsureDir(PPath.Join(path, subdir));
		Utils.WriteJson(PPath.Join(path, ".instance.json"), NewMeta(name, meta));
	}

	internal static Instance CreateNamed(string name, PyDict meta = null)
	{
		if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name == Instances.RootName())
			throw new InstanceError(I18nCore.Tr("请指定新的子实例名称。"));
		string dest = Instances.GetInstancePath(name);
		if (LocalFs.Exists(dest)) throw new InstanceError(Py.Fmt("实例 {0} 已存在。", name));
		string staging = Path.Combine(Path.GetDirectoryName(dest), ".create-" + Guid.NewGuid().ToString("N"));
		string content = Path.Combine(staging, "content");
		try
		{
			Initialize(content, name, meta);
			Directory.Move(content, dest);
			return new Instance(name);
		}
		finally { Utils.RemoveTree(staging); }
	}

	public void Delete()
	{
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
			string why = (left.Value.error is UnauthorizedAccessException) ? "拒绝访问(可能是权限不足,或文件被别的程序占用)" : (left.Value.error is IOException) ? "文件正被其他程序占用" : left.Value.error.Message;
			throw new InstanceError(Py.Fmt("实例 {0} 没有删干净:{1}\n卡住的位置:{2}\n请先关掉正在运行的游戏和占用这些文件的程序(资源管理器预览、同步盘、杀毒软件),再重试;如果这个文件夹是以管理员身份创建的,请用管理员身份运行 TipCL 再删。", name, why, left.Value.path));
		}
	}

	public void Rename(object new_name)
	{
		if (is_root)
		{
			throw new InstanceError("游戏目录不能重命名，请到设置里改「游戏目录」。");
		}
		string instancePath = Instances.GetInstancePath(new_name);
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
		object obj = Utils.ReadJson(Meta_Path, new PyDict());
		if (!Py.Truthy(obj))
		{
			return new PyDict();
		}
		return (obj as PyDict) ?? new PyDict();
	}

	public void SetMeta(string key, object value)
	{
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
		if (Py.Truthy(Config.CONFIG.Get("shared_libraries")) && PrivateClient) return PPath.Join(path, "libraries");
		return Config.CONFIG.LibrariesDir(path);
	}

	public string AssetsDir()
	{
		if (Py.Truthy(Config.CONFIG.Get("shared_assets")) && PrivateClient) return PPath.Join(path, "assets");
		return Config.CONFIG.AssetsDir(path);
	}

	public void EnsureStandardDirs()
	{
		string[] sTANDARD_DIRS = Instances._STANDARD_DIRS;
		foreach (string text in sTANDARD_DIRS)
		{
			Utils.EnsureDir(PPath.Join(path, text));
		}
	}

	public List<object> InstalledIds()
	{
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
		return Utils.ReadJson(PPath.Join(VersionsDir(), version_id, version_id + ".json"));
	}

	// Older builds published the JSON before the client JAR. Follow inherited clients,
	// but never accept a missing payload or loop as an installed parent.
	public bool IsVersionComplete(string version_id)
	{
		var pending = new Queue<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		pending.Enqueue(version_id);
		while (pending.Count > 0)
		{
			string id = pending.Dequeue();
			if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
			Utils.SafeVersionId(id);
			if (VersionJson(id) is not PyDict json) continue;
			if (LocalFs.IsFile(PPath.Join(VersionsDir(), id, id + ".jar"))) return true;
			if (json.Get("jar") is string jar) pending.Enqueue(jar);
			if (json.Get("inheritsFrom") is string parent) pending.Enqueue(parent);
		}
		return false;
	}

	public bool HasVersion(string version_id)
	{
		return LocalFs.IsFile(PPath.Join(VersionsDir(), version_id, version_id + ".json"));
	}
}
