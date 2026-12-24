using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TipCL.Core.Launcher;

public static class Servers
{
	public const string SERVER_FILE = "servers.json";

	public const string GAME_FILE = "servers.dat";

	private static string _server_path(Instance instance)
	{
		return instance.IsExternal
			? PPath.Join(ExternalInstances.StateDirectory(instance), "server-list", SERVER_FILE)
			: PPath.Join(instance.path, SERVER_FILE);
	}

	private static string _game_path(Instance instance)
	{
		return PPath.Join(instance.GameDataPath, GAME_FILE);
	}

	private static bool PyIsDigit(string s)
	{
		if (s.Length > 0)
		{
			return s.All(char.IsDigit);
		}
		return false;
	}

	public static (string host, long port) _split_addr(object ip, object port = null)
	{
		string text = Py.SS(ip);
		long num;
		if (port == null || port is string { Length: 0 })
		{
			num = 25565L;
		}
		else
		{
			try
			{
				num = Py.Int(port);
			}
			catch (Exception ex) when (ex is TypeError || ex is ValueError)
			{
				num = 25565L;
			}
		}
		if (1 > num || num > 65535)
		{
			num = 25565L;
		}
		if (text.Contains(":"))
		{
			int num2 = text.LastIndexOf(':');
			string text3 = text.Substring(0, num2);
			string text4 = text.Substring(num2 + 1);
			if (text3.Length > 0 && (!text3.Contains(":") || (text3.StartsWith("[") && text3.EndsWith("]"))) && PyIsDigit(text4))
			{
				long num3;
				try
				{
					num3 = Py.Int(text4);
				}
				catch (Exception)
				{
					num3 = -1L;
				}
				if (1 <= num3 && num3 <= 65535)
				{
					return (host: UnwrapHost(text3), port: (num == 25565) ? num3 : num);
				}
			}
		}
		return (host: UnwrapHost(text), port: num);
	}

	private static string UnwrapHost(string host) =>
		host.Length > 2 && host[0] == '[' && host[^1] == ']' && host.Contains(':') ? host[1..^1] : host;

	public static string FormatAddress(string host, long port, bool omitDefaultPort = false)
	{
		host = UnwrapHost(host);
		if (host.Contains(':')) host = "[" + host + "]";
		return omitDefaultPort && port == 25565 ? host : host + ":" + port.ToString(CultureInfo.InvariantCulture);
	}

	private static List<object> _read_json_rows(Instance instance)
	{
		string path = _server_path(instance);
		// Old TipCL notes are unambiguous only when the original root is itself this profile's game directory.
		// Migrate those notes on the next edit; never write into the original launcher's sidecar.
		if (instance.IsExternal && !LocalFs.IsFile(path) && LauncherDiscovery.SamePath(instance.GameDataPath, instance.path))
			path = PPath.Join(instance.path, SERVER_FILE);
		return (Utils.ReadJson(path, new List<object>()) as List<object>) ?? new List<object>();
	}

	private static string AddrKey(string h, long p)
	{
		return h + "\0" + p;
	}

	private static List<object> _read_servers(Instance instance)
	{
		List<object> list = Terracotta.ReadGameServers(_game_path(instance));
		List<object> list2 = _read_json_rows(instance);
		if (list.Count > 0 || LocalFs.IsFile(_game_path(instance)))
		{
			Dictionary<string, PyDict> dictionary = new Dictionary<string, PyDict>();
			foreach (object item in list2)
			{
				if (item is PyDict pyDict)
				{
					var (h, p) = _split_addr(Py.Or(pyDict["ip"], ""), pyDict["port"]);
					dictionary[AddrKey(h, p)] = pyDict;
				}
			}
			List<object> list3 = new List<object>();
			{
				foreach (PyDict item2 in list)
				{
					var (text, num) = _split_addr(Py.Or(item2["ip"], ""));
					if (!dictionary.TryGetValue(AddrKey(text, num), out var value))
					{
						value = new PyDict();
					}
					list3.Add(GameServerFile.Carry(item2, PyDict.Of("name", Py.Or(item2["name"], value["name"], text), "ip", text, "port", num, "icon", Py.Or(value["icon"], ""), "description", Py.Or(value["description"], ""), "hidden", Py.Truthy(item2["hidden"]))));
				}
				return list3;
			}
		}
		return list2.Where((object r) => r is PyDict).ToList();
	}

