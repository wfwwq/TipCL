using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher.Rollback;

namespace TipCL.Core.Launcher;

public sealed class LauncherImportResult
{
    public List<string> Imported = new List<string>();
    public List<string> Skipped = new List<string>();
}

/// <summary>单独导入选中内容：源只读、目标不覆盖、同盘暂存，取消或失败撤回本次新增内容。</summary>
public static class LauncherDataImport
{
    private static readonly object Gate = new object();
    private const long MaxImportBytes = 64L << 30;

    // A removed selection must not silently turn into the root instance in single-root mode.
    internal static Instance ResolveTarget(string exactName)
    {
        var instance = new Instance(exactName);
        if (instance.name != exactName || !Instances.ListInstances().Contains(exactName))
            throw new IOException(I18nCore.Tr("请选择已安装的目标版本"));
        ExternalInstances.RequireManaged(instance);
        return instance;
    }

    // VersionSettings.ApplyIsolation may not have created the shared link yet.
    // Resolve the known target without creating links or following arbitrary ones.
    internal static string ContentDirectory(Instance target, string version, string kind)
    {
        var settings = VersionSettings.Load(target, version);
        string game = VersionSettings.GameDir(target, version, settings);
        NoLinks(game);
        string local = Path.Combine(game, kind);
        bool shared = Py.S(settings.Get("isolation")) == (kind == "mods" ? "saves" : "mods");
        if (shared)
        {
            string expected = Path.Combine(target.path, kind);
            NoLinks(expected);
            if (Directory.Exists(local))
            {
                if (LauncherDiscovery.IsLink(local))
                {
                    var link = Directory.ResolveLinkTarget(local, returnFinalTarget: false);
                    if (link == null || !LauncherDiscovery.SamePath(link.FullName, expected))
                        throw new IOException(I18nCore.Tr("运行目录不存在，请选择正确目录"));
                }
                else if (Directory.EnumerateFileSystemEntries(local).Any()) return local;
            }
            else SaveSafety.RejectLink(local);
            return expected;
        }
        NoLinks(local);
        return local;
    }

    public static string Compatibility(LauncherCandidate source, Instance target, string version, bool mods)
    {
        var identity = LauncherDiscovery.Identity(target.path, version);
        var warnings = new List<string>();
        if (source.MinecraftVersion.Length == 0 || identity.Item1.Length == 0
            || source.MinecraftVersion != identity.Item1)
            warnings.Add(I18nCore.Tr("游戏版本不同或未识别：") + source.MinecraftVersion + " → " + identity.Item1);
        if (mods && (source.Loader == "vanilla" || source.Loader != identity.Item2))
            warnings.Add(I18nCore.Tr("模组加载器不同或未识别：") + source.Loader + " → " + identity.Item2);
        return string.Join(I18nCore.Tr("；"), warnings);
    }

