using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TipCL.Core.Launcher;

public static class Worlds
{
	public static List<object> SearchWorlds(DownloadManager dm, object query, PyDict extra = null)
	{
		extra = new PyDict(extra ?? new PyDict());
		extra["kind"] = "world";
		return CatalogFiles.SearchProjects(dm, "world", query, Py.Or(extra["source"], "CurseForge"), extra);
	}

	public static string SavesRoot(Instance instance, object version_id = null)
	{
		if (Py.Truthy(version_id))
		{
			return PPath.Join(VersionSettings.GameDir(instance, version_id), "saves");
		}
		return PPath.Join(instance.GameDataPath, "saves");
	}

	public static PyDict InstallWorld(DownloadManager dm, PyDict extra, Instance instance, Action<string, long, long> on_progress = null, object version_id = null)
	{
		instance.EnsureStandardDirs();
		string text = SavesRoot(instance, Py.Truthy(version_id) ? version_id : Py.S((extra ?? new PyDict())["version"]));
		Directory.CreateDirectory(PPath.Abs(text));
		extra = new PyDict(extra ?? new PyDict());
		object o = extra["path"];
		if (Py.Truthy(o) && LocalFs.IsFile(Py.Str(o)))
		{
			return _extract_world(PPath.Norm(Py.Str(o)), text);
		}
		object o2 = extra["url"];
		if (Py.Truthy(o2) && Py.Str(o2).StartsWith("http", StringComparison.Ordinal))
		{
			string url = Py.Str(o2);
			string name = Path.GetFileName(new Uri(url).AbsolutePath);
			string text3 = WorldArchivePath(url, name.Length > 0 ? name : "world.zip");
			on_progress?.Invoke("下载世界", 0L, 1L);
			dm.Download(url, text3, null, null, force: false, 900L);
			return _extract_world(text3, text);
		}
		object obj = extra["id"];
		if (!Py.Truthy(obj))
		{
			throw new WorldError("缺少 CurseForge 世界项目 id");
		}
		object file_id = Py.Or(extra["file_id"], extra["version_id"]);
		object obj2;
		if (Py.Truthy(file_id))
		{
			obj2 = Mods.CfFiles(dm, obj, null, null, null, 50L).FirstOrDefault((object f) => Py.Str(Mods.Gt(f, "id")) == Py.Str(file_id));
			if (obj2 == null)
			{
				throw new WorldError("找不到指定世界文件");
			}
		}
		else
		{
			object obj3 = Py.Or(extra["game_version"], extra["mc_version"]);
			List<object> list = Mods.CfFiles(dm, obj, null, Py.Truthy(obj3) ? obj3 : null, null, 50L);
			if (list.Count == 0)
			{
				throw new WorldError("该世界没有可下载文件");
			}
			obj2 = list[0];
		}
		string text4 = Py.Str(Py.Or(Mods.Gt(obj2, "fileName"), "world-" + Py.Str(obj) + ".zip"));
		string text5 = WorldArchivePath("curseforge:" + Py.Str(obj) + "/" + Py.Str(Mods.Gt(obj2, "id")), text4);
		List<object> list2 = new List<object>();
		if (Py.Truthy(Mods.Gt(obj2, "downloadUrl")))
		{
			list2.Add(Mods.Gt(obj2, "downloadUrl"));
		}
		list2.AddRange(Mods.CfModDownloadUrls(obj, Mods.Gt(obj2, "id"), text4));
		Exception ex = null;
		foreach (object item in list2)
		{
			try
			{
				on_progress?.Invoke("下载世界 " + text4, 0L, 1L);
				dm.Download(item, text5, null, null, force: false, 900L);
				ex = null;
			}
			catch (Exception ex2)
			{
				ex = ex2;
				continue;
			}
			break;
		}
		if (ex != null)
		{
			throw new WorldError("下载世界失败: " + Py.ExcStr(ex));
		}
		return _extract_world(text5, text);
	}

