// i18n:ignore-file —— --webview-smoke 是命令行截图入口,输出是给开发者看的诊断行。
using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using TipCL.App.Shell;

namespace TipCL.App.Session;

/// <summary>
/// --webview-smoke &lt;url&gt; &lt;out.png&gt; [--size 1200x760] [--settle-ms 2500]
///
/// 在真 X11(Xvfb 也算)里启动主窗口 → 页面区导航到 URL → 等加载 + settle →
/// 截图 → 退出。用来给「网页真的嵌在启动器主窗口里」留可复现证据。
///
/// 截图为什么优先走 X11 XGetImage 而不是只 RenderTargetBitmap:
/// WebKitGTK 是**另一个进程的原生 X11 子窗口**,不参与 Avalonia 的合成树,
/// RenderTargetBitmap.Render(window) 只会画出 Avalonia 自己的内容,网页区域是空白。
/// 所以这里抓窗口在 X server 上的实际像素(含 46px 自定义标题栏);非 X11 平台
/// 才退回 RenderTargetBitmap(那种情况下本来也无法内嵌)。
/// </summary>
internal static class WebViewSmoke
{
    /// <summary>App.OnFrameworkInitializationCompleted 据此跳过默认窗口/启动提示。</summary>
    public static bool IsActive { get; private set; }

    private static int _exitCode = 1;

    public static int Run(AppBuilder builder, string[] args)
    {
        if (!TryParse(args, out Options? options, out string error))
        {
            Console.Error.WriteLine("--webview-smoke: " + error);
            return 2;
        }

        IsActive = true;
        var lifetime = new ClassicDesktopStyleApplicationLifetime
        {
            Args = args,
            ShutdownMode = ShutdownMode.OnMainWindowClose,
        };
        builder.SetupWithLifetime(lifetime);

        var win = new MainWindow
        {
            Width = options!.Width,
            Height = options.Height,
        };
        lifetime.MainWindow = win;
        win.Opened += (_, _) => _ = DriveAsync(win, options);
        int started = lifetime.Start(args);
        return _exitCode != 0 ? _exitCode : started;
    }

