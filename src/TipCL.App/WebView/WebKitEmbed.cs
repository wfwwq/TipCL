// i18n:ignore-file —— 本文件的中文只出现在异常消息与 AppLog 里(排障用),
// 用户可见的文案由 WebKitPage / WebViewPolicy 走词表。
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.Core.Launcher;

namespace TipCL.App.WebView;

/// <summary>
/// 把辅助进程(WebKitGTK/GTK3)的顶层窗口塞进 Avalonia 原生控件宿主。
///
/// 为什么不是 WebView NuGet:Linux 上官方 Avalonia WebView 只支持独立对话框,
/// 而且要商业许可;这里只用系统运行时的 WebKitGTK + python3-gi,构建侧零新依赖。
///
/// 生命周期:
///   Avalonia 挂到可视树 → CreateNativeControlCore(parent=holder XID)
///   → 释放内嵌脚本到 Utils.ROOT/cache/webview → spawn python3 → 读第一行 XID
///   → XReparentWindow 到 parent → XMoveResizeWindow/XMapWindow/XSetInputFocus/XFlush
///   → 返回 XID 句柄(交给 Avalonia 的 X11 NativeControlHost 继续摆位)
///   → 离开可视树 → 发 quit、杀进程树、关 Display。
///
/// 尺寸:Avalonia 自带的 X11 宿主会 XMoveResizeWindow 子窗口;这里在 Arrange 时
/// 再把像素尺寸作为 resize 指令发给 GTK 主循环,保证 WebView 自己的分配也跟上
/// (无窗口管理器时 GTK 不会主动跟随外部 ConfigureNotify 到内容尺寸)。
/// </summary>
internal sealed class WebKitEmbed : NativeControlHost, IWebViewEmbed
{
    private const string ResourceName = "TipCL.App.WebView.webkit_host.py";
    private const int RevertToParent = 1;

    private string _url;
    private Process? _process;
    private IntPtr _display;
    private IntPtr _xid;
    private IntPtr _fallbackXid;
    private bool _realWindow;
    private volatile bool _disposed;
    private int _lastPixelWidth = -1;
    private int _lastPixelHeight = -1;
    private string _lastError = "";