	private static void _write_servers(Instance instance, List<object> servers)
	{
		string gameFile = _game_path(instance);
		string notesFile = _server_path(instance);
		List<object> list = new List<object>();
		List<object> list2 = new List<object>();
		foreach (object server in servers)
		{
			if (server is PyDict pyDict)
			{
				var (text, num) = _split_addr(Py.Or(pyDict["ip"], ""), pyDict["port"]);
				if (text.Length != 0)
				{
					PyDict pyDict2 = new PyDict(pyDict);
					pyDict2["ip"] = text;
					pyDict2["port"] = num;
					list2.Add(pyDict2);
					list.Add(GameServerFile.Carry(pyDict, PyDict.Of("name", Py.Or(pyDict["name"], text), "ip", FormatAddress(text, num, omitDefaultPort: true), "hidden", (long)(Py.Truthy(pyDict["hidden"]) ? 1 : 0))));
				}
			}
		}
		Terracotta.WriteGameServers(gameFile, list);
		Utils.WriteJson(notesFile, list2);
	}

	public static List<object> ListServers(Instance instance)
	{
		List<object> list = _read_servers(instance);
		List<object> list2 = new List<object>();
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i] is PyDict s)
			{
				list2.Add(_normalize(s, i));
			}
		}
		return list2;
	}

	private static PyDict _normalize(PyDict s, long index = 0L)
	{
		var (text, num) = _split_addr(Py.Or(s["ip"], ""), s["port"]);
		return PyDict.Of("name", Py.Str(Py.Or(s["name"], text, "服务器 #" + (index + 1))), "ip", text, "port", num, "icon", Py.Str(s.Get("icon", "")), "description", Py.Str(s.Get("description", "")), "hidden", Py.Truthy(s.Get("hidden", false)), "index", index);
	}

	public static PyDict GetServer(Instance instance, long index)
	{
		foreach (PyDict item in ListServers(instance))
		{
			if (Py.Eq(item["index"], index))
			{
				return item;
			}
		}
		return null;
	}

	private static string StripStr(object v, string attr = "strip")
	{
		return Py.Strip(Py.AsStr(v, attr));
	}

	public static PyDict AddServer(Instance instance, object name, object ip, object port = null, object description = null, object icon = null)
	{
		description = description ?? "";
		icon = icon ?? "";
		if (!Py.Truthy(ip) || StripStr(ip).Length == 0)
		{
			throw new ServerError("服务器地址不能为空");
		}
		long num = (Py.Truthy(port) ? Py.Int(port) : 25565);
		if (num < 1 || num > 65535)
		{
			throw new ServerError("端口号必须在 1-65535 之间");
		}
		List<object> list = _read_servers(instance);
		PyDict pyDict = PyDict.Of("name", StripStr(Py.Or(name, ip)), "ip", StripStr(ip), "port", num, "icon", icon, "description", StripStr(description));
		list.Add(pyDict);
		_write_servers(instance, list);
		return _normalize(pyDict, list.Count - 1);
	}

	private static long IndexArg(object index)
	{
		if (index is bool flag)
		{
			return flag ? 1 : 0;
		}
		if (index is long)
		{
			return (long)index;
		}
		if (index is double a)
		{
			return (long)Math.Ceiling(a);
		}
		throw new TypeError("'<' not supported between instances of '" + Py.TypeName(index) + "' and 'int'");
	}

	private static void CheckCurrent(PyDict row, PyDict? expected)
	{
		if (expected == null) return;
		var actual = _normalize(row);
		foreach (string key in new[] { "name", "ip", "port", "description" })
			if (!Py.Eq(actual.Get(key), expected.Get(key)))
				throw new ServerError(I18nCore.Tr("服务器列表已变化，请重新选择服务器。"));
	}

	public static PyDict UpdateServer(Instance instance, object index, PyDict kwargs)
		=> UpdateServer(instance, index, kwargs, null);

	public static PyDict UpdateServer(Instance instance, object index, PyDict kwargs, PyDict? expected)
	{
		List<object> list = _read_servers(instance);
		long num = IndexArg(index);
		bool flag;
		if (!(index is double num2))
		{
			if (num < 0)
			{
				goto IL_0050;
			}
			flag = num >= list.Count;
		}
		else
		{
			if (num2 < 0.0)
			{
				goto IL_0050;
			}
			flag = num2 >= (double)list.Count;
		}
		if (!flag)
		{
			if (index is double)
			{
				throw new TypeError("list indices must be integers or slices, not float");
			}
			if (!(list[(int)num] is PyDict pyDict))
			{
				throw new ServerError(Py.Fmt("服务器数据损坏: {0}", index));
			}
			CheckCurrent(pyDict, expected);
			kwargs = kwargs ?? new PyDict();
			if (kwargs.ContainsKey("name"))
			{
				pyDict["name"] = Py.Strip(Py.Str(kwargs["name"]));
			}
			if (kwargs.ContainsKey("ip"))
			{
				string text = Py.Strip(Py.Str(kwargs["ip"]));
				if (text.Length == 0)
				{
					throw new ServerError("服务器地址不能为空");
				}
				pyDict["ip"] = text;
			}
			if (kwargs.ContainsKey("port"))
			{
				long num3 = Py.Int(kwargs["port"]);
				if (num3 < 1 || num3 > 65535)
				{
					throw new ServerError("端口号必须在 1-65535 之间");
				}
				pyDict["port"] = num3;
			}
			if (kwargs.ContainsKey("description"))
			{
				pyDict["description"] = Py.Strip(Py.Str(kwargs["description"]));
			}
			if (kwargs.ContainsKey("icon"))
			{
				pyDict["icon"] = Py.Str(kwargs["icon"]);
			}
			if (kwargs.ContainsKey("hidden"))
			{
				pyDict["hidden"] = Py.Truthy(kwargs["hidden"]);
			}
			_write_servers(instance, list);
			return _normalize(pyDict, num);
		}
		goto IL_0050;
		IL_0050:
		throw new ServerError(Py.Fmt("服务器索引 {0} 不存在", index));
	}

	public static void DeleteServer(Instance instance, object index)
		=> DeleteServer(instance, index, null);

	public static void DeleteServer(Instance instance, object index, PyDict? expected)
	{
		List<object> list = _read_servers(instance);
		long num = IndexArg(index);
		bool flag;
		if (!(index is double num2))
		{
			if (num < 0)
			{
				goto IL_0050;
			}
			flag = num >= list.Count;
		}
		else
		{
			if (num2 < 0.0)
			{
				goto IL_0050;
			}
			flag = num2 >= (double)list.Count;
		}
		if (!flag)
		{
			if (index is double)
			{
				throw new TypeError("list indices must be integers or slices, not float");
			}
			if (expected != null) CheckCurrent((PyDict)list[(int)num], expected);
			list.RemoveAt((int)num);
			_write_servers(instance, list);
			return;
		}
		goto IL_0050;
		IL_0050:
		throw new ServerError(Py.Fmt("服务器索引 {0} 不存在", index));
	}

	public static long ImportServersTxt(Instance instance, object text0)
	{
		string s = Py.AsStr(text0, "splitlines");
		long num = 0L;
		List<object> list = _read_servers(instance);
		HashSet<string> hashSet = new HashSet<string>();
		foreach (object item2 in list)
		{
			if (item2 is PyDict pyDict)
			{
				var (host, port) = _split_addr(pyDict.Get("ip", ""), pyDict.Get("port"));
				hashSet.Add(AddrKey(host, port));
			}
		}
		foreach (string item3 in Py.SplitLines(s))
		{
			string text1 = Py.Strip(item3);
			if (text1.Length == 0 || text1.StartsWith("#"))
			{
				continue;
			}
			string text2;
			string text3;
			if (text1.Contains("\t"))
			{
				int num2 = text1.IndexOf('\t');
				text2 = Py.Strip(text1.Substring(0, num2));
				text3 = Py.Strip(text1.Substring(num2 + 1));
			}
			else
			{
				text2 = "";
				text3 = text1;
			}
			var (s2, num4) = _split_addr(text3);
			if (s2.Length != 0)
			{
				string item = AddrKey(s2, num4);
				if (!hashSet.Contains(item))
				{
					list.Add(PyDict.Of("name", (text2.Length > 0) ? text2 : s2, "ip", s2, "port", num4));
					hashSet.Add(item);
					num++;
				}
			}
		}
		if (num > 0)
		{
			_write_servers(instance, list);
		}
		return num;
	}

	public static string ExportServersTxt(Instance instance)
	{
		List<object> list = ListServers(instance);
		List<string> list2 = new List<string>
		{
			"# TipCL 服务器列表导出",
			"# 共 " + list.Count + " 个服务器",
			""
		};
		foreach (PyDict item in list)
		{
			string text = Py.Str(item["name"]);
			string text2 = Py.Str(item["ip"]);
			string address = FormatAddress(text2, Py.Int(item["port"]));
			if (text.Length > 0 && text != text2)
			{
				list2.Add(text + "\t" + address);
			}
			else
			{
				list2.Add(address);
			}
		}
		return string.Join("\n", list2);
	}
}
