// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/Saves.cs（M2-B0 续搬，SaveSync 依赖）
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher;

public static class Saves
{
	public const string BACKUP_DIR_NAME = "backups";

	/// <summary>「回滚前」整档备份的文件名标记：&lt;世界&gt;-yyyyMMdd-HHmmss.tm-rollback.zip（与手动备份区分，单独做保留策略）。</summary>
	public const string ROLLBACK_BACKUP_MARK = ".tm-rollback";

	private static readonly Regex _STAMP_RE = new Regex("-(\\d{8}-\\d{6})(?:-\\d+)?(?:\\.tm-rollback)?$");

	internal static string StripStamp(string stem)
	{
		return _STAMP_RE.Replace(stem, "", 1);
	}

	private static string _game_dir(Instance instance, object version_id)
	{
		if (Py.Truthy(version_id))
		{
			string version = Utils.SafeVersionId(version_id);
			if (!instance.IsExternal && !instance.HasVersion(version))
				throw new SaveError(Py.Fmt("版本不存在: {0}", version));
			return VersionSettings.GameDir(instance, version);
		}
		return instance.GameDataPath;
	}

	private static string _safe_child(string folder0, object name, string what = "存档")
	{
		return SaveSafety.Child(folder0, Py.Str(name));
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
		foreach (string item in LocalFs.Children(text).OrderBy<string, string>((string x) => Py.Lower(new PPath(x).Name), StringComparer.Ordinal).ToList())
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

	public static string BackupsDir(Instance instance, object version_id = null)
	{
		return PPath.Join(_game_dir(instance, version_id), "backups");
	}

	internal static void ZipFolder(string src, string outPath, Action<int, int> onFile)
	{
		List<string> list = SaveSafety.Files(src).Where(f => !SaveSafety.Transient(new PPath(f).RelativeTo(src).ToString())).ToList();
		if (list.Count == 0) throw new SaveError("存档没有可归档的文件");
		string name = new PPath(src).Name;
		using FileStream stream = new FileStream(PPath.Abs(outPath), FileMode.CreateNew, FileAccess.ReadWrite);
		using (ZipArchive zipArchive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
		{
			int num = 0;
			foreach (string item in list)
			{
				num++;
				string text = new PPath(item).RelativeTo(src).ToString().Replace('\\', '/');
				string entryName = name + "/" + text;
				ZipArchiveEntry zipArchiveEntry = zipArchive.CreateEntry(entryName, CompressionLevel.Optimal);
				DateTime dateTime = File.GetLastWriteTime(PPath.Abs(item));
				if (dateTime.Year > 2107) dateTime = new DateTime(2107, 12, 31);
				if (dateTime.Year < 1980)
				{
					dateTime = new DateTime(1980, 1, 1);
				}
				zipArchiveEntry.LastWriteTime = dateTime;
				using (Stream destination = zipArchiveEntry.Open())
				{
					using FileStream fileStream = File.OpenRead(PPath.Abs(item));
					fileStream.CopyTo(destination);
				}
				onFile?.Invoke(num, list.Count);
			}
		}
		// 改名成正式文件名之前落盘：断电后不能留下名字正常、内容全零的 zip
		stream.Flush(flushToDisk: true);
	}

	public static PyDict BackupSave(Instance instance, object name, object version_id = null, Action<string, long, long> on_progress = null)
	{
		return BackupCore(instance, name, version_id, on_progress, "");
	}

	/// <summary>
	/// 时光机回滚前的整档备份：文件名带 <see cref="ROLLBACK_BACKUP_MARK"/>，每个世界只保留最近
	/// timemachine.keep_rollback_backups（默认 5，0 = 不限）个；用户手动备份不受影响。返回值同 <see cref="BackupSave"/>，多 kind=rollback。
	/// </summary>
	public static PyDict BackupBeforeRollback(Instance instance, object name, object version_id = null, Action<string, long, long> on_progress = null)
	{
		PyDict result = BackupCore(instance, name, version_id, on_progress, ROLLBACK_BACKUP_MARK);
		try
		{
			int keep = (int)Py.Int(Config.CONFIG.Get("timemachine.keep_rollback_backups", 5));
			PruneRollbackBackups(BackupsDir(instance, version_id), Py.Str(result.Get("save")), keep, Py.Str(result.Get("name")));
		}
		catch (Exception)
		{
			// 清理旧的回滚前备份失败不影响这次回滚
		}
		return result;
	}

	/// <summary>只删某个世界的「回滚前」备份里最旧的那些（按修改时间，保留 keep 个；except 永远保留）。返回删了几个。</summary>
	public static int PruneRollbackBackups(string backupsDir, string saveName, int keep, string except = "")
	{
		if (keep <= 0 || !Directory.Exists(backupsDir) || string.IsNullOrEmpty(saveName))
		{
			return 0;
		}
		var comparison = SaveSafety.PathComparison;
		var options = comparison == StringComparison.OrdinalIgnoreCase ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : RegexOptions.None;
		Regex re = new Regex("^" + Regex.Escape(saveName) + "-\\d{8}-\\d{6}(?:-\\d+)?" + Regex.Escape(ROLLBACK_BACKUP_MARK) + "\\.zip$", options);
		var expired = new DirectoryInfo(backupsDir).GetFiles("*.zip")
			.Where(f => re.IsMatch(f.Name))
			.OrderByDescending(f => string.Equals(f.Name, except, comparison))
			.ThenByDescending(f => f.LastWriteTimeUtc)
			.ThenBy(f => f.Name, StringComparer.Ordinal)
			.Skip(keep);
		int deleted = 0;
		foreach (FileInfo file in expired)
		{
			try
			{
				file.Delete();
				deleted++;
			}
			catch (Exception)
			{
			}
		}
		return deleted;
	}

	/// <summary>本进程正在写的备份临时文件（完整路径）：清理时一律跳过。</summary>
	private static readonly HashSet<string> _activePartials = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>
	/// 清理崩溃留下的 *.zip.part。RC-17：Linux 上删一个仍被打开的文件总能成功，只按「1 小时没动过」判断会删掉
	/// 正在写的大备份（压缩一大块时修改时间可能长时间不变）。现在：本进程正在写的跳过；文件名带写入进程号
	/// （*.zip.*.p&lt;pid&gt;.part）且进程还活着、文件未超过 7 天的跳过（避免 PID 复用永久保留）；其余仅清理超过 1 小时没动过的备份临时文件。
	/// </summary>
	public static int CleanupStalePartials(string backupsDir)
	{
		if (!Directory.Exists(backupsDir))
		{
			return 0;
		}
		int n = 0;
		DateTime before = DateTime.UtcNow.AddHours(-1);

		int self = Rollback.WorldLocks.CurrentPid;
		foreach (FileInfo f in new DirectoryInfo(backupsDir).GetFiles("*.part"))
		{
			try
			{
                string partialStem = f.Name.Substring(0, f.Name.Length - ".part".Length);
                int owner = PartialOwner(f.Name);
                if (!partialStem.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && (owner <= 0 || partialStem.IndexOf(".zip.", StringComparison.OrdinalIgnoreCase) < 0)) continue;
				lock (_activePartials)
				{
					if (_activePartials.Contains(f.FullName)) continue;
				}
				if (f.LastWriteTimeUtc >= before) continue;
				int pid = PartialOwner(f.Name);
				if (pid > 0 && pid != self && IsAlive(pid) && f.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-7)) continue;
				f.Delete();
				n++;
			}
			catch (Exception)
			{
			}
		}
		return n;
	}

	/// <summary>*.p&lt;pid&gt;.part 里的进程号；旧格式（没有）返回 0。</summary>
	private static int PartialOwner(string name)
	{
		if (!name.EndsWith(".part", StringComparison.Ordinal)) return 0;
		string stem = name.Substring(0, name.Length - 5);
		int dot = stem.LastIndexOf('.');
		if (dot < 0 || dot + 2 > stem.Length || stem[dot + 1] != 'p') return 0;
		return int.TryParse(stem.Substring(dot + 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int pid) ? pid : 0;
	}

	private static bool IsAlive(int pid)
	{
		try
		{
			using System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById(pid);
			return !p.HasExited;
		}
		catch (ArgumentException)
		{
			return false;
		}
		catch (Exception)
		{
			return true; // 查不了：当它还活着，不删
		}
	}

	private static PyDict BackupCore(Instance instance, object name, object version_id, Action<string, long, long> on_progress, string mark)
	{
		using var serviceLease = Modules.Hold(Modules.Saves);
		string text = _safe_child(PPath.Join(_game_dir(instance, version_id), "saves"), name);
		if (!LocalFs.IsDir(text))
		{
			throw new SaveError(Py.Fmt("存档不存在: {0}", name));
		}
		using IDisposable held = SaveSafety.Lock(I18nCore.Tr("备份存档"), text);
		SaveManager.EnsureNotLocked(text);
		string srcName = new PPath(text).Name;
		string text2 = BackupsDir(instance, version_id);
		Utils.EnsureDir(text2);
		try
		{
			CleanupStalePartials(text2);
		}
		catch (Exception)
		{
		}
		string text3 = DateTime.Now.ToString("yyyyMMdd-HHmmss");
		string text4 = PPath.Join(text2, srcName + "-" + text3 + mark + ".zip");
		int num = 1;
		while (LocalFs.Exists(text4))
		{
			text4 = PPath.Join(text2, srcName + "-" + text3 + "-" + num + mark + ".zip");
			num++;
		}
		string text5 = text4 + "." + Guid.NewGuid().ToString("N") + ".p" + Rollback.WorldLocks.CurrentPid.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".part";
		string activeKey = Path.GetFullPath(PPath.Abs(text5));
		lock (_activePartials) _activePartials.Add(activeKey);
		try
		{
			ZipFolder(text, text5, delegate(int i, int total)
			{
				on_progress?.Invoke("备份 " + srcName, i, total);
			});
			SaveManager.EnsureNotLocked(text);
			File.Move(PPath.Abs(text5), PPath.Abs(text4));
		}
		catch (Exception)
		{
			try
			{
				File.Delete(PPath.Abs(text5));
			}
			catch (Exception)
			{
			}
			throw;
		}
		finally
		{
			lock (_activePartials) _activePartials.Remove(activeKey);
		}
		return PyDict.Of("name", new PPath(text4).Name, "path", text4, "save", srcName, "bytes", LocalFs.Size(text4), "mtime", LocalFs.MTimeInt(text4), "kind", mark.Length > 0 ? "rollback" : "manual");
	}

	public static List<object> ListBackups(Instance instance, object save_name = null, object version_id = null)
	{
		using var serviceLease = Modules.Hold(Modules.Saves);
		var index = Modules.SaveCatalog;
		string text = BackupsDir(instance, version_id);
		if (!LocalFs.IsDir(text))
		{
			return new List<object>();
		}
		List<PyDict> list = new List<PyDict>();
		foreach (string item in LocalFs.Children(text))
		{
			PPath pPath = new PPath(item);
			string name = pPath.Name;
			if ((Utils.IS_WINDOWS ? name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) : name.EndsWith(".zip", StringComparison.Ordinal)) && !name.StartsWith(".") && LocalFs.IsFile(item))
			{
				string text2 = StripStamp(pPath.Stem);
				// 按存档名过滤不区分大小写：只改了大小写的存档也要看得到它以前的备份
				if (index.Matches(save_name, text2))
				{
					bool rollback = pPath.Stem.EndsWith(ROLLBACK_BACKUP_MARK, StringComparison.OrdinalIgnoreCase);
					list.Add(PyDict.Of("name", name, "path", item, "save", text2, "bytes", LocalFs.Size(item), "mtime", LocalFs.MTimeInt(item), "kind", rollback ? "rollback" : "manual"));
				}
			}
		}
		return index.Backups(list);
	}


	public static PyDict RestoreBackup(Instance instance, object backup_name, object version_id = null, object target_name = null, bool overwrite = false,
        Action<string, long, long> on_progress = null)
    {
        using var serviceLease = Modules.Hold(Modules.Saves);
        string archivePath = _safe_child(BackupsDir(instance, version_id), backup_name, "备份");
        if (!File.Exists(archivePath)) throw new SaveError("备份不存在: " + backup_name);
        string saves = PPath.Join(_game_dir(instance, version_id), "saves");
        string folder = Py.Truthy(target_name) ? Py.Str(target_name) : StripStamp(new PPath(archivePath).Stem);
        string target = _safe_child(saves, folder);
        using ZipArchive archive = Utils.OpenZip(archivePath);
        SaveSafety.ValidateArchive(archive);
        if (!archive.Entries.Any(e => !SaveSafety.EntryName(e).EndsWith("/", StringComparison.Ordinal)))
            throw new SaveError("备份是空的");
        Directory.CreateDirectory(saves);
        if (!overwrite)
        {
            int n = 1;
            while (Directory.Exists(target) || File.Exists(target))
                target = _safe_child(saves, folder + "-还原" + (n++ > 1 ? (n - 1).ToString() : ""));
        }
        using IDisposable held = RestoreLock(target);
        SaveSafety.RejectLink(target);
        bool existed = Directory.Exists(target);
        if (File.Exists(target) || (!overwrite && existed)) throw new IOException("目标存档已存在: " + target);
        if (existed) SaveManager.EnsureNotLocked(target);
        string temp = MkDTemp(".restore-", saves);
        string unpacked = Path.Combine(temp, "u"), previous = Path.Combine(temp, "p");
        string safetyName = "", safetyPath = "";
        bool committed = false;
        try
        {
            Directory.CreateDirectory(unpacked);
            ExtractAll(archive.Entries.ToList(), unpacked);
            string world = FindWorldRoot(unpacked);
            foreach (string file in SaveSafety.Files(world))
                if (SaveSafety.Transient(new PPath(file).RelativeTo(world).ToString())) File.Delete(file);
            if (existed)
            {
                // Validate and back up before moving anything. Failure leaves the original intact.
                SaveManager.EnsureNotLocked(target);
                PyDict safety = BackupSave(instance, new PPath(target).Name, version_id, on_progress);
                safetyName = Py.Str(safety.Get("name"));
                safetyPath = Py.Str(safety.Get("path"));
                CarryWorldIdentity(target, world);
            }
            else SaveManager.ResetWorldId(world);
            if (overwrite)
            {
                string marker = Path.Combine(world, "tipcl", "timemachine-rehash");
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                if (File.Exists(marker)) File.Delete(marker);
                SaveSafety.WriteDurable(marker, Encoding.UTF8.GetBytes(DateTime.UtcNow.ToString("o")));
            }
            SaveSafety.WriteDurable(Path.Combine(temp, "restore.json"), Encoding.UTF8.GetBytes(PyJson.Dumps(
                PyDict.Of("target", new PPath(target).Name, "started", (long)Py.Time(), "pid", (long)Rollback.WorldLocks.CurrentPid,
                    "safety_backup", safetyPath), null, false)));
            if (existed) Directory.Move(target, previous);
            try { Directory.Move(world, target); }
            catch (Exception ex)
            {
                if (Directory.Exists(previous))
                {
                    try { if (!Directory.Exists(target) && !File.Exists(target)) Directory.Move(previous, target); }
                    catch (Exception recovery) { throw new SaveError("还原失败，原存档保留在 " + previous + ": " + recovery.Message); }
                    if (Directory.Exists(previous)) throw new SaveError("还原失败，原存档保留在 " + previous + ": " + ex.Message);
                }
                throw;
            }
            committed = true;
        }
        finally
        {
            // Once committed the durable ZIP owns the old data; on failure never delete an unmoved original.
            if (committed || !Directory.Exists(previous))
            {
                try { Utils.RemoveTree(temp); } catch (Exception) { }
            }
        }
        return PyDict.Of("name", new PPath(target).Name, "path", target, "from", new PPath(archivePath).Name,
            "overwrite", overwrite, "safety_backup", safetyName, "safety_backup_path", safetyPath);
    }

    private static IDisposable RestoreLock(string target)
    {
        try { return SaveSafety.Lock(I18nCore.Tr("还原备份"), target); }
        catch (TimeoutException ex) { throw new SaveError(ex.Message); }
    }

	/// <summary>解包目录里真正的世界根：含 level.dat 的那一层（忽略 __MACOSX 等）；找不到就退回「唯一子目录 / 解包目录本身」的旧规则。</summary>
	private static string FindWorldRoot(string unpacked)
    {
        List<string> levels = SaveSafety.Files(unpacked).Where(f => string.Equals(Path.GetFileName(f), "level.dat", StringComparison.OrdinalIgnoreCase)
            && !new PPath(f).RelativeTo(unpacked).ToString().Replace('\\', '/').StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (levels.Count > 1) throw new SaveError("备份包含多个世界，无法确定要还原哪一个");
        if (levels.Count == 1) return Path.GetDirectoryName(levels[0])!;
        // A backup of a damaged/non-Java world still has to be restorable.
        List<string> children = LocalFs.Children(unpacked).Where(c => !string.Equals(new PPath(c).Name, "__MACOSX", StringComparison.OrdinalIgnoreCase)).ToList();
        return children.Count == 1 && Directory.Exists(children[0]) ? children[0] : unpacked;
    }

	/// <summary>把原世界的 tipcl/world-id 与 tipcl/timemachine.json 带到还原出来的世界里（覆盖备份里旧的）。</summary>
	private static void CarryWorldIdentity(string fromWorld, string toWorld)
    {
        SaveSafety.RejectLink(Path.Combine(fromWorld, "tipcl"));
        string meta = Path.Combine(toWorld, "tipcl");
        Directory.CreateDirectory(meta);
        foreach (string f in new[] { "world-id", "timemachine.json" })
        {
            string source = Path.Combine(fromWorld, "tipcl", f), target = Path.Combine(meta, f);
            SaveSafety.RejectLink(source);
            if (File.Exists(target)) File.Delete(target);
            if (File.Exists(source)) File.Copy(source, target);
        }
        string conflict = Rollback.Companion.WorldId.ConflictPath(toWorld);
        if (File.Exists(conflict)) File.Delete(conflict);
        if (Rollback.Companion.WorldId.TryRead(toWorld) == null) SaveManager.ResetWorldId(toWorld);
    }

	/// <summary>
	/// 还原中途崩溃留下的原存档（saves/.restore-*/p 或旧版的 previous）：目标位置空着、也没有人正在还原它时挪回去。
	/// 不删任何东西；挪不回去的留在原处，由 <see cref="InterruptedRestores"/> 列给界面。返回挪回的个数。
	/// </summary>
	public static int RecoverInterruptedRestores(string savesDir)
	{
		int recovered = 0;
		foreach (PyDict r in ScanInterruptedRestores(savesDir))
		{
			string target = Py.Str(r.Get("target"));
			string prev = Py.Str(r.Get("previous"));
			string temp = Py.Str(r.Get("temp"));
			if (target.Length == 0)
			{
				continue;
			}
			string dest = SaveSafety.Child(savesDir, target);
			if (Directory.Exists(dest) || File.Exists(dest))
			{
				continue;
			}
			if (!Rollback.WorldLocks.TryAcquire(dest, I18nCore.Tr("还原备份"), TimeSpan.Zero, out IDisposable h) || h == null)
			{
				continue; // 正在还原中（本进程或另一个启动器）
			}
			using (h)
			{
				try
				{
					if (Directory.Exists(dest))
					{
						continue;
					}
					Directory.Move(prev, dest);
					recovered++;
					// Only discard an empty journal directory. Never erase an unpacked candidate.
					if (Directory.GetDirectories(temp).Length == 0
						&& Directory.GetFiles(temp).All(f => Path.GetFileName(f) == "restore.json"))
					{
						try { File.Delete(Path.Combine(temp, "restore.json")); Directory.Delete(temp); } catch (Exception) { }
					}
				}
				catch (Exception)
				{
				}
			}
		}
		return recovered;
	}

	/// <summary>列出还原中断后仍留在临时目录里的原存档：[{temp, previous, target(可能为空), started}]。</summary>
	public static List<object> InterruptedRestores(Instance instance, object version_id = null)
	{
		string saves = PPath.Join(_game_dir(instance, version_id), "saves");
		return ScanInterruptedRestores(saves).Cast<object>().ToList();
	}

	private static List<PyDict> ScanInterruptedRestores(string savesDir)
	{
		List<PyDict> list = new List<PyDict>();
		if (!Directory.Exists(savesDir))
		{
			return list;
		}
		foreach (string temp in Directory.GetDirectories(savesDir, ".restore-*"))
		{
			SaveSafety.RejectLink(temp);
			string prev = Path.Combine(temp, "p");
			if (!Directory.Exists(prev))
			{
				prev = Path.Combine(temp, "previous");
			}
			if (!Directory.Exists(prev))
			{
				continue;
			}
			SaveSafety.RejectLink(prev);
			string target = "";
			long started = 0L;
			try
			{
				string journal = Path.Combine(temp, "restore.json");
				SaveSafety.RejectLink(journal);
				if (File.Exists(journal) && new FileInfo(journal).Length <= 64 * 1024 && Utils.ReadJson(journal) is PyDict d)
				{
					target = Py.Str(Py.Or(d.Get("target"), ""));
					started = Py.Int(Py.Or(d.Get("started"), 0L));
				}
			}
			catch (Exception)
			{
			}
			try { if (target.Length > 0) SaveSafety.Child(savesDir, target); }
			catch (Exception) { target = ""; }
			list.Add(PyDict.Of("temp", temp, "previous", prev, "target", target, "started", started));
		}
		return list;
	}

	private static void ExtractAll(List<ZipArchiveEntry> members, string dest)
	{
		foreach (ZipArchiveEntry member in members)
		{
			string text = SaveSafety.EntryName(member);
			string[] array = (from x in text.Replace('\\', '/').Split('/')
				where x.Length > 0 && x != "."
				select x).ToArray();
			if (array.Length == 0)
			{
				continue;
			}
			string text2 = PPath.Join(new object[1] { dest }.Concat(array).ToArray());
			if (text.EndsWith("/"))
			{
				Utils.EnsureDir(text2);
				continue;
			}
			Utils.EnsureDir(new PPath(text2).Parent.ToString());
			using Stream stream = member.Open();
			using FileStream destination = new FileStream(PPath.Abs(text2), FileMode.CreateNew, FileAccess.Write);
			stream.CopyTo(destination);
		}
	}

	private static string MkDTemp(string prefix, string dir)
	{
		for (int i = 0; i < 100; i++)
		{
			string text = PPath.Join(dir, prefix + Guid.NewGuid().ToString("N").Substring(0, 12));
			if (!LocalFs.Exists(text))
			{
				Directory.CreateDirectory(PPath.Abs(text));
				return text;
			}
		}
		throw new FileExistsError("[Errno 17] No usable temporary directory name found");
	}

	public static void DeleteBackup(Instance instance, object backup_name, object version_id = null)
	{
		string text = _safe_child(BackupsDir(instance, version_id), backup_name, "备份");
		if (!LocalFs.IsFile(text))
		{
			throw new SaveError(Py.Fmt("备份不存在: {0}", backup_name));
		}
		File.Delete(PPath.Abs(text));
	}

	public static string ExportSave(Instance instance, object name, object dest, object version_id = null, Action<string, long, long> on_progress = null)
	{
		string text = _safe_child(PPath.Join(_game_dir(instance, version_id), "saves"), name);
		if (!LocalFs.IsDir(text))
		{
			throw new SaveError(Py.Fmt("存档不存在: {0}", name));
		}
		string srcName = new PPath(text).Name;
		PPath pPath = new PPath(Py.AsStr(dest, "__fspath__"));
		if (pPath.IsDir())
		{
			pPath /= srcName + ".zip";
		}
		if (Py.Lower(pPath.Suffix) != ".zip")
		{
			pPath = pPath.WithSuffix(".zip");
		}
		string output = Path.GetFullPath(pPath.ToString());
        if (SaveSafety.Inside(text, output)) throw new SaveError("不能把导出文件写入正在导出的存档内");
        SaveSafety.RejectLink(output);
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("导出存档"), text, output);
        SaveManager.EnsureNotLocked(text);
        Utils.EnsureDir(pPath.Parent.ToString());
        string temp = output + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            ZipFolder(text, temp, (i, total) => on_progress?.Invoke("导出 " + srcName, i, total));
            SaveManager.EnsureNotLocked(text);
            SaveSafety.Publish(temp, output);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { } }

		return pPath.ToString();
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
