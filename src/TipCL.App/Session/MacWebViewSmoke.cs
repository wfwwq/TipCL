// macOS 内嵌网页的运行时自检:--webview-mac-smoke <url>
//
// 为什么单独一条通道:--smoke / --visual-tour 走 Avalonia 无头后端(Headless + Skia),
// 无头后端没有原生控件宿主,NativeControlHost 不会真的建 NSView,所以 WKWebView 那层
// 只有在「真的开一个窗口」时才验证得到。这条通道开一个真窗口、把 MacWebKitEmbed 挂上去、
// 等一次导航完成/失败,然后打印结论并按结论退出。
//
// 它不截图(CI 上 screencapture 需要屏幕录制权限),靠 didFinishNavigation 回调自证:
// 网页真的被 WebKit 加载完成,而不是"窗口开出来了"。
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using TipCL.App.WebView;

namespace TipCL.App.Session;

internal static class MacWebViewSmoke
{
    public const string Flag = "--webview-mac-smoke";

    public static bool IsActive(string[] args) => Array.IndexOf(args, Flag) >= 0;

    public static int Run(string url, int timeoutSeconds = 40)
    {
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("WEBVIEW SKIP: 只有 macOS 有 WKWebView 承载");
            return 2;
        }
        int code = 1;
        bool finished = false;
        var lifetime = new ClassicDesktopStyleApplicationLifetime
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
        };
        try
        {
            AppBuilder.Configure<Application>()
                .UsePlatformDetect()
                .LogToTrace()
                .SetupWithLifetime(lifetime);

            var window = new Window
            {
                Title = "TipCL WKWebView smoke",
                Width = 720,
                Height = 480,
            };
            var embed = new MacWebKitEmbed(url);
            embed.LoadFinished += () =>
            {
                if (finished)
                {
                    return;
                }
                finished = true;
                Console.WriteLine("WEBVIEW OK " + embed.CurrentUrl);
                code = 0;
                Dispatcher.UIThread.Post(() => lifetime.Shutdown());
            };
            embed.LoadFailed += message =>
            {
                if (finished)
                {
                    return;
                }
                finished = true;
                Console.Error.WriteLine("WEBVIEW FAIL " + message);
                code = 1;
                Dispatcher.UIThread.Post(() => lifetime.Shutdown());
            };
            embed.Fatal += message =>
            {
                if (finished)
                {
                    return;
                }
                finished = true;
                Console.Error.WriteLine("WEBVIEW FATAL " + message);
                code = 1;
                Dispatcher.UIThread.Post(() => lifetime.Shutdown());
            };
            window.Content = embed;
            lifetime.MainWindow = window;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(timeoutSeconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (!finished)
                {
                    finished = true;
                    Console.Error.WriteLine("WEBVIEW TIMEOUT " + timeoutSeconds + "s（没有收到 didFinishNavigation）");
                    code = 1;
                    lifetime.Shutdown();
                }
            };
            timer.Start();
            window.Show();
            lifetime.Start(Array.Empty<string>());
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("WEBVIEW ERROR " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        if (!finished)
        {
            Console.Error.WriteLine("WEBVIEW ERROR 窗口循环提前结束，没有拿到导航结果");
            return 1;
        }
        return code;
    }
}
