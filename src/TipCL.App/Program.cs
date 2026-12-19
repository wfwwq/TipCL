using System;
using Avalonia;

namespace TipCL.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == TipCL.ExtensionUi.BundleCommand.Flag)
            return TipCL.ExtensionUi.BundleCommand.Run(args, Console.Out, Console.Error);
        if (args.Length > 0 && args[0] == TipCL.Core.Plugins.ExtensionCommand.Flag)
            return TipCL.Core.Plugins.ExtensionCommand.Run(args, Console.Out, Console.Error);

        // 文件日志必须先于任何界面代码:TIPCL_HOME/logs/tipcl-*.log(nohup 下 stdout 常为空)
        Common.AppLog.Init();

        try
        {
            // 命令行参数解析骨架(M1-A1)。--smoke:离屏渲染主窗口截图到 smoke.png 后退出。
            if (Array.IndexOf(args, "--smoke") >= 0)
                return Session.SmokeRunner.Run(BuildAvaloniaApp());

            // AI3-visual:可点击的无窗口视觉巡检(--visual-tour <剧本.json> <输出目录>,见 Session/VisualTour.cs)
            if (Array.IndexOf(args, "--visual-tour") >= 0)
                return Session.VisualTour.Run(BuildAvaloniaApp(), args);

            // macOS 内嵌网页自检(--webview-mac-smoke <url>):真开窗口,等 WKWebView 的 didFinishNavigation。
            if (Session.MacWebViewSmoke.IsActive(args))
                return Session.MacWebViewSmoke.Run(args[Array.IndexOf(args, Session.MacWebViewSmoke.Flag) + 1]);

            // M4-H P6:内嵌网页冒烟(--webview-smoke <url> <out.png> [--size WxH] [--settle-ms N])。
            // 必须走真 X11(Xvfb 也算),否则 NativeControlHost 拿不到 XID。
            if (Array.IndexOf(args, "--webview-smoke") >= 0)
                return Session.WebViewSmoke.Run(BuildAvaloniaApp(), args);

            // AI 功能自检(M4-H P5 尾巴):不起 GUI、不联网,结果打到 stdout 并落日志。
            if (Array.IndexOf(args, "--ai-selftest") >= 0)
                return Session.AiSelfTestCli.Run(sendOne: Array.IndexOf(args, "--ai-selftest-send") >= 0);

            // AI3-stability:SRV 解析的真网络手动核验(不起 GUI;只发 DNS 查询,不连游戏服务器)
            if (Array.IndexOf(args, Session.SrvCheckCli.Flag) >= 0)
                return Session.SrvCheckCli.Run(args);

            // 桌面快捷方式入口(M4-H P3.5):-i <实例> launch <版本> [--account X|--username Y]。
            // 与 Core/Launcher/Shortcut.LaunchArgs 的输出严格对齐,走与 UI 相同的启动链路。
            var cli = Session.CommandLine.Parse(args);
            if (cli.Kind != Session.CliKind.None)
            {
                int code = Session.CommandLine.Run(cli);
                Common.AppLog.Info($"=== CLI 退出({cli.Kind},退出码 {code})===");
                return code;
            }

            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            Common.AppLog.Info("=== 正常退出 ===");
            return 0;
        }
        catch (Exception ex)
        {
            Common.AppLog.Error("启动/运行失败", ex);
            return 4;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .LogToTrace()
        .AfterSetup(_ =>
        {
            // 默认 Trace 汇出到文件;UI 线程未处理异常也落盘(否则窗口直接消失无迹可查)
            Avalonia.Logging.Logger.Sink = new Common.AppLogSink();
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Common.AppLog.Error("unhandled(UI)", e.Exception);
                e.Handled = false;
            };
        });
}