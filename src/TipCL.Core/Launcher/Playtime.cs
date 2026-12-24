// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/（M3-C0 搬运，仅改跨平台适配；Windows 专属 API 用 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using TipCL.Core.Launcher.Ai;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher;

public static class Playtime
{
	public const string PLAYTIME_FILE = "playtime.json";

	private static readonly object _lock = new object();

	private static string _path()
	{
		return PPath.Join(Utils.ROOT, "playtime.json");
	}

	private static PyDict _load()
	{
		// Only a missing file means no history. Never turn a temporarily unreadable or
		// interrupted history into an empty snapshot that the next game exit overwrites.
		lock (_lock)
		{
			byte[] bytes;
			try { bytes = File.ReadAllBytes(_path()); }
			catch (FileNotFoundException) { return PyDict.Of("instances", new PyDict()); }
			catch (DirectoryNotFoundException) { return PyDict.Of("instances", new PyDict()); }
			if (PyJson.Loads(Utils.DecodeUtf8Sig(bytes)) is not PyDict data)
				throw new InvalidDataException("playtime.json: expected a history object");
			if (data.Count == 0) data["instances"] = new PyDict();
			if (data.Get("instances") is not PyDict)
				throw new InvalidDataException("playtime.json: expected an instance map");
			return data;
		}
	}

	private static void _write_safe(PyDict data)
	{
		AiFs.WriteBytesAtomic(_path(), Encoding.UTF8.GetBytes(PyJson.Dumps(data, 2, ensureAscii: false)));
	}

	private static object Get(object d, string k, object dflt)
	{
		if (d is PyDict pyDict)
		{
			if (!pyDict.ContainsKey(k))
			{
				return dflt;
			}
			return pyDict[k];
		}
		throw new AttributeError("'" + Py.TypeName(d) + "' object has no attribute 'get'");
	}

	private static PyDict _ensure_instance(PyDict data, string instance_name)
	{
		PyDict pyDict = (PyDict)data.Req("instances");
		if (!pyDict.ContainsKey(instance_name))
		{
			pyDict[instance_name] = PyDict.Of("total", 0L, "versions", new PyDict(), "sessions", new List<object>());
		}
		return (PyDict)pyDict[instance_name];
	}

	private static object Add(object a, object b)
	{
		if (a is double || b is double)
		{
			return Py.Float(a) + Py.Float(b);
		}
		return Py.Int(a) + Py.Int(b);
	}

	public static void RecordSession(string instance_name, string version_id, long duration)
	{
		if (duration <= 0)
		{
			return;
		}
		lock (_lock)
		{
			PyDict data = _load();
			PyDict pyDict = _ensure_instance(data, instance_name);
			pyDict["total"] = Add(Get(pyDict, "total", 0L), duration);
			PyDict pyDict2 = (PyDict)Get(pyDict, "versions", new PyDict());
			pyDict2[version_id] = Add(Get(pyDict2, version_id, 0L), duration);
			pyDict["versions"] = pyDict2;
			List<object> list = (List<object>)Get(pyDict, "sessions", new List<object>());
			list.Add(PyDict.Of("start", (long)Math.Floor(Py.Time()) - duration, "duration", duration, "version", version_id));
			if (list.Count > 500)
			{
				list = list.Skip(list.Count - 500).ToList();
			}
			pyDict["sessions"] = list;
			_write_safe(data);
		}
	}

	public static PyDict GetPlaytime(object instance_name)
	{
		object obj = Get(Get(_load(), "instances", new PyDict()), Py.Str(instance_name), null);
		if (!Py.Truthy(obj))
		{
			return PyDict.Of("total", 0L, "versions", new PyDict(), "sessions", new List<object>());
		}
		return PyDict.Of("total", Get(obj, "total", 0L), "versions", Py.DictCtor(Get(obj, "versions", new PyDict())), "sessions", Py.ListCtor(Get(obj, "sessions", new List<object>())));
	}

	public static object GetAllPlaytime()
	{
		return Get(_load(), "instances", new PyDict());
	}

	public static object GetTotalPlaytime()
	{
		PyDict d = _load();
		object obj = 0L;
		object obj2 = Get(d, "instances", new PyDict());
		foreach (KeyValuePair<string, object> item in (obj2 as PyDict) ?? throw new AttributeError("'" + Py.TypeName(obj2) + "' object has no attribute 'values'"))
		{
			obj = Add(obj, Get(item.Value, "total", 0L));
		}
		return obj;
	}

	public static string FormatDuration(object seconds) => Modules.Duration.Format(seconds);

	public static void ClearPlaytime(object instance_name, object version_id)
	{
		lock (_lock)
		{
			PyDict pyDict = _load();
			PyDict pyDict2 = Get(pyDict, "instances", new PyDict()) as PyDict;
			if (!Py.Truthy(instance_name))
			{
				pyDict["instances"] = new PyDict();
			}
			else if (pyDict2 != null && pyDict2.ContainsKey(Py.Str(instance_name)))
			{
				string key = Py.Str(instance_name);
				if (Py.Truthy(version_id))
				{
					PyDict pyDict3 = (PyDict)pyDict2[key];
					PyDict pyDict4 = Py.DictCtor(Get(pyDict3, "versions", new PyDict()));
					string key2 = Py.Str(version_id);
					object b = 0L;
					if (pyDict4.ContainsKey(key2))
					{
						b = pyDict4[key2];
						pyDict4.Remove(key2);
					}
					object obj = Sub(Get(pyDict3, "total", 0L), b);
					pyDict3["total"] = ((Py.Cmp(0L, obj) >= 0) ? ((object)0L) : obj);
					pyDict3["versions"] = pyDict4;
					pyDict3["sessions"] = ((List<object>)Get(pyDict3, "sessions", new List<object>())).Where((object s) => !Py.Eq(Get(s, "version", null), version_id)).ToList();
				}
				else
				{
					pyDict2.Remove(key);
				}
			}
			_write_safe(pyDict);
		}
	}

	private static object Sub(object a, object b)
	{
		if (a is double || b is double)
		{
			return Py.Float(a) - Py.Float(b);
		}
		return Py.Int(a) - Py.Int(b);
	}
}
