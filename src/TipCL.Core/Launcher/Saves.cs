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
		return instance.GameDataPath;
	}

	public static List<object> ListSaves(Instance instance, object version_id = null)
	{
		using var serviceLease = Modules.Hold(Modules.Saves);
		string text = PPath.Join(_game_dir(instance, version_id), "saves");
		if (!LocalFs.IsDir(text))
		{
			return new List<object>();
		}
        // Managed instances retain automatic crash recovery. Listing an external
        // instance is read-only; recovery there must be an explicit operation.
        if (!instance.IsExternal)
        {
            try { RecoverInterruptedRestores(text); } catch (Exception) { }
        }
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
		SaveManager.Delete(text, permanent: true);
	}

	public static string OpenSave(Instance instance, object name, object version_id = null)
	{
		string text = _safe_child(PPath.Join(_game_dir(instance, version_id), "saves"), name);
		if (!LocalFs.IsDir(text))
		{
			throw new SaveError(Py.Fmt("存档不存在: {0}", name));
		}
		Crash.OpenPath(text);
		return text;
	}

	/// <summary>
	/// 把实例里已装的数据包复制进某个存档的 datapacks。
	/// 逐条路径(对位表见 _cmp/r18-report.md 任务 B):
	///   * 源:先看 <see cref="Mods.ContentDir"/>(实例, "datapacks", version_id) —— 隔离版本时是
	///     &lt;实例&gt;/versions/&lt;版本&gt;/datapacks,与 get_installed_datapacks 带 version 的列表同一个目录;
	///     那里没有就回退 &lt;实例&gt;/datapacks(存档管理页列的实例共享数据包);
	///   * 目标:&lt;游戏目录&gt;/saves/&lt;存档&gt;/datapacks/&lt;文件名&gt;,游戏目录按
	///     <see cref="VersionSettings.GameDir"/>(隔离版本 = &lt;实例&gt;/versions/&lt;版本&gt;,否则 = &lt;实例&gt;);
	///   * 同名文件就地覆盖(<see cref="LocalFs.Copy2"/> 是 overwrite: true),不产生副本;
	///   * 目标的 datapacks 目录不存在就建;**存档目录本身不存在则报错** —— 不凭空造一个只有
	///     datapacks/ 的空壳存档(那种目录在游戏里是个打不开的假世界);
	///   * 失败一律抛 <see cref="SaveError"/>(数据包不存在 / 非法存档名 / 存档不存在),成功返回目标文件绝对路径。
	/// </summary>
	public static string InstallDatapackIntoSave(Instance instance, object filename, object save_name, object version_id = null)
	{
		string text0 = Py.Str(filename);
		string versionDir = Mods.ContentDir(instance, "datapacks", version_id);
		string sharedDir = PPath.Join(instance.GameDataPath, "datapacks");
		string source = _find_datapack(versionDir, text0)
			?? (string.Equals(versionDir, sharedDir, StringComparison.Ordinal) ? null : _find_datapack(sharedDir, text0))
			?? throw new SaveError(Py.Fmt("数据包不存在: {0}", filename));
		string text = _safe_child(PPath.Join(_game_dir(instance, version_id), "saves"), save_name);
		if (!LocalFs.IsDir(text))
		{
			throw new SaveError(Py.Fmt("存档不存在: {0}", save_name));
		}
		using IDisposable held = SaveSafety.Lock(I18nCore.Tr("安装数据包"), text);
		SaveManager.EnsureNotLocked(text);
		string text2 = PPath.Join(text, "datapacks");
		SaveSafety.RejectLink(text2);
		Utils.EnsureDir(text2);
		string text3 = SaveSafety.Child(text2, new PPath(source).Name);
		string temp = text3 + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try { File.Copy(source, temp); SaveSafety.Publish(temp, text3); }
		finally { if (File.Exists(temp)) File.Delete(temp); }
		return text3;
	}

	/// <summary>在某个 datapacks 目录里按文件名找一个文件;不在这个目录里(含穿路径的名字)返回 null。</summary>
	private static string? _find_datapack(string folder, string filename)
	{
		string path = SaveSafety.Child(folder, filename);
		return File.Exists(path) ? path : null;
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
