using System;
using System.IO;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public static partial class NodeRuntime
{
    private static readonly object ProvisionLock = new object();

    /// <summary>Resolve only. No startup, enable or package operation may silently install Node.</summary>
    internal static NodeInfo Ensure(PluginDirs dirs, string range = "")
    {
        NodeInfo node = Locate(dirs, range);
        if (node == null)
            throw new ValueError(I18nCore.Tr("未找到兼容的 Node，请在扩展的版本与运行管理中安装。"));
        return node;
    }

    public static int PreferredMajor(string range)
    {
        foreach (int candidate in new[] { 24, 22, 26 })
            if (Satisfies(candidate + ".999.999", range) || Satisfies(candidate + ".0.0", range)
                || (SemVer.TryParse(range?.TrimStart('=', 'v'))?.Major ?? 0) == candidate)
                return candidate;
        throw new ValueError(I18nCore.Tr("未找到兼容的 Node，请在扩展的版本与运行管理中安装。"));
    }

    private static IDisposable AcquireProvisionLock(PluginDirs dirs, CancellationToken token)
    {
        Directory.CreateDirectory(dirs.RuntimeRoot);
        DateTime deadline = DateTime.UtcNow.AddMinutes(10);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(dirs.RuntimeRoot, ".node-install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException)
            {
                if (DateTime.UtcNow > deadline) throw new RuntimeError(I18nCore.Tr("等待另一个 Node 安装任务超时"));
                Thread.Sleep(200);
            }
        }
    }

    public static bool Satisfies(string version, string range)
        => (SemVer.TryParse(version)?.Major ?? 0) >= MinMajor
           && (string.IsNullOrEmpty(range) || SemVer.Satisfies(version, range));

    /// <summary>先执行暂存中的 Node 验证，再替换；替换失败恢复旧目录。</summary>
    internal static string CommitRuntime(string staging, string target, string relativeExe, string requiredRange, string offeredVersion)
    {
        // A probe is safe only on the private, checksum-verified download path.
        string version = offeredVersion == null ? null : ProbeVersion(Path.Combine(staging, relativeExe));
        if (offeredVersion != null && (!Satisfies(version, requiredRange) || offeredVersion != version))
            throw new RuntimeError(I18nCore.Tr("下载的 Node 无法运行或版本过旧，原运行时未改动"));
        if (FindNpmCli(Path.Combine(staging, relativeExe)) == null)
            throw new RuntimeError(I18nCore.Tr("下载的 Node 缺少 npm，原运行时未改动"));
        string backup = target + ".previous-" + Guid.NewGuid().ToString("N");
        bool had = Directory.Exists(target);
        if (had) Directory.Move(target, backup);
        try { Directory.Move(staging, target); }
        catch
        {
            if (had) Directory.Move(backup, target);
            throw;
        }
        try { if (had) Utils.RemoveTree(backup); } catch { }
        return version;
    }
}
