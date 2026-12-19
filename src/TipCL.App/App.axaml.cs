using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TipCL.App.Shell;

namespace TipCL.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // R30-WP3b:语言设置接线。此前整棵 Linux 树没有任何地方调用 I18nCore.InitLanguage(),
        // 于是 CurrentLang 永远是字段初值 "zh_CN" —— 设置页写进 config.json 的 language
        // 从来没有人读回来,界面上的「重启后完全生效」是空承诺。
        // 这里在建任何窗口/页面之前补上这一次调用(必须在 lifetime 判断之外:
        // --smoke 走 SetupWithoutStarting(),此时没有 classic desktop lifetime,
        // 放进 if 里就覆盖不到无头截图路径,本项修复也就无法自证)。
        TipCL.Core.Launcher.I18nCore.InitLanguage();
        TipCL.App.Common.TimedWallpaper.EnsureRegistered();
        TipCL.ExtensionUi.InstanceIcons.EnsureRegistered();
        TipCL.ExtensionUi.ServiceSlot.EnsureRegistered();

        // R32-LINT:接线部件内容工厂(自建块 custom:<widgetId> / 插件块 plugin:...)。
        // 对齐 Windows 真源 windos/src/TipCL/App.xaml.cs:94 —— 在 I18n.Init 之后、
        // V1Bridge 注入口之前，请已启用的布局包注册区块工厂。
        // 与上面的 InitLanguage 同理,必须放在 lifetime 判断之外:--smoke 走
        // SetupWithoutStarting(),此时没有 classic desktop lifetime,放进 if 里则
        // 自建块/插件块在无头截图路径上挂不上去,本项接线也就无法自证。
        // 在此之前 Linux 生产代码里没有任何调用点,工厂就绪但没插电(R32-LWD 报告 7.1)。
        TipCL.App.Pages.Layout.LayoutExtension.Open()?.RegisterWidgets();

        // 插件宿主 API 接线：launcher / ui 后端注入 + 真实事件（任务/实例/游戏/主题）喂给插件总线。
        // 必须在任何插件可能被启动之前调用；无头截图路径（--smoke）也要接（它只订阅进程内事件，不开窗口）。
        TipCL.App.Common.Plugins.PluginHostBridge.Init();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            TipCL.Presentation.DesktopPages.EnsureDefaults();
            TipCL.App.Pages.Layout.LayoutFx.Wire(); // M2-B4：布局 JSON 导出/导入与 Toast 接线
            // R32-LW:注入 v1 投影实现(对齐 windos App.xaml.cs:97 LayoutStoreV2.V1Bridge = new PagesLayoutV1Bridge())。
            // 必须在建窗口之前装配:v2 首次加载/迁移时就要能读旧的 ui_page_layouts.json,并把 v2 写回 v1。
            TipCL.Core.Launcher.Layout.LayoutStoreV2.V1Bridge = new TipCL.App.Pages.Layout.PagesLayoutV1Bridge();
            // --webview-smoke 自带窗口与截图驱动(Session/WebViewSmoke.cs),这里不再建第二个主窗口,
            // 也不能弹首启向导挡住网页。
            if (!TipCL.App.Session.WebViewSmoke.IsActive)
            {
                var win = new Shell.MainWindow();
                desktop.MainWindow = win;
                // 插件启动加载:把「已启用、能跑」的插件拉起来(Node 子进程,几百毫秒/个,放后台线程)。
                // 之前这里什么也不做 —— 开关拨到「启用」只是写了 plugins.json,得重启也没人拉,
                // 用户看到「已启用」其实什么都没发生。--smoke / 视觉巡检 / 网页冒烟是确定性截图路径,
                // 装上过的插件会往里弹界面,这几条路径不自动加载。
                bool deterministic = Environment.GetCommandLineArgs().Contains("--smoke")
                    || Environment.GetCommandLineArgs().Contains("--visual-tour");
                if (!deterministic)
                    win.InitialProviders = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            var loaded = TipCL.App.Common.Plugins.PluginRuntime.LoadEnabled();
                            if (loaded.Count > 0)
                                TipCL.App.Common.AppLog.Info("启动时加载扩展:" + string.Join(",", loaded));
                        }
                        catch (Exception ex)
                        {
                            TipCL.App.Common.AppLog.Warn("启动时加载扩展失败: " + ex.Message);
                        }
                    });
                // M4-H P4:首启向导 + 反馈同意门(照 Windows 启动顺序);--smoke 时不打扰无头截图。
                if (!Environment.GetCommandLineArgs().Contains("--smoke"))
                    _ = win.RunStartupPromptsAsync();
                // 桌面快捷方式 / 脚本入口:--open-saves <实例> [版本] 直接打开与界面同一条存档管理窗口。
                if (Session.OpenSavesCommand.TryParse(Environment.GetCommandLineArgs(), out var opensInstance, out var opensVersion))
                {
                    Common.AppLog.Info("--open-saves 请求: " + opensInstance + " / " + (opensVersion ?? ""));
                    void OpenSavesOnce(object? sender, EventArgs args)
                    {
                        win.Opened -= OpenSavesOnce;
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                            _ = Pages.Version.SaveManagerDialog.ShowAsync(opensInstance, opensVersion, null, win));
                    }
                    win.Opened += OpenSavesOnce;
                }
                // 内置 AI 网关有两条线(国际出口走 CF 线、大陆出口走直连线),该走哪条按**出口 IP 归属**择优。
                // 探测放后台(多来源并发问,结论缓存 30 分钟),别拖住启动;--smoke 无头截图不做任何联网动作。
                if (!Environment.GetCommandLineArgs().Contains("--smoke"))
                    _ = TipCL.Core.Launcher.Ai.Route.Warmup();
            }
            desktop.Exit += (_, _) =>
            {
                try { TipCL.App.Common.Plugins.PluginRuntime.Shutdown(); }
                finally { TipCL.Presentation.DesktopPages.Shutdown(); }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
