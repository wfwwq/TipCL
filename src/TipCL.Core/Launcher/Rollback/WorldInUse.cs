// 世界是否正被游戏（或别的进程）占用的公共判定：回滚写回、抢 session.lock、插件列世界都走这里。
//   · Windows：用 FileShare.None 试开 session.lock 与目标文件（立即关闭）。MC 常驻打开 region / session.lock，独占打开会失败。
//   · Linux：Java 的 FileChannel.lock 是 fcntl 记录锁，.NET 在 Unix 上的 FileShare.None 是 flock，两套锁互不冲突；
//     MC 也不给 region 加锁，rename 替换在 Linux 一定成功。所以再扫 /proc/<pid>/fd：除本进程外任何进程打开了世界目录下的
//     文件就算占用（参考 SaveSync.IsLocked）。/proc 读不了时判不准，宁可拦。
//     flock 试开也照做：能拦住本进程或其它 .NET 进程开着的句柄。
// 没有用 fcntl(F_GETLK) 探测 session.lock：struct flock 布局随架构变，而 Java 持锁时必然开着该文件，/proc 扫描已经覆盖。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public static class WorldInUse
{
    /// <summary>
    /// 世界是否正被占用。返回 true 时 <paramref name="reason"/> 说明是哪个文件 / 哪个进程（或为什么判不准）。
    /// <paramref name="targetFiles"/> 是要写的文件（可为 null）；不存在的跳过。只探测，不创建任何文件。
    /// <paramref name="checkSessionLock"/> = false：调用方自己已经拿着 session.lock 时用（否则会把自己判成占用）。
    /// </summary>
    public static bool Check(string worldDir, IEnumerable<string>? targetFiles, out string reason, bool checkSessionLock = true)
    {
        reason = "";
        List<string> busy = new List<string>();
        if (checkSessionLock)
        {
            string lockPath = Path.Combine(worldDir, "session.lock");
            if (File.Exists(lockPath) && !CanOpenExclusive(lockPath)) busy.Add(lockPath);
        }
        if (targetFiles != null)
        {
            foreach (string p in targetFiles)
            {
                if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                if (!CanOpenExclusive(p)) busy.Add(p);
            }
        }
        if (busy.Count > 0)
        {
            reason = I18nCore.Tr("文件正被其它程序占用：{files}")
                .Replace("{files}", string.Join(", ", busy.Take(5).Select(Path.GetFileName)));
            return true;
        }
        if (OperatingSystem.IsLinux())
        {
            return ScanProc(worldDir, "/proc", out reason);
        }
        return false;
    }

    /// <summary>用 FileShare.None 试开并立即关闭；打不开（被占 / 没权限）都算不能写。</summary>
    private static bool CanOpenExclusive(string path)
    {
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
            }
            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Linux：扫 /proc/&lt;pid&gt;/fd，除本进程外有谁开着世界目录里的文件。返回 true = 占用或判不准。</summary>
    internal static bool ScanProc(string worldDir, string procRoot, out string reason)
    {
        reason = "";
        List<string> prefixes = new List<string>();
        try
        {
            string full = Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar);
            prefixes.Add(full);
            // RC-07：/proc 里显示的是真实路径；只解析最后一级链接不够（versions/<id>/saves 本身是指向实例 saves 的链接时
            // 世界目录不是链接，父目录才是）。WorldLocks.RealPath 逐级解析每一级父目录。
            try
            {
                string real = WorldLocks.RealPath(full).TrimEnd(Path.DirectorySeparatorChar);
                if (real.Length > 0 && !prefixes.Contains(real)) prefixes.Add(real);
            }
            catch (Exception)
            {
            }
            try
            {
                FileSystemInfo? real = new DirectoryInfo(full).ResolveLinkTarget(true);
                if (real != null)
                {
                    string target = Path.GetFullPath(real.FullName).TrimEnd(Path.DirectorySeparatorChar);
                    if (!prefixes.Contains(target)) prefixes.Add(target);
                }
            }
            catch (Exception)
            {
                // 不是链接 / 解析失败：只按原路径比
            }
        }
        catch (Exception)
        {
            reason = I18nCore.Tr("世界路径无法解析，判断不了是否正被使用");
            return true;
        }

        string[] procs;
        try
        {
            procs = Directory.GetDirectories(procRoot);
        }
        catch (Exception)
        {
            reason = I18nCore.Tr("读不到 /proc，判断不了游戏是否还开着");
            return true;
        }
        string self = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (string proc in procs)
        {
            string pid = Path.GetFileName(proc);
            if (pid.Length == 0 || !pid.All(char.IsDigit) || pid == self) continue;
            bool cannotInspect = false;
            IEnumerable<string> fds;
            try
            {
                fds = Directory.EnumerateFileSystemEntries(Path.Combine(proc, "fd")).ToList();
            }
            catch (Exception)
            {
                cannotInspect = true;
                fds = Array.Empty<string>();
            }
            foreach (string fd in fds)
            {
                string? target;
                try
                {
                    // ResolveLinkTarget reports a vanished descriptor at readlink time. LinkTarget
                    // instead returns null for both ENOENT and unreadable entries; a later
                    // Exists check can then see a different descriptor reusing that number.
                    target = File.ResolveLinkTarget(fd, returnFinalTarget: false)?.FullName;
                }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                catch (Exception)
                {
                    cannotInspect = true;
                    continue;
                }
                if (string.IsNullOrEmpty(target))
                {
                    // The entry existed but did not expose a link target.
                    cannotInspect = true;
                    continue;
                }
                const string deleted = " (deleted)";
                if (target.EndsWith(deleted, StringComparison.Ordinal)) target = target.Substring(0, target.Length - deleted.Length);
                foreach (string dir in prefixes)
                {
                    if (target == dir || target.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    {
                        reason = I18nCore.Tr("进程 {name}（{pid}）正打开着 {file}")
                            .Replace("{name}", ProcName(proc))
                            .Replace("{pid}", pid)
                            .Replace("{file}", Path.GetFileName(target));
                        return true;
                    }
                }
            }
            if (cannotInspect && CouldBeGame(proc))
            {
                reason = I18nCore.Tr("读不到进程 {name}（{pid}）打开的文件，它可能是正在运行的游戏")
                    .Replace("{name}", ProcName(proc))
                    .Replace("{pid}", pid);
                return true;
            }
        }
        return false;
    }

    // Only consult names when file handles are inaccessible. A readable JVM holding
    // another world's files is not a reason to block this one. Never read arguments:
    // those can include access tokens and unrelated users' private data.
    private static bool CouldBeGame(string procDir)
    {
        static bool IsGameName(string? name) => name != null &&
            (name.StartsWith("java", StringComparison.OrdinalIgnoreCase) ||
             name.StartsWith("minecraft", StringComparison.OrdinalIgnoreCase));
        if (IsGameName(ProcName(procDir))) return true;
        try
        {
            // A JVM can change its main thread name. Use only the executable basename.
            return IsGameName(Path.GetFileName(new FileInfo(Path.Combine(procDir, "exe")).LinkTarget));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static string ProcName(string procDir)
    {
        try
        {
            return File.ReadAllText(Path.Combine(procDir, "comm")).Trim();
        }
        catch (Exception)
        {
            return "?";
        }
    }
}