    public static LauncherImportResult Copy(LauncherCandidate source, Instance target, string version,
        IEnumerable<string> mods, IEnumerable<string> worlds, bool allowMismatch = false,
        CancellationToken cancellation = default, IProgress<string> progress = null)
    {
        ExternalInstances.RequireManaged(target);
        cancellation.ThrowIfCancellationRequested();
        if (!Instances.ListInstances().Contains(target.name)) throw new IOException(I18nCore.Tr("请选择已安装的目标版本"));
        var modNames = mods.Distinct(LauncherDiscovery.PathComparer).ToList();
        var worldNames = worlds.Distinct(LauncherDiscovery.PathComparer).ToList();
        if (modNames.Count + worldNames.Count == 0) throw new IOException(I18nCore.Tr("请先勾选要导入的模组或世界"));
        Utils.SafeVersionId(version);
        if (!target.HasVersion(version)) throw new IOException(I18nCore.Tr("请选择已安装的目标版本"));
        if (!allowMismatch && Compatibility(source, target, version, modNames.Count > 0).Length > 0)
            throw new IOException(I18nCore.Tr("请先确认版本/加载器兼容性"));
        string destination = VersionSettings.GameDir(target, version);
        string origin = LauncherDiscovery.FullPath(source.GameDirectory);
        string modFolder = modNames.Count > 0 ? ContentDirectory(target, version, "mods") : null;
        string saveFolder = worldNames.Count > 0 ? ContentDirectory(target, version, "saves") : null;
        if (new[] { destination, modFolder, saveFolder }.Any(path => path != null && (Inside(path, origin) || Inside(origin, path))))
            throw new IOException(I18nCore.Tr("来源与目标目录相同或互相包含，无需重复导入"));
        foreach (string name in modNames)
            if (!LauncherDiscovery.IsMod(name) || !source.Mods.Contains(name)) throw new IOException(I18nCore.Tr("模组不在扫描结果中：") + name);
        foreach (string name in worldNames)
            if (!source.Worlds.Contains(name)) throw new IOException(I18nCore.Tr("世界不在扫描结果中：") + name);

        lock (Gate)
        {
            cancellation.ThrowIfCancellationRequested();
            NoLinks(origin);
            NoLinks(destination);
            Directory.CreateDirectory(destination);
            string stage = Path.Combine(destination, ".tipcl-launcher-import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            var pending = new List<Tuple<string, string>>();
            var committed = new List<string>();
            var result = new LauncherImportResult();
            long remaining = MaxImportBytes;
            IDisposable publishLocks = null;
            try
            {
                foreach (string name in modNames)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string src = Leaf(Path.Combine(origin, "mods"), name);
                    string dst = Leaf(modFolder, name);
                    NoLinks(src);
                    NoLinks(dst);
                    if (File.Exists(dst) || Directory.Exists(dst)) { result.Skipped.Add("mods/" + name); continue; }
                    string temp = Path.Combine(stage, "mods", name);
                    progress?.Report(I18nCore.Tr("复制模组：") + name);
                    CopyFile(src, temp, cancellation, ref remaining);
                    pending.Add(Tuple.Create(temp, dst));
                }
                foreach (string name in worldNames)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string src = Leaf(Path.Combine(origin, "saves"), name);
                    NoLinks(src);
                    if (!File.Exists(Path.Combine(src, "level.dat"))) throw new IOException(I18nCore.Tr("存档已移动：") + name);
                    if (BedrockWorlds.IsBedrockDirectory(src)) throw new IOException(I18nCore.Tr("请选择基岩版存档入口"));
                    if (WorldInUse.Check(src, null, out string busyReason)) throw new IOException(I18nCore.Tr("世界正被占用：") + busyReason);
                    if (WorldLocks.IsBusy(src)) throw new IOException(I18nCore.Tr("存档正被 TipCL 使用：") + name);
                    string saves = saveFolder;
                    NoLinks(saves);
                    string newName = SaveManager.UniqueFolder(saves, name);
                    // 同批次的重命名结果也必须去重。
                    while (pending.Any(p => LauncherDiscovery.SamePath(p.Item2, Path.Combine(saves, newName))))
                        newName = SaveManager.SanitizeFolder(name) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    string temp = Path.Combine(stage, "saves", newName);
                    progress?.Report(I18nCore.Tr("复制世界：") + name);
                    var stamps = WorldImportFiles.Snapshot(src, cancellation);
                    int visited = 0;
                    foreach (string file in stamps.Keys)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string rel = Path.GetRelativePath(src, file);
                        if (SaveSafety.Transient(rel) || rel.StartsWith("tipcl" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                        if (++visited % 200 == 0) progress?.Report(I18nCore.Tr("已复制 ") + visited + I18nCore.Tr(" 个世界文件"));
                        CopyFile(file, Path.Combine(temp, rel), cancellation, ref remaining);
                    }
                    WorldImportFiles.Unchanged(src, stamps, cancellation);
                    if (WorldInUse.Check(src, null, out string changedReason) || WorldLocks.IsBusy(src))
                        throw new IOException(I18nCore.Tr("世界在复制期间开始运行：") + changedReason);
                    pending.Add(Tuple.Create(temp, SaveSafety.Child(saves, newName)));
                }
                // Lock new destinations only: locking a foreign source would write
                // TipCL markers into it. Source consistency is checked above.
                if (worldNames.Count > 0)
                {
                    NoLinks(Path.Combine(Path.GetDirectoryName(saveFolder), "backups", "timemachine", ".locks"));
                    publishLocks = SaveSafety.Lock(I18nCore.Tr("导入世界"), pending.Where(p => Directory.Exists(p.Item1)).Select(p => p.Item2).ToArray());
                }
                // 暂存全部成功后才发布，任何重名竞争都失败，不覆盖用户文件。
                foreach (var item in pending)
                {
                    cancellation.ThrowIfCancellationRequested();
                    NoLinks(item.Item2);
                    Directory.CreateDirectory(Path.GetDirectoryName(item.Item2));
                    if (Directory.Exists(item.Item1)) Directory.Move(item.Item1, item.Item2);
                    else File.Move(item.Item1, item.Item2);
                    committed.Add(item.Item2);
                    result.Imported.Add(item.Item2);
                }
                return result;
            }
            catch
            {
                foreach (string path in committed.AsEnumerable().Reverse())
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true);
                    else if (File.Exists(path)) File.Delete(path);
                }
                throw;
            }
            finally
            {
                try { publishLocks?.Dispose(); }
                finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            }
        }
    }

    private static bool Inside(string child, string parent)
    {
        child = LauncherDiscovery.FullPath(child);
        parent = LauncherDiscovery.FullPath(parent);
        return LauncherDiscovery.PathComparer.Equals(child, parent)
            || child.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static string Leaf(string root, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".."
            || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name != Path.GetFileName(name))
            throw new IOException(I18nCore.Tr("非法文件名：") + name);
        return Path.Combine(root, name);
    }

    private static void NoLinks(string path) => LauncherDiscovery.NoLinks(path);

    private static void CopyFile(string source, string destination, CancellationToken cancellation, ref long remaining)
    {
        NoLinks(source);
        Directory.CreateDirectory(Path.GetDirectoryName(destination));
        using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            byte[] buffer = new byte[128 * 1024];
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                if ((remaining -= count) < 0) throw new IOException(I18nCore.Tr("导入内容大小超出限制"));
                output.Write(buffer, 0, count);
            }
        }
    }
}
