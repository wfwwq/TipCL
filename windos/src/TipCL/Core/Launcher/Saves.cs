using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher;

public static partial class Saves
{
	internal static string _game_dir(Instance instance, object version_id)
	{
		if (Py.Truthy(version_id))
		{
			return VersionSettings.GameDir(instance, version_id);
		}
		return instance.path;
	}

	public static List<object> ListSaves(Instance instance, object version_id = null)
	{
		using var serviceLease = Modules.Hold(Modules.Saves);
		string text = PPath.Join(_game_dir(instance, version_id), "saves");
		if (!LocalFs.IsDir(text))
		{
			return new List<object>();
		}
		try { RecoverInterruptedRestores(text); } catch (Exception) { }
		List<object> list = new List<object>();
		foreach (string item in LocalFs.Children(text))
		{
			string name = new PPath(item).Name;
			if (LocalFs.IsDir(item) && !name.StartsWith("."))
			{
				string text2 = PPath.Join(item, "icon.png");
				list.Add(PyDict.Of("name", name, "path", item, "icon", LocalFs.IsFile(text2) ? text2 : "", "bytes", _dir_size(item), "mtime", LocalFs.MTimeInt(item)));
			}
		}
		return Modules.SaveCatalog.Worlds(list);
	}

	public static void DeleteSave(Instance instance, object name, object version_id = null)
	{
		string text = _safe_child(PPath.Join(_game_dir(instance, version_id), "saves"), name);
		if (!LocalFs.Exists(text))
		{
			throw new SaveError(Py.Fmt("存档不存在: {0}", name));
		}
		Utils.RemoveTree(text);
	}

	public static string OpenSave(Instance instance, object name, object version_id = null)
	{
		string text = PPath.Join(_game_dir(instance, version_id), "saves", Py.Str(name));
		if (!LocalFs.IsDir(text))
		{
			throw new SaveError(Py.Fmt("存档不存在: {0}", name));
		}
		Crash.OpenPath(text);
		return text;
	}

	public static string InstallDatapackIntoSave(Instance instance, object filename, object save_name, object version_id = null)
	{
		PPath pPath = new PPath(PPath.Join(instance.path, "datapacks", Py.Str(filename))).Resolve();
		PPath other = new PPath(PPath.Join(instance.path, "datapacks")).Resolve();
		if (!pPath.Parent.Equals(other) || !pPath.IsFile())
		{
			throw new SaveError(Py.Fmt("数据包不存在: {0}", filename));
		}
		string text = _safe_child(PPath.Join(_game_dir(instance, version_id), "saves"), save_name);
		string text2 = PPath.Join(text, "datapacks");
		Utils.EnsureDir(text2);
		string text3 = PPath.Join(text2, pPath.Name);
		LocalFs.Copy2(pPath.ToString(), text3);
		return text3;
	}

	public static List<object> ListMedia(Instance instance, object kind, object version_id = null)
	{
		string text;
		string[] source;
		switch (kind as string)
		{
		case "screenshots":
			text = "screenshots";
			source = new string[3] { ".png", ".jpg", ".jpeg" };
			break;
		case "crash-reports":
			text = "crash-reports";
			source = new string[1] { ".txt" };
			break;
		case "logs":
			text = "logs";
			source = new string[3] { ".log", ".gz", ".txt" };
			break;
		default:
			if (kind is PyDict || kind is List<object>)
			{
				throw new TypeError("unhashable type: '" + Py.TypeName(kind) + "'");
			}
			throw new SaveError(Py.Fmt("未知类型: {0}", kind));
		}
		string text2 = PPath.Join(_game_dir(instance, version_id), text);
		if (!LocalFs.IsDir(text2))
		{
			return new List<object>();
		}
		List<object> list = new List<object>();
		foreach (string item in (from x in LocalFs.Children(text2)
			orderby LocalFs.MTime(x) descending
			select x).ToList())
		{
			if (LocalFs.IsFile(item) && source.Contains<string>(Py.Lower(new PPath(item).Suffix)))
			{
				list.Add(PyDict.Of("name", new PPath(item).Name, "path", item, "bytes", LocalFs.Size(item), "mtime", LocalFs.MTimeInt(item)));
			}
		}
		return list.Take(200).ToList();
	}

	private static long _dir_size(string path, int limit = 80)
	{
		long num = 0L;
		int num2 = 0;
		try
		{
			foreach (string item in SaveSafety.Files(path))
			{
				num += LocalFs.Size(item);
				num2++;
				if (num2 >= limit)
				{
					break;
				}
			}
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
		return num;
	}
}
