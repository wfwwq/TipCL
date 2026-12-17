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
        DateTime? previous = replace ? CheckImportTarget(target) : null;
        string stage = Path.Combine(root, ".tipcl-import-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stage);
            byte[] buffer = new byte[81920];
            int done = 0;
            void Write(string rel, Stream input, long length, DateTime stamp, int total)
            {
                string path = Path.Combine(stage, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    SaveSafety.CopyExactly(input, output, length, buffer, cancel);
                try { File.SetLastWriteTimeUtc(path, stamp); } catch (IOException) { }
                progress?.Invoke(rel, ++done, total);
            }
            if (zip != null)
            {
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
                    Write(rel, input, entry.Length, entry.LastWriteTime.UtcDateTime, zip.Entries.Count);
                }
            }
            else
            {
                var files = SaveSafety.Files(source);
                foreach (string path in files)
                {
                    CheckCancel();
                    string rel = Rel(source, path);
                    if (SaveSafety.Transient(rel)) continue;
                    SaveSafety.RejectLink(path);
                    using var input = File.OpenRead(path);
                    Write(rel, input, input.Length, File.GetLastWriteTimeUtc(path), files.Count);
                }
                EnsureImportSourceIdle(source);
            }
            ResetWorldId(stage);
            CheckCancel();
            SaveSafety.RejectLink(root);
            SaveSafety.RejectLink(target);
            if (!replace) Directory.Move(stage, target);
            else
            {
                if (CheckImportTarget(target) != previous)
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

    private static DateTime CheckImportTarget(string target)
    {
        SaveSafety.Files(target);
        EnsureNotLocked(target);
        return Directory.GetLastWriteTimeUtc(target);
    }
}
