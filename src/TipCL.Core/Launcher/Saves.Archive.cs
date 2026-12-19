using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using TipCL.Core.Plugins;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher;

public static partial class Saves
{
	public const string BACKUP_DIR_NAME = "backups";

	/// <summary>「回滚前」整档备份的文件名标记：&lt;世界&gt;-yyyyMMdd-HHmmss.tm-rollback.zip（与手动备份区分，单独做保留策略）。</summary>
	public const string ROLLBACK_BACKUP_MARK = ".tm-rollback";
    private static readonly Regex RollbackBackupName = new Regex(
        @"\A(?<world>.+)-(?<stamp>[0-9]{8}-[0-9]{6})(?:-[0-9]+)?[.]tm-rollback[.]zip\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // A ZIP comment is only a classification hint, not a signature or permission.
    // Older readers can restore tagged ZIPs without receiving any extra world file.
    private static readonly byte[] RollbackZipComment = Encoding.ASCII.GetBytes("TipCL.RollbackBackup.v1");
    private const int ZipEndBytes = 22, ZipLocalHeaderBytes = 30, MaxFirstEntryNameBytes = 4096;

    private static void MarkRollbackZip(FileStream stream)
    {
        long end = stream.Length - ZipEndBytes;
        if (end < ZipLocalHeaderBytes) throw new InvalidDataException("Missing ZIP end record.");
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        stream.Position = end;
        if (reader.ReadUInt32() != 0x06054b50) throw new InvalidDataException("Invalid ZIP end record.");
        stream.Position = stream.Length - sizeof(ushort);
        if (reader.ReadUInt16() != 0) throw new InvalidDataException("ZIP already has a comment.");
        stream.Position -= sizeof(ushort);
        stream.WriteByte((byte)RollbackZipComment.Length);
        stream.WriteByte(0);
        stream.Write(RollbackZipComment, 0, RollbackZipComment.Length);
    }

    private static bool IsRollbackBackup(string path)
    {
        var name = RollbackBackupName.Match(Path.GetFileName(path));
        if (!name.Success || !DateTime.TryParseExact(name.Groups["stamp"].Value, "yyyyMMdd-HHmmss",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            return false;
        try
        {
            SaveSafety.RejectLink(path);
            using var reader = new BinaryReader(File.OpenRead(path));
            var stream = reader.BaseStream;
            long end = stream.Length - ZipEndBytes - RollbackZipComment.Length;
            if (end < ZipLocalHeaderBytes) return false;
            stream.Position = end;
            if (reader.ReadUInt32() != 0x06054b50 || reader.ReadUInt16() != 0 || reader.ReadUInt16() != 0)
                return false;
            ushort diskCount = reader.ReadUInt16(), totalCount = reader.ReadUInt16();
            uint centralSize = reader.ReadUInt32(), centralOffset = reader.ReadUInt32();
            if (diskCount != totalCount || totalCount == 0 || centralSize == 0 ||
                reader.ReadUInt16() != RollbackZipComment.Length ||
                !reader.ReadBytes(RollbackZipComment.Length).SequenceEqual(RollbackZipComment))
                return false;
            // For an ordinary (non-ZIP64) end record the directory is inside this ZIP.
            if (centralOffset != uint.MaxValue && centralSize != uint.MaxValue &&
                (centralOffset < ZipLocalHeaderBytes || (long)centralOffset + centralSize > end))
                return false;
            stream.Position = 0;
            if (reader.ReadUInt32() != 0x04034b50) return false;
            stream.Position = 26;
            int count = reader.ReadUInt16(), extra = reader.ReadUInt16();
            if (count <= 0 || count > MaxFirstEntryNameBytes || ZipLocalHeaderBytes + count + extra > end)
                return false;
            string entry = new UTF8Encoding(false, true).GetString(reader.ReadBytes(count));
            string prefix = name.Groups["world"].Value + "/";
            return entry.Length > prefix.Length && entry.StartsWith(prefix, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
    }

	private static readonly Regex _STAMP_RE = new Regex("-(\\d{8}-\\d{6})(?:-\\d+)?(?:\\.tm-rollback)?$");

	internal static string StripStamp(string stem)
	{
		return _STAMP_RE.Replace(stem, "", 1);
	}

	private static string _safe_child(string folder0, object name, string what = "存档")
	{
		return SaveSafety.Child(folder0, Py.Str(name));
	}

	public static string BackupsDir(Instance instance, object version_id = null)
	{
		return PPath.Join(_game_dir(instance, version_id), "backups");
	}

    // A stale explicit name can resolve to the root in SingleRootMode. Do not create
    // an instance or silently operate on the root if the selection has disappeared.
    public static Instance SelectedInstance(object name)
    {
        string requested = Py.S(name);
        string path = Instances.GetInstancePath(requested);
        var instance = new Instance(requested);
        if ((requested.Length != 0 && requested != instance.name) || !Directory.Exists(path)
            || !string.Equals(instance.path, path, SaveSafety.PathComparison))
            throw new InstanceError(I18nCore.Tr("实例已移除或名称无效。"));
#if !NETFRAMEWORK
        if (instance.IsExternal) return instance;
#endif
        if (!instance.is_root && !File.Exists(Path.Combine(path, Instances.INSTANCE_META)))
            throw new InstanceError(I18nCore.Tr("实例已移除或名称无效。"));
        return instance;
    }

    public static string InstallDatapackIntoSave(Instance instance, object filename, object save_name,
        object version_id = null, bool explicitSource = false)
    {
        using var catalog = explicitSource ? Modules.Hold(CatalogManagementPlan.Capability) : null;
        if (explicitSource) CatalogManagementPlan.Require();
        return new DatapackTarget(instance, save_name, version_id).Install(filename, explicitSource);
    }

    // The chooser selects an existing world, not merely a folder name that can
    // be resolved against a different instance or isolation mode after download.
    public sealed class DatapackTarget
    {
        public Instance Instance { get; }
        private readonly string _version, _save, _world, _versionSource, _sharedSource;
        private readonly WorldDatapackPlan _plan;

        public DatapackTarget(Instance instance, object save, object version)
        {
            _plan = WorldDatapackPlan.Current(CompositionHost.Current);
            Instance = instance;
            _version = Py.S(version);
            _save = Py.Str(save);
            _world = SaveSafety.Child(Worlds.SavesRoot(instance, _version), _save);
            _versionSource = Mods.ContentDir(instance, "datapacks", _version);
            _sharedSource = Mods.ContentDir(instance, "datapacks");
            RequireWorld();
        }

        public void RequireWorld()
        {
            _plan.RequireAvailable();
            if (!ReferenceEquals(_plan, WorldDatapackPlan.Current(CompositionHost.Current)))
                throw new SaveError(I18nCore.Tr("存档数据包规则已变更，请重新确认。"));
            var current = SelectedInstance(Instance.name);
            if (!string.Equals(_world, SaveSafety.Child(Worlds.SavesRoot(current, _version), _save), SaveSafety.PathComparison) ||
                !string.Equals(_versionSource, Mods.ContentDir(current, "datapacks", _version), SaveSafety.PathComparison) ||
                !string.Equals(_sharedSource, Mods.ContentDir(current, "datapacks"), SaveSafety.PathComparison))
                throw new SaveError(I18nCore.Tr("存档目录已变更，请刷新后重试。"));
            if (!Directory.Exists(_world)) throw new SaveError(Py.Fmt("存档不存在: {0}", _save));
        }

        public string Install(object filename, bool exactVersionSource = false)
        {
            using var lease = Modules.Hold(WorldDatapackPlan.Capability);
            using var held = SaveSafety.Lock(I18nCore.Tr("安装数据包"), _world);
            RequireWorld();
            SaveManager.EnsureNotLocked(_world);
            string name = Py.Str(filename);
            string? Find(string directory)
            {
                SaveSafety.RejectLink(directory);
                string path = SaveSafety.Child(directory, name);
                return File.Exists(path) ? path : null;
            }
            // D13 confirmed picker rows and catalogue downloads are bound to
            // their version source. Only a legacy inferred call may use shared.
#if NETFRAMEWORK
            string? source = exactVersionSource || !_plan.SharedFallback
                ? Find(_versionSource) : Find(_sharedSource);
#else
            string? source = Find(_versionSource);
            if (source == null && !exactVersionSource && _plan.SharedFallback &&
                !string.Equals(_versionSource, _sharedSource, SaveSafety.PathComparison))
                source = Find(_sharedSource);
#endif
            if (source == null) throw new SaveError(Py.Fmt("数据包不存在: {0}", filename));
            string packs = SaveSafety.Child(_world, "datapacks");
            Directory.CreateDirectory(packs);
            string target = SaveSafety.Child(packs, name);
            string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            if (!_plan.ReplaceExisting && File.Exists(target))
                throw new SaveError(I18nCore.Tr("存档中已有同名数据包，已保留原文件。"));
            try
            {
                File.Copy(source, temp);
                RequireWorld();
                if (_plan.ReplaceExisting) SaveSafety.Publish(temp, target);
                else File.Move(temp, target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return target;
        }
    }

    public static void DeleteSave(Instance instance, object name, object version_id = null)
    {
        string world = _safe_child(Worlds.SavesRoot(instance, version_id), name);
        if (!Directory.Exists(world)) throw new SaveError(Py.Fmt("存档不存在: {0}", name));
        SaveManager.Delete(world, permanent: true);
    }

    public static string OpenSave(Instance instance, object name, object version_id = null)
    {
        string world = _safe_child(Worlds.SavesRoot(instance, version_id), name);
        if (!Directory.Exists(world)) throw new SaveError(Py.Fmt("存档不存在: {0}", name));
        Crash.OpenPath(world);
        return world;
    }

    private static string ArchiveClass(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mca" or ".mcr" => "region",
        ".png" or ".jpg" or ".jpeg" or ".ogg" => "media",
        ".zip" or ".jar" or ".gz" => "archive",
        _ => "other"
    };

    internal static void ZipFolder(string src, string outPath, Action<int, int> onFile, CancellationToken token = default, bool rollback = false)
    {
        using var lease = Modules.Hold(BackupPlan.Capability);
        var plan = BackupPlan.Current(CompositionHost.Current);
        token.ThrowIfCancellationRequested();
        Func<bool>? cancelled = token.CanBeCanceled ? () => token.IsCancellationRequested : null;
        var files = SaveSafety.WorldFiles(src);
        string name = new PPath(src).Name;
        using var stream = new FileStream(PPath.Abs(outPath), FileMode.CreateNew, FileAccess.ReadWrite);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            int done = 0;
            byte[] buffer = new byte[81920];
            foreach (var file in files)
            {
                SaveSafety.RejectLink(file.Path);
                string text = new PPath(file.Path).RelativeTo(src).ToString().Replace('\\', '/');
                var entry = archive.CreateEntry(name + "/" + text, plan.Compression(ArchiveClass(file.Path), file.Length));
                var stamp = file.Changed.ToLocalTime();
                entry.LastWriteTime = stamp.Year > 2107 ? new DateTime(2107, 12, 31)
                    : stamp.Year < 1980 ? new DateTime(1980, 1, 1) : stamp;
                using (var input = File.OpenRead(file.Path))
                using (Stream output = entry.Open())
                    SaveSafety.CopyExactly(input, output, file.Length, buffer, cancelled);
                onFile?.Invoke(++done, files.Length);
                token.ThrowIfCancellationRequested();
            }
        }
        // Minecraft and external sync tools do not participate in the launcher's mutex.
        // Never authorize replacement with a safety ZIP missing a newly written region.
        if (!files.SequenceEqual(SaveSafety.WorldFiles(src))) throw new IOException(I18nCore.Tr("备份期间存档已变更，请重试。"));
        SaveManager.EnsureNotLocked(src);
        if (rollback && files.Length > 0) MarkRollbackZip(stream);
        stream.Flush(flushToDisk: true);
    }

	public static PyDict BackupSave(Instance instance, object name, object version_id = null, Action<string, long, long> on_progress = null)
	{
		return new BackupSelection(instance, name, version_id).Run(on_progress, default);
	}

    public static PyDict BackupSave(Instance instance, object name, object version_id,
        Action<string, long, long> on_progress, CancellationToken token) =>
        new BackupSelection(instance, name, version_id).Run(on_progress, token);

	/// <summary>
	/// 时光机回滚前的整档备份：文件名带 <see cref="ROLLBACK_BACKUP_MARK"/>，每个世界只保留最近
	/// timemachine.keep_rollback_backups（默认 5，0 = 不限）个；用户手动备份不受影响。返回值同 <see cref="BackupSave"/>，多 kind=rollback。
	/// </summary>
	public static PyDict BackupBeforeRollback(Instance instance, object name, object version_id = null, Action<string, long, long> on_progress = null)
	{
		PyDict result = new BackupSelection(instance, name, version_id).BeforeRollback(on_progress);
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
        // Retention is still a deletion: honor the selected removal rule and keep
        // the decision stable for the duration of the sweep.
        using var lease = Modules.Hold(BackupRemovalPlan.Capability);
        if (!BackupRemovalPlan.Current(CompositionHost.Current).AllowsAutomaticRemoval) return 0;
		Regex re = new Regex("^" + Regex.Escape(saveName) + "-\\d{8}-\\d{6}(?:-\\d+)?" + Regex.Escape(ROLLBACK_BACKUP_MARK) + "\\.zip$", RegexOptions.IgnoreCase);
		List<FileInfo> mine = new DirectoryInfo(backupsDir).GetFiles("*.zip").Where((FileInfo f) => re.IsMatch(f.Name)).OrderByDescending((FileInfo f) => f.LastWriteTimeUtc).ToList();
		int deleted = 0;
		for (int i = keep; i < mine.Count; i++)
		{
			if (string.Equals(mine[i].Name, except, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			try
			{
				mine[i].Delete();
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

    // Capture the selected source and output before a desktop queues the worker.
    public sealed class BackupSelection
    {
        private readonly string _world, _backups;

        public BackupSelection(Instance instance, object name, object version = null)
        {
            string saves = Worlds.SavesRoot(instance, version, out var game);
            _world = SaveSafety.Child(saves, Py.Str(name));
            _backups = Path.Combine(game, BACKUP_DIR_NAME);
        }

        public PyDict Run(Action<string, long, long>? progress, CancellationToken token) =>
            BackupAt(_world, _backups, progress, "", token);

        internal PyDict BeforeRollback(Action<string, long, long>? progress) =>
            BackupAt(_world, _backups, progress, ROLLBACK_BACKUP_MARK);
    }

    private static PyDict BackupAt(string text, string text2, Action<string, long, long>? on_progress, string mark, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var serviceLease = Modules.Hold(Modules.Saves);
        SaveSafety.RejectLink(Path.GetDirectoryName(text)!);
        SaveSafety.RejectLink(text);
        SaveSafety.RejectLink(text2);
        string srcName = new PPath(text).Name;
        if (!Directory.Exists(text)) throw new SaveError(Py.Fmt("存档不存在: {0}", srcName));
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("备份存档"), text);
        SaveManager.EnsureNotLocked(text);
		Utils.EnsureDir(text2);
		try
		{
			CleanupStalePartials(text2);
		}
		catch (Exception)
		{
		}
		string text3 = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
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
			}, token, rollback: mark == ROLLBACK_BACKUP_MARK);
			token.ThrowIfCancellationRequested();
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
		return PyDict.Of("name", new PPath(text4).Name, "path", text4, "save", srcName, "bytes", LocalFs.Size(text4), "mtime", LocalFs.MTimeInt(text4), "kind", mark.Length > 0 && IsRollbackBackup(text4) ? "rollback" : "manual");
	}

    internal static PyDict SafetyBackup(string world, string backups, Action<string, long, long>? progress)
    {
        var safety = BackupAt(world, backups, progress, "");
        using var check = Utils.OpenZip(Py.Str(safety.Get("path")));
        SaveSafety.ValidateArchive(check);
        if (check.Entries.Count == 0)
            throw new SaveError(I18nCore.Tr("安全备份为空，已取消操作。"));
        SaveSafety.RejectLink(world);
        SaveManager.EnsureNotLocked(world);
        return safety;
    }

    // Renaming only the casing keeps access to old backups. A currently
    // occupied, differently cased name denotes a different world on volumes
    // that support both names, not an alias the picker may silently use.
    private static bool BackupMatchesWorld(string requested, string archived, Func<bool> archivedNameExists)
    {
        return string.Equals(requested, archived, StringComparison.Ordinal) ||
            (string.Equals(requested, archived, StringComparison.OrdinalIgnoreCase) && !archivedNameExists());
    }

    private static HashSet<string> WorldEntryNames(string saves) => new HashSet<string>(
        Directory.Exists(saves) ? Directory.EnumerateFileSystemEntries(saves).Select(p => Path.GetFileName(p)) : Array.Empty<string>(),
        StringComparer.Ordinal);

	public static List<object> ListBackups(Instance instance, object save_name = null, object version_id = null)
	{
		using var serviceLease = Modules.Hold(Modules.Saves);
		var index = Modules.SaveCatalog;
		Worlds.RequireAvailableVersion(instance, version_id);
		string text = BackupsDir(instance, version_id);
		if (!LocalFs.IsDir(text))
		{
			return new List<object>();
		}
        string requested = Py.S(save_name);
        HashSet<string>? worldNames = null;
		List<PyDict> list = new List<PyDict>();
		foreach (string item in LocalFs.Children(text))
		{
			PPath pPath = new PPath(item);
			string name = pPath.Name;
			if ((Utils.IS_WINDOWS ? name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) : name.EndsWith(".zip", StringComparison.Ordinal)) && !name.StartsWith(".") && LocalFs.IsFile(item))
			{
				string text2 = StripStamp(pPath.Stem);
                if (requested.Length == 0 || BackupMatchesWorld(requested, text2,
                    () => (worldNames ??= WorldEntryNames(Worlds.SavesRoot(instance, version_id))).Contains(text2)))
				{
                    bool rollback = IsRollbackBackup(item);
                    list.Add(PyDict.Of("name", name, "path", item, "save", text2, "bytes", LocalFs.Size(item), "mtime", LocalFs.MTimeInt(item),
                        "kind", rollback ? "rollback" : "manual",
                        "kind_label", I18nCore.Tr(rollback ? "自动回滚备份" : "手动或旧备份")));
				}
			}
		}
		return index.Backups(list);
	}


    // Keep the original net48 five-parameter signature for previously built desktop extensions.
#if NETFRAMEWORK
    public static PyDict RestoreBackup(Instance instance, object backup_name, object version_id = null,
        object target_name = null, bool overwrite = false)
    {
        Action<string, long, long>? on_progress = null;
#else
    public static PyDict RestoreBackup(Instance instance, object backup_name, object version_id = null,
        object target_name = null, bool overwrite = false, Action<string, long, long>? on_progress = null)
    {
#endif
        using var lease = Modules.Hold(RestorePlan.Capability);
        var policy = RestorePlan.Current(CompositionHost.Current);
        return RestoreCore(instance, backup_name, version_id, target_name, overwrite, on_progress, policy, null);
    }

    /// <summary>Restore the world and ZIP shown by the picker, using the world's current name for a copy.</summary>
    public static PyDict RestoreSelectedBackup(Instance instance, object backupName, object versionId, string targetWorld,
        bool overwrite, string selectedSaves, string selectedArchive)
    {
        if (string.IsNullOrWhiteSpace(targetWorld) || string.IsNullOrWhiteSpace(selectedSaves) || string.IsNullOrWhiteSpace(selectedArchive))
            throw new SaveError(I18nCore.Tr("还原目标已变更，请重新确认。"));
        using var lease = Modules.Hold(RestorePlan.Capability);
        var policy = RestorePlan.Current(CompositionHost.Current);
        return RestoreCore(instance, backupName, versionId, targetWorld, overwrite, null, policy, null,
            (selectedSaves, selectedArchive), selectedWorld: true);
    }

    // The classic list can restore a deleted world's backup; it still must not change scope.
    public static PyDict RestoreClassicBackup(Instance instance, object backupName, object versionId, bool overwrite,
        string selectedSaves, string selectedArchive)
    {
        using var lease = Modules.Hold(RestorePlan.Capability);
        var policy = RestorePlan.Current(CompositionHost.Current);
        return RestoreCore(instance, backupName, versionId, "", overwrite, null, policy, null, (selectedSaves, selectedArchive));
    }

    internal static PyDict RestoreCore(Instance instance, object backup_name, object version_id, object target_name,
        bool overwrite, Action<string, long, long>? on_progress, RestorePlan policy, PyDict? planned,
        (string Saves, string Archive)? selectedScope = null, bool selectedWorld = false)
    {
        using var serviceLease = Modules.Hold(Modules.Saves);
        policy.CheckChoice(overwrite);
        string saves = Worlds.SavesRoot(instance, version_id, out var game);
        string backups = PPath.Join(game, BACKUP_DIR_NAME);
        SaveSafety.RejectLink(backups);
        string archivePath = _safe_child(backups, backup_name, "备份");
        // The picker paths can only reject a changed selection; the host derives every path it opens.
        if (selectedScope is { } selection &&
            (!string.Equals(Path.GetFullPath(saves), selection.Saves, SaveSafety.PathComparison) ||
             !string.Equals(archivePath, selection.Archive, SaveSafety.PathComparison)))
            throw new SaveError(I18nCore.Tr("还原目标已变更，请重新确认。"));
        if (!File.Exists(archivePath)) throw new SaveError("备份不存在: " + backup_name);
        string archiveWorld = StripStamp(new PPath(archivePath).Stem);
        string folder = Py.Truthy(target_name) ? Py.Str(target_name) : archiveWorld;
        string target = planned != null ? SaveSafety.Child(saves, folder)
            : SaveBackups.Destination(saves, folder, overwrite, policy);
        // The same immutable plan drives preview and commit. Do not retarget a restore on a late conflict.
        string current = selectedWorld ? SaveSafety.Child(saves, folder)
            : planned == null ? target : SaveSafety.Child(saves, Py.S(planned.Get("world")));
        if (planned != null && (target != Py.S(planned.Get("target_path")) || archivePath != Py.S(planned.Get("backup_path"))))
            throw new SaveError(I18nCore.Tr("存档目录已变更，请刷新后重试。"));
        using var archiveLease = RestoreLock(archivePath);
        SaveSafety.RejectLink(backups);
        SaveSafety.RejectLink(archivePath);
        using ZipArchive archive = Utils.OpenZip(archivePath);
        SaveSafety.ValidateArchive(archive);
        if (!archive.Entries.Any(e => !SaveSafety.EntryName(e).EndsWith("/", StringComparison.Ordinal)))
            throw new SaveError("备份是空的");
        if (!selectedWorld) Directory.CreateDirectory(saves);
        else if (!Directory.Exists(current)) throw new SaveError(I18nCore.Tr("还原目标已变更，请重新确认。"));
        using IDisposable held = RestoreLock(target, current);
        SaveSafety.RejectLink(target);
        bool existed = Directory.Exists(target);
        if (selectedWorld) SaveSafety.RejectLink(current);
        if (selectedWorld && (!Directory.Exists(current) || !BackupMatchesWorld(folder, archiveWorld,
            () => WorldEntryNames(saves).Contains(archiveWorld))))
            throw new SaveError(I18nCore.Tr("还原目标已变更，请重新确认。"));
        if (planned != null && Directory.Exists(current) != Py.Truthy(planned.Get("current_exists")))
            throw new SaveError(I18nCore.Tr("还原目标已变更，请重新确认。"));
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
            policy.CheckWorld(SaveManager.LooksLikeWorld(world), File.Exists(Path.Combine(world, "level.dat")));
            foreach (string file in SaveSafety.Files(world))
                if (SaveSafety.Transient(new PPath(file).RelativeTo(world).ToString())) File.Delete(file);
            // One durable safety ZIP, only after validating the incoming world, before moving anything.
            if (existed || (planned != null && Directory.Exists(current)))
            {
                string source = existed ? target : current;
                PyDict safety = SafetyBackup(source, backups, on_progress);
                safetyName = Py.Str(safety.Get("name"));
                safetyPath = Py.Str(safety.Get("path"));
            }
            if (existed) CarryWorldIdentity(target, world);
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

    private static IDisposable RestoreLock(params string[] paths)
    {
        try { return SaveSafety.Lock(I18nCore.Tr("还原备份"), paths); }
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
		byte[] buffer = new byte[81920];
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
			SaveSafety.CopyExactly(stream, destination, member.Length, buffer);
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
        using var lease = Modules.Hold(BackupRemovalPlan.Capability);
        var plan = BackupRemovalPlan.Current(CompositionHost.Current);
        Worlds.SavesRoot(instance, version_id, out var game);
        string backups = Path.Combine(game, BACKUP_DIR_NAME);
        SaveSafety.RejectLink(backups);
        string path = _safe_child(backups, backup_name, "备份");
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new SaveError(Py.Fmt("备份不存在: {0}", backup_name));
        using var held = SaveSafety.Lock(I18nCore.Tr("删除备份"), path);
        SaveSafety.RejectLink(backups);
        SaveSafety.RejectLink(path);
        if (!File.Exists(path)) throw new SaveError(Py.Fmt("备份不存在: {0}", backup_name));
        plan.Check(IsRollbackBackup(path));
        File.Delete(path);
    }

	public static string ExportSave(Instance instance, object name, object dest, object version_id = null, Action<string, long, long> on_progress = null)
	{
        using var lease = Modules.Hold(WorldExportPlan.Capability);
        var plan = WorldExportPlan.Current(CompositionHost.Current);
        string text = _safe_child(Worlds.SavesRoot(instance, version_id), name);
		if (!LocalFs.IsDir(text))
		{
			throw new SaveError(Py.Fmt("存档不存在: {0}", name));
		}
		string srcName = new PPath(text).Name;
		PPath pPath = new PPath(Py.AsStr(dest, "__fspath__"));
        bool unnamed = pPath.IsDir();
		if (unnamed)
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
        bool Occupied() => File.Exists(output) || Directory.Exists(output);
        if (unnamed && plan.NumberUnnamed && Occupied())
        {
            string parent = pPath.Parent.ToString();
            for (int index = 2; index <= 100 && Occupied(); index++)
            {
                pPath = new PPath(Path.Combine(parent, srcName + " (" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ").zip"));
                output = Path.GetFullPath(pPath.ToString());
            }
            SaveSafety.RejectLink(output);
        }
        if (!plan.ReplaceExisting && Occupied())
            throw new SaveError(I18nCore.Tr("已保留同名备份，请更换导出文件名。"));
        Utils.EnsureDir(pPath.Parent.ToString());
        string temp = output + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            ZipFolder(text, temp, (i, total) => on_progress?.Invoke("导出 " + srcName, i, total));
            if (plan.ReplaceExisting) SaveSafety.Publish(temp, output);
            else File.Move(temp, output);
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { } }

		return pPath.ToString();
	}

}