    private static async Task DriveAsync(MainWindow win, Options options)
    {
        try
        {
            Console.WriteLine($"--webview-smoke: 打开 {options.Url}（{options.Width}x{options.Height}）");
            WebView.WebKitPage page = win.ShowEmbeddedWebView("插件网页（WebView smoke）", options.Url);

            // 等 WebKit 的 WEBKIT-DONE;超时上限 = settle + 10s,避免数据 URL 还没提交就截图
            int loadTimeout = Math.Max(1000, options.SettleMs) + 10000;
            bool loaded = await page.WaitForLoadAsync(TimeSpan.FromMilliseconds(loadTimeout));
            if (!page.Embedded)
                Console.Error.WriteLine("--webview-smoke: 网页没有内嵌成功(走了外置浏览器降级)" + (page.ErrorText is { } t ? ": " + t : ""));
            else if (!loaded)
                Console.Error.WriteLine("--webview-smoke: 网页加载在 " + loadTimeout + "ms 内没有完成");

            // 加载完成后再给 WebKit 一点绘制/合成时间,否则截到的是白底(还没出首帧)
            await Task.Delay(options.SettleMs);

            bool captured = await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    return Capture(win, options.OutPath, out string captureError);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("--webview-smoke: 截图异常: " + ex);
                    return false;
                }
            });

            if (captured && page.Embedded && loaded)
            {
                _exitCode = 0;
                Console.WriteLine("--webview-smoke: 已输出 " + options.OutPath);
            }
            else
            {
                _exitCode = 1;
                Console.Error.WriteLine("--webview-smoke: 未达到 内嵌+加载+截图 的成功条件");
            }
        }
        catch (Exception ex)
        {
            _exitCode = 1;
            Console.Error.WriteLine("--webview-smoke: " + ex);
        }
        finally
        {
            win.Close();
        }
    }

    private static bool Capture(Window window, string outPath, out string error)
    {
        error = "";
        string? full = Path.GetFullPath(outPath);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        IPlatformHandle? handle = null;
        try { handle = window.TryGetPlatformHandle(); } catch (Exception) { }
        if (handle != null && string.Equals(handle.HandleDescriptor, "XID", StringComparison.Ordinal)
            && TryCaptureX11(handle.Handle, full, out error))
            return true;

        // 非 X11 / XGetImage 失败:退回 Avalonia 自己渲染(网页区域会是空白,但至少留下 chrome)
        try
        {
            double scaling = window.RenderScaling;
            var size = new PixelSize(
                Math.Max(1, (int)Math.Round(window.Bounds.Width * scaling)),
                Math.Max(1, (int)Math.Round(window.Bounds.Height * scaling)));
            using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scaling, 96 * scaling));
            bitmap.Render(window);
            using FileStream stream = File.Create(full);
            bitmap.Save(stream);
            if (error.Length == 0)
                error = "X11 截图不可用,已退回 RenderTargetBitmap(网页区域不会包含在内)";
            return true;
        }
        catch (Exception ex)
        {
            error = "截图失败: " + ex.Message;
            return false;
        }
    }

    // ───────── X11 抓屏 ─────────

    private const string X11 = "libX11.so.6";
    private const int ZPixmap = 2;

    private static bool TryCaptureX11(IntPtr window, string outPath, out string error)
    {
        error = "";
        IntPtr display = IntPtr.Zero;
        IntPtr image = IntPtr.Zero;
        try
        {
            display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero)
            {
                error = "XOpenDisplay 失败";
                return false;
            }
            IntPtr root = XDefaultRootWindow(display);
            if (XGetGeometry(display, window, out _, out _, out _, out uint width, out uint height,
                    out _, out _) == 0 || width == 0 || height == 0)
            {
                error = "XGetGeometry 失败";
                return false;
            }
            if (XTranslateCoordinates(display, window, root, 0, 0, out int absX, out int absY, out _) == 0)
            {
                error = "XTranslateCoordinates 失败";
                return false;
            }

            image = XGetImage(display, root, absX, absY, width, height, ulong.MaxValue, ZPixmap);
            if (image == IntPtr.Zero)
            {
                error = "XGetImage 失败(窗口可能不在屏幕内)";
                return false;
            }
            if (!WritePng(image, (int)width, (int)height, outPath, out error))
                return false;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (image != IntPtr.Zero)
            {
                try { XFree(image); } catch (Exception) { }
            }
            if (display != IntPtr.Zero)
            {
                try { XCloseDisplay(display); } catch (Exception) { }
            }
        }
    }

    private static bool WritePng(IntPtr image, int width, int height, string outPath, out string error)
    {
        error = "";
        // XImage 头布局(64 位):width,height,xoffset,format,data*,...
        // bytes_per_line 在 44,bits_per_pixel 在 48。
        int imageWidth = Marshal.ReadInt32(image, 0);
        int imageHeight = Marshal.ReadInt32(image, 4);
        IntPtr data = Marshal.ReadIntPtr(image, 16);
        int bytesPerLine = Marshal.ReadInt32(image, 44);
        int bitsPerPixel = Marshal.ReadInt32(image, 48);
        if (imageWidth <= 0 || imageHeight <= 0 || data == IntPtr.Zero || bytesPerLine <= 0)
        {
            error = "XImage 头无效";
            return false;
        }
        if (bitsPerPixel != 32 && bitsPerPixel != 24)
        {
            error = "暂不支持 " + bitsPerPixel + "bpp 的 X 截图";
            return false;
        }

        using var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (ILockedFramebuffer frame = bitmap.Lock())
        {
            int dstStride = frame.RowBytes;
            int copyWidth = Math.Min(width, imageWidth);
            int copyHeight = Math.Min(height, imageHeight);
            var row = new byte[copyWidth * 4];
            var sourceRow = new byte[copyWidth * (bitsPerPixel / 8)];
            for (int y = 0; y < copyHeight; y++)
            {
                Marshal.Copy(IntPtr.Add(data, y * bytesPerLine), sourceRow, 0, sourceRow.Length);
                if (bitsPerPixel == 32)
                {
                    // Xvfb/常见 X server 是 LSBFirst 的 BGRX,和 Bgra8888 对齐
                    Array.Copy(sourceRow, row, row.Length);
                }
                else
                {
                    for (int x = 0; x < copyWidth; x++)
                    {
                        row[x * 4 + 0] = sourceRow[x * 3 + 0];
                        row[x * 4 + 1] = sourceRow[x * 3 + 1];
                        row[x * 4 + 2] = sourceRow[x * 3 + 2];
                        row[x * 4 + 3] = 255;
                    }
                }
                Marshal.Copy(row, 0, IntPtr.Add(frame.Address, y * dstStride), row.Length);
            }
        }

        using FileStream stream = File.Create(outPath);
        bitmap.Save(stream);
        return true;
    }

    [DllImport(X11)]
    private static extern IntPtr XOpenDisplay(IntPtr name);

    [DllImport(X11)]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport(X11)]
    private static extern IntPtr XDefaultRootWindow(IntPtr display);

    [DllImport(X11)]
    private static extern int XGetGeometry(IntPtr display, IntPtr drawable, out IntPtr root,
        out int x, out int y, out uint width, out uint height, out uint borderWidth, out uint depth);

    [DllImport(X11)]
    private static extern int XTranslateCoordinates(IntPtr display, IntPtr src, IntPtr dest,
        int srcX, int srcY, out int destX, out int destY, out IntPtr child);

    [DllImport(X11)]
    private static extern IntPtr XGetImage(IntPtr display, IntPtr drawable, int x, int y,
        uint width, uint height, ulong planeMask, int format);

    [DllImport(X11)]
    private static extern int XFree(IntPtr data);

    // ───────── 参数 ─────────

    private sealed class Options
    {
        public string Url = "";
        public string OutPath = "";
        public double Width = 1200;
        public double Height = 760;
        public int SettleMs = 2500;
    }

    private static bool TryParse(string[] args, out Options? options, out string error)
    {
        options = null;
        error = "";
        int i = Array.IndexOf(args, "--webview-smoke");
        if (i < 0)
        {
            error = "缺少 --webview-smoke";
            return false;
        }
        var rest = new System.Collections.Generic.List<string>();
        for (int j = i + 1; j < args.Length; j++)
            rest.Add(args[j]);
        if (rest.Count < 2)
        {
            error = "用法: --webview-smoke <url> <out.png> [--size 1200x760] [--settle-ms 2500]";
            return false;
        }

        var opt = new Options { Url = rest[0], OutPath = rest[1] };
        for (int j = 2; j < rest.Count; j++)
        {
            switch (rest[j])
            {
                case "--size":
                    if (j + 1 >= rest.Count)
                    {
                        error = "--size 缺少参数";
                        return false;
                    }
                    string[]? parts = rest[++j].Split('x', 'X');
                    if (parts.Length != 2
                        || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)
                        || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double h)
                        || w < 320 || h < 240)
                    {
                        error = "--size 需要 WxH(至少 320x240)";
                        return false;
                    }
                    opt.Width = w;
                    opt.Height = h;
                    break;
                case "--settle-ms":
                    if (j + 1 >= rest.Count || !int.TryParse(rest[++j], out int ms) || ms < 0)
                    {
                        error = "--settle-ms 需要非负整数";
                        return false;
                    }
                    opt.SettleMs = ms;
                    break;
                default:
                    error = "未知参数: " + rest[j];
                    return false;
            }
        }
        options = opt;
        return true;
    }
}