	private static string WorldArchivePath(string source, string filename)
	{
		using var hash = SHA256.Create();
		string key = Utils.Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(source)));
		return Utils.SafeChildPath(PPath.Join(Utils.ROOT, "cache", "worlds", key), filename);
	}

	private static PyDict _extract_world(string archive, string dest_root)
	{
        if (BedrockWorlds.InspectArchive(archive) != null || Path.GetExtension(archive).Equals(".mcworld", StringComparison.OrdinalIgnoreCase))
            throw new WorldError(I18nCore.Tr("基岩世界必须经过基岩存档入口选择迁入或转换，不能直接解压进 Java saves"));
		PPath pPath = new PPath(archive);
		if (Py.Lower(pPath.Suffix) != ".zip")
		{
			string text = PPath.Join(dest_root, pPath.Stem);
			if (LocalFs.IsDir(text)) SaveManager.EnsureNotLocked(text);
			// 同名导入先备份再清空，避免旧目录里的残留文件混进来。
			_backup_same_name(dest_root, pPath.Stem);
			Utils.EnsureDir(text);
			LocalFs.Copy2(archive, PPath.Join(text, pPath.Name));
			return PyDict.Of("files", Py.L(pPath.Stem), "source", "file");
		}
		ZipArchive zipArchive;
		try
		{
			zipArchive = Utils.OpenZip(archive);
		}
		catch (InvalidDataException ex)
		{
			throw new WorldError("世界压缩包损坏: " + ((ex != null) ? "File is not a zip file" : Py.ExcStr(ex)));
		}
		using (zipArchive)
		{
			List<string> list = (from n in zipArchive.Entries.Select(Utils.ZipEntryName)
				where n.Length > 0 && !n.EndsWith("/", StringComparison.Ordinal)
				select n.Replace("\\", "/")).ToList();
			if (list.Count == 0)
			{
				throw new WorldError("空的世界压缩包");
			}
			List<List<string>> list2 = list.Select((string n) => (from p in n.Split('/')
				where p != "" && p != "."
				select p).ToList()).ToList();
			string text2 = (list2.Any((List<string> parts) => parts.Count == 1 && parts[0] == "level.dat") ? pPath.Stem : "");
			HashSet<string> hashSet = new HashSet<string>();
			// A release bundle can wrap one playable world in several enclosing folders.
			// The ZIP entry paths inside that world are case-sensitive.
			var levels = list2.Where(parts => parts.Count > 0 && parts[parts.Count - 1] == "level.dat").Take(2).ToList();
			if (levels.Count == 0) throw new WorldError(I18nCore.Tr("压缩包里没有 level.dat，不是 Minecraft 世界"));
			string[] world = levels.Count == 1 && levels[0].Count > 1
				? levels[0].Take(levels[0].Count - 1).ToArray() : null;
			if (world != null)
			{
				hashSet.Add(world[world.Length - 1]);
			}
			else if (text2.Length > 0)
			{
				hashSet.Add(text2);
			}
			else
			{
				foreach (List<string> item in list2)
				{
					if (item.Count > 0)
					{
						hashSet.Add(item[0]);
					}
				}
			}
			_extract_members(zipArchive, dest_root, text2, hashSet, world);
			List<string> list3 = hashSet.ToList();
			list3.Sort(string.CompareOrdinal);
			return PyDict.Of("files", list3.Cast<object>().ToList(), "source", "zip");
		}
	}

	private static void _extract_members(ZipArchive zf, string dest_root, string prefix, IEnumerable<string> topNames, string[] world)
	{
		PPath pPath = new PPath(dest_root).Resolve();
		List<KeyValuePair<ZipArchiveEntry, PPath>> list = new List<KeyValuePair<ZipArchiveEntry, PPath>>();
		foreach (ZipArchiveEntry entry in zf.Entries)
		{
			string text = Utils.ZipEntryName(entry);
			string text2 = text.Replace("\\", "/");
			if (text2.Length != 0 && !text2.EndsWith("/", StringComparison.Ordinal))
			{
				List<string> list2 = (from p in text2.Split('/')
					where p != "" && p != "."
					select p).ToList();
				if (list2.Count == 0 || list2.Any((string p) => p == "..") || new PPath(text2).IsAbsolute || list2[0].Contains(":"))
				{
					throw new WorldError("世界压缩包含非法路径: " + text);
				}
				if (world != null)
				{
					if (list2.Count <= world.Length || !list2.Take(world.Length).SequenceEqual(world)) continue;
					list2.RemoveRange(0, world.Length - 1);
				}
				List<object> list3 = new List<object> { pPath.ToString() };
				if (prefix.Length > 0)
				{
					list3.Add(prefix);
				}
				list3.AddRange(list2);
				PPath pPath2 = new PPath(list3.ToArray()).Resolve();
				string text3 = pPath2.ToString();
				string text4 = pPath.ToString();
				bool flag = text3.Length > text4.Length && text3.StartsWith(text4, StringComparison.Ordinal) && (text4.EndsWith("/") || text4.EndsWith("\\") || text3[text4.Length] == '/' || text3[text4.Length] == '\\');
				if (text3 == text4 || !flag)
				{
					throw new WorldError("世界压缩包含非法路径: " + text);
				}
				list.Add(new KeyValuePair<ZipArchiveEntry, PPath>(entry, pPath2));
			}
		}
		// Check every destination before moving or writing the first one.
		foreach (string name in topNames)
		{
			string target = PPath.Join(dest_root, name);
			if (LocalFs.IsDir(target)) SaveManager.EnsureNotLocked(target);
		}
		// 所有路径校验通过后再备份:非法压缩包不能先把旧世界挪走。
		// 只覆盖同名文件会让上次的 region 留在原目录里(新旧区块混在一起)，所以先把旧目录整体备份并移走。
		foreach (string name in topNames)
		{
			_backup_same_name(dest_root, name);
		}
		foreach (KeyValuePair<ZipArchiveEntry, PPath> item in list)
		{
			Directory.CreateDirectory(PPath.Abs(item.Value.Parent.ToString()));
			using Stream stream = item.Key.Open();
			using FileStream destination = new FileStream(PPath.Abs(item.Value.ToString()), FileMode.Create, FileAccess.Write);
			stream.CopyTo(destination);
		}
	}

	/// <summary>
	/// 同名世界先备份成 &lt;name&gt;.bak-&lt;时间戳&gt; 并从原位置移走。移动而不是复制:
	/// 备份的同时把旧目录清空，导入后不会出现新旧 region 混在一个存档里。
	/// </summary>
	private static void _backup_same_name(string dest_root, string name)
	{
		string path = PPath.Join(dest_root, name);
		if (!LocalFs.Exists(path) && !SingleRoot.IsSymlink(path))
		{
			return;
		}
		string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
		string backup = PPath.Join(dest_root, name + ".bak-" + stamp);
		for (int n = 2; LocalFs.Exists(backup) || SingleRoot.IsSymlink(backup); n++)
		{
			backup = PPath.Join(dest_root, name + ".bak-" + stamp + "-" + n);
		}
		if (LocalFs.IsDir(path))
		{
			Directory.Move(PPath.Abs(path), PPath.Abs(backup));
		}
		else
		{
			File.Move(PPath.Abs(path), PPath.Abs(backup));
		}
		Utils.log.Info("同名世界已备份: %s -> %s", path, backup); // i18n:ignore(写进日志文件,界面不显示)
	}
}
