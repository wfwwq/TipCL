// i18n:ignore-file —— 探测结果(缺哪个库/为什么不可用)是给日志与降级判定用的诊断文本,
// 面向用户的说明由 WebViewPolicy 统一产出(那里走词表)。
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TipCL.App.WebView;

/// <summary>WebKitGTK 内嵌能力的探测结果。</summary>
internal sealed record WebKitCheck(bool Available, string Why);

/// <summary>
/// 可注入的探测面:单测用假探测器覆盖「有/无 lib + 有/无 python gi」的组合,
/// 生产实现 <see cref="SystemWebKitProbe"/> 只做真正的最小检查。
/// </summary>
internal interface IWebKitProbe
{
    bool HasLibWebKit { get; }

    bool HasPython { get; }

    bool HasPythonGi { get; }
}

/// <summary>
/// 运行时探测 Linux 版能不能内嵌网页(不引入任何 NuGet/构建依赖):
///   1. libwebkit2gtk-4.1.so.0 能不能 dlopen;
///   2. python3 在不在 PATH;
///   3. python3 能不能 import gi 并取到 WebKit2 4.1 的 GIR 绑定。
/// 结果缓存在进程内 —— 每次导航插件页都去 spawn 一次 python 太贵。
/// 探测失败只影响内嵌,页面会降级到系统浏览器,不影响启动器本体。
/// </summary>
internal static class WebKitAvailable
{
    private static readonly object Gate = new();
    private static IWebKitProbe _probe = new SystemWebKitProbe();
    private static WebKitCheck? _cached;

    public static bool Available => Check().Available;

    public static string Why => Check().Why;

    public static WebKitCheck Check()
    {
        lock (Gate)
            return _cached ??= Detect(_probe);
    }

    internal static WebKitCheck Detect(IWebKitProbe probe)
    {
        try
        {
            if (!probe.HasLibWebKit)
                return new WebKitCheck(false, "缺 libwebkit2gtk-4.1.so.0");
            if (!probe.HasPython)
                return new WebKitCheck(false, "缺 python3");
            if (!probe.HasPythonGi)
                return new WebKitCheck(false, "python3 缺 gi 或 WebKit2 4.1 绑定");
            return new WebKitCheck(true, "");
        }
        catch (Exception ex)
        {
            return new WebKitCheck(false, "探测失败: " + ex.Message);
        }
    }

    /// <summary>测试用:替换探测器并清缓存;传 null 恢复真实探测。</summary>
    internal static void UseProbeForTests(IWebKitProbe? probe)
    {
        lock (Gate)
        {
            _probe = probe ?? new SystemWebKitProbe();
            _cached = null;
        }
    }
}

internal sealed class SystemWebKitProbe : IWebKitProbe
{
    private const string GiCheck =
        "import gi; gi.require_version('WebKit2','4.1'); from gi.repository import WebKit2";

    public bool HasLibWebKit
    {
        get
        {
            foreach (string name in new[] { "libwebkit2gtk-4.1.so.0", "libwebkit2gtk-4.1.so" })
            {
                try
                {
                    if (!NativeLibrary.TryLoad(name, out IntPtr handle))
                        continue;
                    NativeLibrary.Free(handle);
                    return true;
                }
                catch (Exception)
                {
                    // 名字在、架构不对等:继续试下一个名字
                }
            }
            return false;
        }
    }

    public bool HasPython => Run("python3", new[] { "--version" }, 4000) == 0;

    public bool HasPythonGi => Run("python3", new[] { "-c", GiCheck }, 8000) == 0;

    private static int Run(string file, string[] args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);
            using var p = Process.Start(psi);
            if (p == null)
                return -1;
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception) { }
                return -1;
            }
            // 输出很小(--version / 一条 import 警告),退出后再读不会撑满管道
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            return p.ExitCode;
        }
        catch (Exception)
        {
            return -1;
        }
    }
}