    public WebKitEmbed(string url)
    {
        _url = url ?? "";
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>辅助进程成功把窗口交给 X11 之后触发(UI 线程)。</summary>
    public event Action? Ready;

    /// <summary>页面加载完成(UI 线程)。</summary>
    public event Action? LoadFinished;

    /// <summary>页面加载失败,参数是 WebKit 的错误说明(UI 线程)。</summary>
    public event Action<string>? LoadFailed;

    /// <summary>辅助进程起不来 / 启动后崩溃 / X11 reparent 失败(UI 线程)。</summary>
    public event Action<string>? Fatal;

    /// <summary>页面 console 文本(UI 线程)。</summary>
    public event Action<string>? ConsoleMessage;

    public string CurrentUrl => _url;

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        _disposed = false;
        _lastError = "";
        _display = IntPtr.Zero;
        _xid = IntPtr.Zero;
        _fallbackXid = IntPtr.Zero;
        _realWindow = false;
        _lastPixelWidth = -1;
        _lastPixelHeight = -1;

        try
        {
            string script = EnsureHelperScript();
            Process process = StartHelper(script);
            _process = process;
            IntPtr xid = ReadWindowId(process);
            IntPtr display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero)
                throw new InvalidOperationException("XOpenDisplay 失败(没有可用的 X11 显示)");

            _display = display;
            _xid = xid;
            _realWindow = true;
            ApplySizeToX11(Bounds.Size, force: true);

            XReparentWindow(display, xid, parent.Handle, 0, 0);
            XMapWindow(display, xid);
            XRaiseWindow(display, xid);
            XSetInputFocus(display, xid, RevertToParent, IntPtr.Zero);
            XFlush(display);

            StartPumps(process);
            process.Exited += (_, _) =>
            {
                if (!ReferenceEquals(process, _process) || _disposed)
                    return;
                string why = string.IsNullOrEmpty(_lastError)
                    ? "WebKitGTK 辅助进程已退出(退出码 " + SafeExitCode(process) + ")"
                    : _lastError;
                Dispatcher.UIThread.Post(() => Fatal?.Invoke(why));
            };

            AppLog.Info("内嵌网页:辅助窗口 " + xid + " 已 reparent 到 " + parent.Handle);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                    Ready?.Invoke();
            });
            return new XidPlatformHandle(xid);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            AppLog.Warn("内嵌网页启动失败,将走外置浏览器: " + ex.Message);
            try
            {
                if (_process != null)
                {
                    try { _process.Kill(entireProcessTree: true); } catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
            _process = null;

            // CreateNativeControlCore 不能返回 null;给一个 1x1 占位窗口,
            // 页面会同时显示错误条并 xdg-open,用户不会看到一块假网页。
            try
            {
                if (_display == IntPtr.Zero)
                    _display = XOpenDisplay(IntPtr.Zero);
                if (_display != IntPtr.Zero)
                {
                    _fallbackXid = XCreateSimpleWindow(_display, parent.Handle, 0, 0, 1, 1, 0, IntPtr.Zero, IntPtr.Zero);
                    XMapWindow(_display, _fallbackXid);
                    XFlush(_display);
                }
            }
            catch (Exception)
            {
            }

            string why = ex.Message;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_disposed)
                    Fatal?.Invoke(why);
            });
            return new XidPlatformHandle(_fallbackXid);
        }
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _disposed = true;
        Process? process = _process;
        _process = null;
        if (process != null)
        {
            try
            {
                process.StandardInput.WriteLine("quit");
                process.StandardInput.Flush();
            }
            catch (Exception)
            {
            }
            try
            {
                if (!process.WaitForExit(600))
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
            }
            try { process.Dispose(); } catch (Exception) { }
        }

        if (_display != IntPtr.Zero)
        {
            try
            {
                if (_fallbackXid != IntPtr.Zero)
                    XDestroyWindow(_display, _fallbackXid);
            }
            catch (Exception)
            {
            }
            try { XCloseDisplay(_display); } catch (Exception) { }
        }
        _display = IntPtr.Zero;
        _xid = IntPtr.Zero;
        _fallbackXid = IntPtr.Zero;
        _realWindow = false;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Size size = base.ArrangeOverride(finalSize);
        ApplySizeToX11(finalSize, force: false);
        return size;
    }

    /// <summary>导航到新地址(交给辅助进程执行,失败时进程/页面自己会报错)。</summary>
    public void Navigate(string url)
    {
        _url = (url ?? "").Replace("\r", "").Replace("\n", "");
        WriteCommand("load " + _url);
    }

    /// <summary>重新加载当前地址。</summary>
    public void Reload() => WriteCommand("reload");

    /// <summary>把键盘焦点交给网页窗口(点击标题栏后再点网页时的兜底)。</summary>
    public void FocusWebView()
    {
        if (_realWindow && _display != IntPtr.Zero && _xid != IntPtr.Zero)
        {
            try
            {
                XSetInputFocus(_display, _xid, RevertToParent, IntPtr.Zero);
                XFlush(_display);
            }
            catch (Exception)
            {
            }
        }
        WriteCommand("focus");
    }

    private void WriteCommand(string line)
    {
        try
        {
            Process? p = _process;
            if (p == null)
                return;
            p.StandardInput.WriteLine(line);
            p.StandardInput.Flush();
        }
        catch (Exception ex)
        {
            AppLog.Warn("内嵌网页指令发送失败: " + ex.Message);
        }
    }

    private void ApplySizeToX11(Size size, bool force)
    {
        if (!_realWindow || _display == IntPtr.Zero || _xid == IntPtr.Zero)
            return;
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        int w = Math.Max(1, (int)Math.Round(size.Width * scale));
        int h = Math.Max(1, (int)Math.Round(size.Height * scale));
        if (!force && w == _lastPixelWidth && h == _lastPixelHeight)
            return;
        _lastPixelWidth = w;
        _lastPixelHeight = h;
        try
        {
            // 无窗口管理器时也显式摆一次:网页必须和 Avalonia 给的原生子窗口重合,
            // 不能只依赖 GTK 自己响应 ConfigureNotify。
            XMoveResizeWindow(_display, _xid, 0, 0, (uint)w, (uint)h);
            XFlush(_display);
        }
        catch (Exception ex)
        {
            AppLog.Warn("内嵌网页 X11 resize 失败: " + ex.Message);
        }
        WriteCommand("resize " + w + " " + h);
    }

    // ───────── 辅助进程 ─────────

    private static string EnsureHelperScript()
    {
        using Stream stream = typeof(WebKitEmbed).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("内嵌资源里找不到 " + ResourceName);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        byte[] bytes = buffer.ToArray();

        string dir = Path.Combine(Utils.ROOT, "cache", "webview");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "webkit_host.py");
        if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(bytes))
        {
            string tmp = path + ".tmp-" + Environment.ProcessId;
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, path, overwrite: true);
        }
        return path;
    }

    private Process StartHelper(string script)
    {
        double scale = 1.0;
        int width = 900;
        int height = 600;

        var psi = new ProcessStartInfo
        {
            FileName = "python3",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(script);
        psi.ArgumentList.Add(_url);
        psi.ArgumentList.Add(((int)Math.Round(width * scale)).ToString());
        psi.ArgumentList.Add(((int)Math.Round(height * scale)).ToString());
        psi.Environment["PYTHONUNBUFFERED"] = "1";

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.Start();
        return process;
    }

    private static IntPtr ReadWindowId(Process process)
    {
        Task<string?> read = Task.Run(() => process.StandardOutput.ReadLine());
        if (!read.Wait(10000))
            throw new TimeoutException("WebKitGTK 辅助进程 10 秒内没有给出窗口 id");
        string? line = read.Result;
        if (string.IsNullOrWhiteSpace(line))
            throw new IOException("WebKitGTK 辅助进程没有输出窗口 id(退出码 " + SafeExitCode(process) + ")");
        if (!long.TryParse(line.Trim(), out long raw) || raw <= 0)
            throw new IOException("WebKitGTK 辅助进程输出了非法窗口 id: " + line);
        return new IntPtr(raw);
    }

    private void StartPumps(Process process)
    {
        _ = Task.Run(() => PumpStdout(process));
        _ = Task.Run(() => PumpStderr(process));
    }

    private void PumpStdout(Process process)
    {
        try
        {
            string? line;
            while ((line = process.StandardOutput.ReadLine()) != null)
            {
                if (ReferenceEquals(process, _process) && !_disposed)
                    AppLog.Info("[webview] " + line);
            }
        }
        catch (Exception)
        {
        }
    }

    private void PumpStderr(Process process)
    {
        try
        {
            string? line;
            while ((line = process.StandardError.ReadLine()) != null)
            {
                if (!ReferenceEquals(process, _process) || _disposed)
                    continue;
                OnHelperLine(line);
            }
        }
        catch (Exception)
        {
        }
    }

    private void OnHelperLine(string line)
    {
        if (line.StartsWith("WEBKIT-CONSOLE ", StringComparison.Ordinal))
        {
            string text = line.Substring("WEBKIT-CONSOLE ".Length);
            AppLog.Info("[webview console] " + text);
            Post(() => ConsoleMessage?.Invoke(text));
            return;
        }
        if (line.StartsWith("WEBKIT-DONE", StringComparison.Ordinal))
        {
            // WebKitGTK emits FINISHED after load-failed as well as after success.
            if (_lastError.Length != 0)
                return;
            AppLog.Info("内嵌网页加载完成: " + line);
            Post(() => LoadFinished?.Invoke());
            return;
        }
        if (line.StartsWith("WEBKIT-FAIL ", StringComparison.Ordinal))
        {
            string error = line.Substring("WEBKIT-FAIL ".Length);
            _lastError = error;
            AppLog.Warn("内嵌网页加载失败: " + error);
            Post(() => LoadFailed?.Invoke(error));
            return;
        }
        if (line.StartsWith("WEBKIT-START", StringComparison.Ordinal))
        {
            _lastError = "";
            AppLog.Info("内嵌网页开始加载: " + line);
            return;
        }
        // 常见噪音(dbus/EGL 探测)不刷屏,其余转日志
        if (line.Contains("dbind-WARNING", StringComparison.Ordinal)
            || line.Contains("libEGL warning", StringComparison.Ordinal)
            || line.Contains("Failed to connect to session bus", StringComparison.Ordinal))
            return;
        if (line.Length > 0)
            AppLog.Info("[webview stderr] " + line);
    }

    private void Post(Action action)
    {
        Dispatcher.UIThread.Post(() =>
        {
            Process? process = _process;
            if (_disposed || process == null)
                return;
            action();
        });
    }

    private static int SafeExitCode(Process process)
    {
        try { return process.HasExited ? process.ExitCode : -1; } catch (Exception) { return -1; }
    }

    // ───────── X11 P/Invoke ─────────

    private const string X11 = "libX11.so.6";

    [DllImport(X11)]
    private static extern IntPtr XOpenDisplay(IntPtr name);

    [DllImport(X11)]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport(X11)]
    private static extern int XReparentWindow(IntPtr display, IntPtr window, IntPtr parent, int x, int y);

    [DllImport(X11)]
    private static extern int XMoveResizeWindow(IntPtr display, IntPtr window, int x, int y, uint width, uint height);

    [DllImport(X11)]
    private static extern int XMapWindow(IntPtr display, IntPtr window);

    [DllImport(X11)]
    private static extern int XRaiseWindow(IntPtr display, IntPtr window);

    [DllImport(X11)]
    private static extern int XSetInputFocus(IntPtr display, IntPtr focus, int revertTo, IntPtr time);

    [DllImport(X11)]
    private static extern int XFlush(IntPtr display);

    [DllImport(X11)]
    private static extern IntPtr XCreateSimpleWindow(IntPtr display, IntPtr parent, int x, int y,
        uint width, uint height, uint borderWidth, IntPtr border, IntPtr background);

    [DllImport(X11)]
    private static extern int XDestroyWindow(IntPtr display, IntPtr window);
}

/// <summary>Avalonia 认的 X11 原生句柄(XID)。</summary>
internal sealed class XidPlatformHandle : IPlatformHandle
{
    public XidPlatformHandle(IntPtr handle)
    {
        Handle = handle;
    }

    public IntPtr Handle { get; }

    public string HandleDescriptor => "XID";
}
