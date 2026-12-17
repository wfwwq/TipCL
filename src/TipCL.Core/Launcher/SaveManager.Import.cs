using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static partial class SaveManager
{
    /// <summary>复制品：去掉旧 world-id / 冲突说明，写一个新 id（不登记全局表，下次启动 BeginSession 会登记）。</summary>
    public static string ResetWorldId(string worldDir)
    {
        SaveSafety.RejectLink(worldDir);
        string tipcl = System.IO.Path.Combine(worldDir, "tipcl");
        SaveSafety.RejectLink(tipcl);
        string identity = Rollback.Companion.WorldId.FilePath(worldDir);
        string conflict = Rollback.Companion.WorldId.ConflictPath(worldDir);
        SaveSafety.RejectLink(identity);
        SaveSafety.RejectLink(conflict);
        if (File.Exists(conflict)) File.Delete(conflict);
        string id = Guid.NewGuid().ToString("D");
        if (!Rollback.Companion.WorldId.Write(worldDir, id)
            || Rollback.Companion.WorldId.TryRead(worldDir) != id) throw new IOException("无法为新存档保存独立世界身份");
        return id;
    }

    public static bool Delete(string worldDir, bool permanent = false) =>
        new RemovalSelection(worldDir).Apply(permanent);

    /// <summary>Keep the displayed world and protection rules through both confirmation prompts.</summary>
    public sealed class RemovalSelection
    {
        private readonly WorldRemovalPlan _plan;
        private readonly string _world, _saves;
        private readonly (DateTime Created, long Size, DateTime Modified) _reviewed;
        public string Folder => Path.GetFileName(_world);
        public bool AllowPermanent => _plan.AllowPermanent;
        public string Notice => _plan.Notice;

        public RemovalSelection(string worldDir)
        {
            _plan = WorldRemovalPlan.Current(CompositionHost.Current);
            _plan.Check(false);
            _world = Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _saves = Path.GetDirectoryName(_world) ?? "";
            if (!string.Equals(Path.GetFileName(_saves), "saves", StringComparison.OrdinalIgnoreCase))
                throw Changed();
            _reviewed = Identity();
        }

        private static SaveError Changed() => new(I18nCore.Tr("存档或删除规则已变更，请重新确认。"));

        private (DateTime, long, DateTime) Identity()
        {
            SaveSafety.RejectLink(Path.GetDirectoryName(_saves)!);
            SaveSafety.RejectLink(_saves);
            SaveSafety.Child(_saves, Folder);
            if (!Directory.Exists(_world)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + _world);
            var level = new FileInfo(Path.Combine(_world, "level.dat"));
            SaveSafety.RejectLink(level.FullName);
            return (Directory.GetCreationTimeUtc(_world), level.Exists ? level.Length : -1, level.LastWriteTimeUtc);
        }

        public bool Apply(bool permanent = false, Action<string, long, long>? progress = null)
        {
            using var lease = BusinessServices.Hold(WorldRemovalPlan.Capability);
            if (!ReferenceEquals(_plan, WorldRemovalPlan.Current(CompositionHost.Current))) throw Changed();
            _plan.Check(permanent);
            if (_reviewed != Identity()) throw Changed();
            using var held = SaveSafety.Lock(I18nCore.Tr("删除存档"), _world);
            EnsureNotLocked(_world);
            if (_plan.BackupBeforeRecycle)
                Saves.SafetyBackup(_world, Path.Combine(Path.GetDirectoryName(_saves)!, Saves.BACKUP_DIR_NAME), progress);
            else SaveSafety.Files(_world);
            if (_reviewed != Identity()) throw Changed();
            EnsureNotLocked(_world);
            if (permanent)
            {
                // Utils.RemoveTree is for best-effort cleanup and intentionally swallows errors.
                Directory.Delete(_world, recursive: true);
                return true;
            }
            if (MoveToTrash(_world)) return true;
            if (!_plan.AllowPermanent) throw new SaveError(I18nCore.Tr("回收站不可用，未永久删除存档。"));
            return false;
        }
    }

    /// <summary>Copy to a new world; no rule can change a user's explicit name or authorize replacement.</summary>
    public static string Copy(string srcWorldDir, string dstSavesDir, string? newFolder = null, string? newLevelName = null,
        Action<string, long, long>? progress = null)
    {
        using var lease = BusinessServices.Hold(WorldCopyPlan.Capability);
        var plan = WorldCopyPlan.Current(CompositionHost.Current);
        if (!Directory.Exists(srcWorldDir)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + srcWorldDir);
        string source = Path.GetFullPath(srcWorldDir).TrimEnd(Path.DirectorySeparatorChar);
        string root = Path.GetFullPath(dstSavesDir);
        SaveSafety.RejectLink(source);
        SaveSafety.RejectLink(root);
        SaveSafety.RejectLink(Path.GetDirectoryName(root)!);
        if (SaveSafety.Inside(source, root)) throw new IOException(I18nCore.Tr("不能把存档复制到自身目录内"));
        plan.CheckSource(File.Exists(Path.Combine(source, "level.dat")));
        string folder;
        if (string.IsNullOrWhiteSpace(newFolder))
        {
            string name = SanitizeFolder(Path.GetFileName(source));
            if (Exists(Path.Combine(root, name)))
            {
                string suffix = plan.CollisionSuffix();
                name = name.Substring(0, Math.Min(name.Length, 120 - suffix.Length)).TrimEnd() + suffix;
            }
            folder = UniqueFolder(root, name);
        }
        else
        {
            string invalid = ValidateFolderName(newFolder);
            if (invalid.Length > 0) throw new ArgumentException(invalid);
            folder = newFolder!;
        }

        Directory.CreateDirectory(root);
        string target = SaveSafety.Child(root, folder);
        using var held = SaveSafety.Lock(I18nCore.Tr("复制存档"), source, target);
        if (Exists(target)) throw new IOException(I18nCore.Tr("已经有同名的存档文件夹") + ": " + folder);
        EnsureNotLocked(source);
        string stage = Path.Combine(root, ".tipcl-copy-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stage);
            CopyWorldFiles(source, stage, progress);
            ResetWorldId(stage);
            if (!string.IsNullOrWhiteSpace(newLevelName)) SetLevelName(stage, newLevelName!.Trim());
            EnsureNotLocked(source);
            SaveSafety.RejectLink(root);
            SaveSafety.RejectLink(target);
            Directory.Move(stage, target);
            return target;
        }
        finally { TryDeleteDir(stage); }
    }

    // Version and AI instance clones own an unpublished staging directory. World
    // identity and transient locks still obey the same invariants as a manual copy.
    internal static void StageClonedWorld(string source, string stage)
    {
        using var held = SaveSafety.Lock(I18nCore.Tr("复制存档"), source);
        EnsureNotLocked(source);
        Directory.CreateDirectory(stage);
        CopyWorldFiles(source, stage, null);
        ResetWorldId(stage);
        EnsureNotLocked(source);
    }

    private static void CopyWorldFiles(string source, string stage, Action<string, long, long>? progress, Func<bool>? cancel = null)
    {
        string Relative(string path) => path.Substring(source.Length).TrimStart(Path.DirectorySeparatorChar);
        var files = SaveSafety.WorldFiles(source, dir => Directory.CreateDirectory(Path.Combine(stage, Relative(dir))));
        int done = 0;
        byte[] buffer = new byte[81920];
        foreach (var file in files)
        {
            if (cancel?.Invoke() == true) throw new TaskCancelled();
            string rel = Relative(file.Path);
            SaveSafety.RejectLink(file.Path);
            using (var input = File.OpenRead(file.Path))
                WriteWorldFile(Path.Combine(stage, rel), input, file.Length, file.Changed, buffer, cancel);
            progress?.Invoke(rel, ++done, files.Length);
        }
        if (cancel?.Invoke() == true) throw new TaskCancelled();
        if (!files.SequenceEqual(SaveSafety.WorldFiles(source)))
            throw new IOException(I18nCore.Tr("复制期间存档已变更，请重试。"));
    }

    private static void WriteWorldFile(string path, Stream input, long length, DateTime stamp, byte[] buffer, Func<bool>? cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            SaveSafety.CopyExactly(input, output, length, buffer, cancel);
        try { File.SetLastWriteTimeUtc(path, stamp); } catch (IOException) { }
    }

    /// <summary>Manual imports never replace an existing world. Returns the actual published path.</summary>
    public static string Import(string source, string dstSavesDir, Action<string, long, long>? progress = null)
    {
        using var lease = BusinessServices.Hold(WorldImportPlan.Capability);
        return ImportWorld(source, dstSavesDir, WorldImportPlan.Current(CompositionHost.Current), false, progress, null);
    }

    internal static string ImportWorld(string source, string root, WorldImportPlan plan, bool catalog,
        Action<string, long, long>? progress, Func<bool>? cancel)
    {
        plan.RequireAvailable();
        void CheckCancel()
        {
            if (cancel?.Invoke() == true) throw new TaskCancelled();
        }
        CheckCancel();
        source = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
        root = Path.GetFullPath(root);
#if NETFRAMEWORK
        for (string? part = source; !string.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
            SaveSafety.RejectLink(part);
#else
        LauncherDiscovery.NoLinks(source);
#endif
        SaveSafety.RejectLink(Path.GetDirectoryName(root)!);
        SaveSafety.RejectLink(root);
        if (SaveSafety.Inside(source, root)) throw new InvalidDataException(I18nCore.Tr("不能把存档导入自身。"));
        Directory.CreateDirectory(root);
        bool directory = Directory.Exists(source);
        if (!directory && !File.Exists(source)) throw new FileNotFoundException(I18nCore.Tr("文件不存在"), source);
        if (directory ? Directory.Exists(Path.Combine(source, "db")) :
            Path.GetExtension(source).Equals(".mcworld", StringComparison.OrdinalIgnoreCase)) throw BedrockImportError();

        string name = directory ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        string prefix = "";
        using var file = directory ? null : new FullClientArchive.ArchiveFile(source);
        using var zip = file == null ? null : new ZipArchive(file, ZipArchiveMode.Read);
        if (zip != null)
        {
            SaveSafety.ValidateArchive(zip);
            file!.DirectoryRead();
            var levels = zip.Entries.Select(e => e.FullName.Replace('\\', '/'))
                .Where(n => string.Equals(Path.GetFileName(n), "level.dat", StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            if (levels.Count > 1) throw new InvalidDataException(I18nCore.Tr("压缩包包含多个世界，请分别导入"));
            if (levels.Count != 1 || !levels[0].EndsWith("level.dat", StringComparison.Ordinal))
                throw new InvalidDataException(I18nCore.Tr("压缩包里没有 level.dat，不是 Minecraft 世界"));
            prefix = levels[0].Substring(0, levels[0].Length - "level.dat".Length);
            if (zip.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith(prefix + "db/", StringComparison.OrdinalIgnoreCase)))
                throw BedrockImportError();
            if (!plan.AcceptsArchive(prefix.Count(c => c == '/')))
                throw new InvalidDataException(I18nCore.Tr("当前导入规则不接受嵌套这么深的世界。"));
            if (prefix.Length > 0) name = Path.GetFileName(prefix.TrimEnd('/'));
        }
        else
        {
            if (!LooksLikeWorld(source) || !plan.AcceptsDirectory(File.Exists(Path.Combine(source, "level.dat"))))
                throw new InvalidDataException(I18nCore.Tr("这个文件夹不是 Minecraft 世界（没有 level.dat）"));
            EnsureImportSourceIdle(source);
        }

        string conflict = plan.Conflict(catalog);
        string target = SaveSafety.Child(root, conflict == "number" ? UniqueFolder(root, name) : name);
        if (SaveSafety.Inside(target, source)) throw new InvalidDataException(I18nCore.Tr("不能把存档导入自身。"));
        using var held = SaveSafety.Lock(I18nCore.Tr("导入存档"), target);
        bool replace = Exists(target);
        if (replace && (conflict != "protect" || !Directory.Exists(target) || !LooksLikeWorld(target)))
            throw new IOException(I18nCore.Tr("已有同名文件或存档，未导入。"));
        var previous = replace ? SaveSafety.WorldFiles(target) : null;
        var timestamp = replace ? Directory.GetLastWriteTimeUtc(target) : default;
        if (replace) EnsureNotLocked(target);
        string stage = Path.Combine(root, ".tipcl-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stage);
            if (zip != null)
            {
                byte[] buffer = new byte[81920];
                int done = 0;
                foreach (var entry in zip.Entries)
                {
                    CheckCancel();
                    string full = entry.FullName.Replace('\\', '/');
                    if (!full.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    string rel = full.Substring(prefix.Length);
                    if (rel.Length == 0 || SaveSafety.Transient(rel)) continue;
                    if (rel.EndsWith("/", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(Path.Combine(stage, rel));
                        continue;
                    }
                    using Stream input = entry.Open();
                    WriteWorldFile(Path.Combine(stage, rel), input, entry.Length, entry.LastWriteTime.UtcDateTime, buffer, cancel);
                    progress?.Invoke(rel, ++done, zip.Entries.Count);
                }
            }
            else
            {
                CopyWorldFiles(source, stage, progress, cancel);
                EnsureImportSourceIdle(source);
            }
            ResetWorldId(stage);
            CheckCancel();
            SaveSafety.RejectLink(root);
            SaveSafety.RejectLink(target);
            if (previous == null) Directory.Move(stage, target);
            else
            {
                EnsureNotLocked(target);
                if (Directory.GetLastWriteTimeUtc(target) != timestamp || !previous.SequenceEqual(SaveSafety.WorldFiles(target)))
                    throw new IOException(I18nCore.Tr("目标存档已变更，请重新确认。"));
                string backupName = name + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                string backup = SaveSafety.Child(root, backupName);
                for (int n = 2; Exists(backup); n++) backup = SaveSafety.Child(root, backupName + "-" + n);
                CheckCancel();
                Directory.Move(target, backup);
                try { Directory.Move(stage, target); }
                catch
                {
                    if (!Exists(target)) Directory.Move(backup, target);
                    throw;
                }
            }
            return target;
        }
        finally { TryDeleteDir(stage); }
    }

    private static InvalidDataException BedrockImportError() => new(I18nCore.Tr(
        "基岩世界必须经过基岩存档入口选择迁入或转换，不能直接解压进 Java saves"));

    private static void EnsureImportSourceIdle(string source)
    {
        if (WorldLocks.IsBusy(source)) throw new IOException(I18nCore.Tr("存档正被占用，请先退出游戏"));
        EnsureNotLocked(source);
    }
}
