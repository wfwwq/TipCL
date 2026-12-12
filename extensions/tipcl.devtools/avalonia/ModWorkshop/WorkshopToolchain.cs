// AI-workshop：工具链供给（JDK + Gradle）与构建命令执行。 // i18n:ignore-file(这里的中文是任务日志 / 工具结果,界面文案在 WorkshopText.cs)
//
// 三条硬约束：
//   1. 只下官方地址（Adoptium / services.gradle.org），有 checksum 就校验，没有就拒绝装；
//   2. 解压不许写到目标目录之外（TarFile / ZipFile 自带越界检查，这里再兜一道）；
//   3. 子进程只允许跑工具链里的可执行文件、只允许在工坊目录里跑、只允许一条参数表（不经 shell）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Formats.Tar;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>工坊目录布局（所有路径都从 Utils.ROOT 推导，测试换 root 即隔离）。</summary>
public static class WorkshopPaths
{
    public static string Root => Path.Combine(Utils.ROOT, "cache", "mod_workshop");

    public static string ToolchainRoot => Path.Combine(Root, "toolchain");

    public static string ProjectsRoot => Path.Combine(Root, "projects");

    public static string JdkDir(int major) => Path.Combine(ToolchainRoot, "jdk-" + major);

    public static string GradleDir(string version) => Path.Combine(ToolchainRoot, "gradle-" + version);

    /// <summary>只有内容齐全才写这个标记；半截目录不会被当成可用工具链。</summary>
    public static string ReadyMarker(string dir) => Path.Combine(dir, ".tipcl_ready");
}

/// <summary>默认工具链供给：Adoptium JDK + Gradle 官方分发包。</summary>
public sealed class WorkshopToolchainProvider : IWorkshopToolchainProvider
{
    private const long MaxDownloadBytes = 512L * 1024 * 1024;

