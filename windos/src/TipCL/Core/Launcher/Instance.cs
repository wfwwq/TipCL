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
		: this(Instances.ResolveName(name ?? Config.CONFIG.Get("default_instance", "")))
	{
	}

	// A lookup may fall back to the game root. A new, explicitly named child must not.
	private Instance(string resolvedName)
	{
		name = resolvedName.Length > 0 ? resolvedName : Instances.RootName();
		path = Instances.GetInstancePath(this.name);
		is_root = new PPath(path).Equals(new PPath(Config.CONFIG.instances_dir).Resolve());
	}

	// Explicit lookup must preserve the name, even if the instance was removed.
	internal static Instance LookupNamed(object name) => new Instance(Py.SS(name));

	internal static Instance CreateNamed(object name, PyDict meta = null)
	{
		var instance = new Instance(Py.SS(name));
		if (instance.is_root)
			throw new InstanceError(Py.Fmt("实例 {0} 已存在。", instance.name));
		instance.Create(meta);
		return instance;
	}

	public void Create(PyDict meta = null)
	{
		if (is_root)
		{
			EnsureStandardDirs();
			if (!LocalFs.IsFile(Meta_Path))
			{
				Utils.WriteJson(Meta_Path, NewMeta(meta));
			}
			return;
		}
		if (LocalFs.IsDir(path))
		{
			throw new InstanceError(Py.Fmt("实例 {0} 已存在。", name));
		}
		Utils.EnsureDir(path);
		string[] sTANDARD_DIRS = Instances._STANDARD_DIRS;
		foreach (string text in sTANDARD_DIRS)
		{
			Utils.EnsureDir(PPath.Join(path, text));
		}
		Utils.WriteJson(Meta_Path, NewMeta(meta));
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
		if (gone && Py.Eq(Config.CONFIG.Get("default_instance"), name))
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
		PyDict meta = Meta();
		meta["name"] = new_name;
		bool directory = LocalFs.IsDir(path);
		void Move(string from, string to)
		{
			if (directory) Directory.Move(PPath.Abs(from), PPath.Abs(to));
			else File.Move(PPath.Abs(from), PPath.Abs(to));
		}
		Move(path, instancePath);
		try { Utils.WriteJson(PPath.Join(instancePath, ".instance.json"), meta); }
		catch
		{
			// Do not publish the new selection or leave the original folder hidden after a failed metadata update.
			Move(instancePath, path);
			throw;
		}
		if (Py.Eq(Config.CONFIG.Get("default_instance"), name))
		{
			Config.CONFIG.Set("default_instance", new_name);
			Config.CONFIG.Save();
		}
		name = Py.Str(new_name);
		path = instancePath;
	}

	private PyDict NewMeta(PyDict meta)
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

	public bool HasVersion(string version_id)
	{
		return LocalFs.IsFile(PPath.Join(VersionsDir(), version_id, version_id + ".json"));
	}
}