    /// <summary>同一个组合并发构建时只下载一次。</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<WorkshopToolchain> EnsureAsync(WorkshopCombo combo, Action<string> log, CancellationToken ct)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string jdkHome = await EnsureJdkAsync(combo.JavaMajor, log, ct).ConfigureAwait(false);
            string gradleHome = await EnsureGradleAsync(combo.GradleVersion, log, ct).ConfigureAwait(false);
            string gradleUserHome = Path.Combine(WorkshopPaths.ToolchainRoot, "gradle-user-home");
            Directory.CreateDirectory(gradleUserHome);
            return new WorkshopToolchain(WorkshopPaths.ToolchainRoot, jdkHome, gradleHome, gradleUserHome);
        }
        finally
        {
            Gate.Release();
        }
    }

    // ─────────────────────────────── JDK ───────────────────────────────

    private async Task<string> EnsureJdkAsync(int major, Action<string> log, CancellationToken ct)
    {
        string dir = WorkshopPaths.JdkDir(major);
        if (File.Exists(WorkshopPaths.ReadyMarker(dir)))
        {
            return dir;
        }
        Directory.CreateDirectory(WorkshopPaths.ToolchainRoot);
        log("下载 JDK " + major + "（Adoptium 官方包）…");
        (string link, string checksum) = await ResolveAdoptiumPackageAsync(major, ct).ConfigureAwait(false);
        string archive = Path.Combine(WorkshopPaths.ToolchainRoot, "jdk-" + major + ArchiveExt(link));
        await DownloadAsync(link, archive, checksum, log, ct).ConfigureAwait(false);
        string staging = dir + ".staging-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        try
        {
            log("解压 JDK…");
            ExtractArchive(archive, staging);
            string home = FindHome(staging, "java") ?? throw new IOException("JDK 包里找不到 bin/java（下载到的可能是坏包）");
            ReplaceDir(home, dir);
            MakeBinExecutable(dir);
            TryDelete(staging);   // ReplaceDir 把里面的目录整体搬走了，留下的是空壳
            File.WriteAllText(WorkshopPaths.ReadyMarker(dir), major.ToString());
            return dir;
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
        finally
        {
            TryDeleteFile(archive);
        }
    }

    /// <summary>走 Adoptium 的 assets 接口拿「确切的包 + sha256」，而不是 latest/binary 那种不带校验的直链。</summary>
    internal static async Task<(string Link, string Checksum)> ResolveAdoptiumPackageAsync(int major, CancellationToken ct)
    {
        string os = Utils.IS_WINDOWS ? "windows" : (Utils.IS_MAC ? "mac" : "linux");
        string arch = Utils.ARCH switch { "arm64" => "aarch64", "x86" => "x86", _ => "x64" };
        string url = "https://api.adoptium.net/v3/assets/latest/" + major + "/hotspot?architecture=" + arch +
                     "&image_type=jdk&os=" + os + "&vendor=eclipse";
        string text = await Net.Http.GetStringAsync(url, ct).ConfigureAwait(false);
        return ParseAdoptiumAssets(text);
    }

    /// <summary>解析 assets 响应；抽成 internal 便于用固定 JSON 做单测（不联网）。</summary>
    internal static (string Link, string Checksum) ParseAdoptiumAssets(string json)
    {
        object? parsed = PyJson.Loads(json);
        foreach (object row in Py.ListOr(parsed))
        {
            PyDict binary = Py.D(Py.D(row).Get("binary"));
            PyDict package = Py.D(binary.Get("package"));
            string link = Py.S(package.Get("link"));
            string checksum = Py.S(package.Get("checksum"));
            if (link.Length > 0 && checksum.Length == 64)
            {
                return (link, checksum.ToLowerInvariant());
            }
        }
        throw new IOException("Adoptium 没有可用的 JDK 包（接口返回里没有带 sha256 的包）");
    }

    // ────────────────────────────── Gradle ──────────────────────────────

    private async Task<string> EnsureGradleAsync(string version, Action<string> log, CancellationToken ct)
    {
        string dir = WorkshopPaths.GradleDir(version);
        if (File.Exists(WorkshopPaths.ReadyMarker(dir)))
        {
            return dir;
        }
        Directory.CreateDirectory(WorkshopPaths.ToolchainRoot);
        string link = "https://services.gradle.org/distributions/gradle-" + version + "-bin.zip";
        log("下载 Gradle " + version + "…");
        string checksum = (await Net.Http.GetStringAsync(link + ".sha256", ct).ConfigureAwait(false)).Trim().ToLowerInvariant();
        if (checksum.Length != 64)
        {
            throw new IOException("Gradle 的 sha256 校验值格式不对，拒绝安装");
        }
        string archive = Path.Combine(WorkshopPaths.ToolchainRoot, "gradle-" + version + "-bin.zip");
        await DownloadAsync(link, archive, checksum, log, ct).ConfigureAwait(false);
        string staging = dir + ".staging-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        try
        {
            log("解压 Gradle…");
            ExtractArchive(archive, staging);
            string home = FindHome(staging, Utils.IS_WINDOWS ? "gradle.bat" : "gradle")
                          ?? throw new IOException("Gradle 包里找不到 bin/gradle");
            ReplaceDir(home, dir);
            // ZipFile 在 Unix 上不还原权限位:不解这一下,gradle 脚本会以 0644 落地,执行时 EACCES。
            MakeBinExecutable(dir);
            TryDelete(staging);
            File.WriteAllText(WorkshopPaths.ReadyMarker(dir), version);
            return dir;
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
        finally
        {
            TryDeleteFile(archive);
        }
    }

    // ────────────────────────────── 下载 / 解压 ──────────────────────────────

    private static string ArchiveExt(string link)
    {
        if (link.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
        {
            return ".tar.gz";
        }
        return link.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ".zip" : ".tar.gz";
    }

    private static async Task DownloadAsync(string url, string path, string sha256, Action<string> log, CancellationToken ct)
    {
        using HttpResponseMessage resp = await Net.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;
        if (total is > MaxDownloadBytes)
        {
            throw new IOException("下载包太大（" + (total / 1024 / 1024) + " MB），拒绝下载");
        }
        string part = path + ".part";
        long written = 0;
        using (var sha = SHA256.Create())
        using (Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] buffer = new byte[81920];
            int lastReport = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                sha.TransformBlock(buffer, 0, n, null, 0);
                written += n;
                if (written > MaxDownloadBytes)
                {
                    throw new IOException("下载超过上限，已中止");
                }
                int pct = total is > 0 ? (int)(written * 100 / total!.Value) : -1;
                if (pct >= 0 && pct / 10 != lastReport)
                {
                    lastReport = pct / 10;
                    log("已下载 " + pct + "%");
                }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            string actual = Convert.ToHexString(sha.Hash ?? Array.Empty<byte>()).ToLowerInvariant();
            if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
            {
                dst.Dispose();
                TryDeleteFile(part);
                throw new IOException("sha256 校验失败，已删除下载的包（期望 " + sha256 + "，实际 " + actual + "）");
            }
        }
        File.Move(part, path, overwrite: true);
    }

    private static void ExtractArchive(string archive, string dest)
    {
        Directory.CreateDirectory(dest);
        string fullDest = Path.GetFullPath(dest);
        if (archive.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(archive, dest, overwriteFiles: true);
        }
        else
        {
            using FileStream file = File.OpenRead(archive);
            using var gz = new GZipStream(file, CompressionMode.Decompress);
            TarFile.ExtractToDirectory(gz, dest, overwriteFiles: true);
        }
        foreach (string p in Directory.EnumerateFileSystemEntries(dest, "*", SearchOption.AllDirectories))
        {
            if (!Path.GetFullPath(p).StartsWith(fullDest, StringComparison.Ordinal))
            {
                throw new IOException("解压出界，已中止");
            }
        }
    }

    /// <summary>在解压结果里找「含 bin/&lt;exe&gt;」的那一层（包通常带一个顶层目录）。</summary>
    private static string? FindHome(string dir, string exe)
    {
        string direct = Path.Combine(dir, "bin", exe);
        if (File.Exists(direct))
        {
            return dir;
        }
        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            if (File.Exists(Path.Combine(sub, "bin", exe)))
            {
                return sub;
            }
        }
        return null;
    }

    /// <summary>解压出来的 bin/ 下脚本补上可执行位（zip 不保留权限；tar 一般保留，重复设置无害）。</summary>
    private static void MakeBinExecutable(string home)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        string bin = Path.Combine(home, "bin");
        if (!Directory.Exists(bin))
        {
            return;
        }
        foreach (string file in Directory.GetFiles(bin))
        {
            try
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch (Exception) { }
        }
    }

    private static void ReplaceDir(string from, string to)
    {
        if (Directory.Exists(to))
        {
            Directory.Delete(to, true);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception) { }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception) { }
    }
}

/// <summary>默认执行器：一条命令、无 shell、工作目录必须在工坊里、输出截断、超时杀进程树。</summary>
public sealed class WorkshopProcessRunner : IWorkshopRunner
{
    /// <summary>带回给模型 / 界面的输出上限（保留末尾，构建报错总在末尾）。</summary>
    public const int OutputLimit = 512 * 1024;

    public async Task<WorkshopRunResult> RunAsync(WorkshopToolchain tc, string workDir, IReadOnlyList<string> args,
        TimeSpan timeout, Action<string> log, CancellationToken ct)
    {
        string root = Path.GetFullPath(WorkshopPaths.Root);
        string cwd = Path.GetFullPath(workDir);
        if (!cwd.StartsWith(root, StringComparison.Ordinal) || cwd == root)
        {
            throw new InvalidOperationException("构建目录不在工坊里，拒绝执行");
        }
        string exe = Path.GetFullPath(tc.GradleExe);
        if (!exe.StartsWith(Path.GetFullPath(tc.Home), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("构建程序不在工具链目录里，拒绝执行");
        }
        if (!File.Exists(exe))
        {
            throw new FileNotFoundException("工具链里找不到 gradle，先让工具链装好");
        }

        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        foreach ((string key, string value) in tc.BuildEnv())
        {
            psi.Environment[key] = value;
        }

        using var proc = new Process { StartInfo = psi };
        var tail = new StringBuilder();
        var gate = new object();
        void Collect(string? line)
        {
            if (line == null)
            {
                return;
            }
            lock (gate)
            {
                tail.Append(line).Append('\n');
                if (tail.Length > OutputLimit)
                {
                    tail.Remove(0, tail.Length - OutputLimit);
                }
            }
            log(line);
        }

        proc.OutputDataReceived += (_, e) => Collect(e.Data);
        proc.ErrorDataReceived += (_, e) => Collect(e.Data);
        var started = Stopwatch.StartNew();
        proc.EnableRaisingEvents = true;
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        proc.Exited += (_, _) => exited.TrySetResult(true);
        if (!proc.Start())
        {
            throw new IOException("构建进程起不来");
        }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        bool timedOut = false;
        bool cancelled = false;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(timeout);
            Task timer = Task.Delay(Timeout.Infinite, cts.Token);
            Task first = await Task.WhenAny(exited.Task, timer).ConfigureAwait(false);
            if (first != exited.Task)
            {
                timedOut = !ct.IsCancellationRequested;
                cancelled = ct.IsCancellationRequested;
                KillTree(proc);
                // 给被杀的进程一点时间真的退出；退不出也不陪着等（下面的输出管道同样不能无限等）。
                await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
                if (timedOut)
                {
                    Collect("构建超过 " + (int)timeout.TotalMinutes + " 分钟，已中止");
                }
            }
            else
            {
                cts.Cancel();   // 关掉计时器
            }
        }

        // Gradle 会 fork 一个单次 daemon；孙子进程可能继承了 stdout/stderr 的管道，
        // 于是「进程已退出」时管道仍然没有 EOF。以前用 WaitForExitAsync 会在这里挂到超时（实测：
        // 6 秒就失败的重载也要陪等 20 分钟）。所以退出后主动断开读取，只把已收到的尾巴带走。
        await Task.Delay(150).ConfigureAwait(false);
        try
        {
            proc.CancelOutputRead();
        }
        catch (Exception) { }
        try
        {
            proc.CancelErrorRead();
        }
        catch (Exception) { }

        started.Stop();
        string output;
        lock (gate)
        {
            output = tail.ToString();
        }
        int code = proc.HasExited ? proc.ExitCode : -1;
        return new WorkshopRunResult(code, output, timedOut, cancelled);
    }

    private static void KillTree(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
        catch (Exception) { }
    }

    private static string Snapshot(StringBuilder tail, object gate)
    {
        lock (gate)
        {
            return tail.ToString();
        }
    }
}
