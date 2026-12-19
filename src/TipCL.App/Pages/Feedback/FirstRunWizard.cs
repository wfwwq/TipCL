// 来源: Windows 版参考仓库 src/TipCL/Pages/FirstRunWizard.cs(M4-H P4 移植)。
// 向导顺序与可选方案来自已选扩展；真实控件、凭据和操作确认仍由宿主管理。
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using UiClass = TipCL.App.Ui.Ui;

namespace TipCL.App.Pages.Feedback;

/// <summary>首次运行向导(照 Windows 版 FirstRunWizard)。</summary>
public static class FirstRunWizard
{
    private static readonly (string Title, string Body)[] Highlights =
    {
        (I18nCore.Tr("把文件直接拖进窗口"), "整合包、模组、资源包、光影、存档、皮肤、壁纸都认;认不准会问你一句,不用先找对页面。"),
        ("版本管理是排版的中心", "「版本管理」页能按来源分组看版本、收藏、复制、重命名、隐藏;双击直接启动。"),
        (I18nCore.Tr("换个背景"), "设置页能设静态壁纸、指一个文件夹轮播;模糊和遮罩也在那儿调。"),
        ("AI 助手在标题栏", "崩溃日志看不懂、模组冲突理不清,可以直接问它。"),
        (I18nCore.Tr("这个向导随时能再看"), "「设置 → 通用」里点「重新运行向导」,目录、下载源、内存、隔离会再问一遍。"),
    };

    private static readonly (string Key, string Label)[] SrcOpts =
    {
        ("auto", "自动(官方慢则 BMCLAPI)"),
        ("official", I18nCore.Tr("仅官方")),
        ("bmclapi", I18nCore.Tr("仅 BMCLAPI")),
    };

    private static readonly (string Key, string Label)[] IsoOpts =
    {
        ("all", "完全独立(推荐)"),
        ("mods", I18nCore.Tr("隔离 Mod 与配置")),
        ("saves", I18nCore.Tr("隔离存档")),
        ("none", I18nCore.Tr("不隔离")),
    };

    public static async Task MaybeShowAsync(Task? initialProviders = null)
    {
        if (!Py.Truthy(Config.CONFIG.Get("first_run", false))) return;
        if (CompositionHost.Current.Pending.Contains(FirstRunPlan.Capability) && initialProviders != null)
            await initialProviders;
        if (Py.Truthy(Config.CONFIG.Get("first_run", false))) await ShowAsync(initial: true);
    }

    public static Task ShowAsync() => ShowAsync(initial: false);

    private static Task? _openWizard;

    // Both callers run on the UI thread. Keep one session through any final
    // confirmation and save, not just while the modeless panel is visible.
    private static Task ShowAsync(bool initial)
    {
        if (_openWizard is not { IsCompleted: false })
            _openWizard = ShowCoreAsync(initial);
        return _openWizard;
    }

    private static async Task ShowCoreAsync(bool initial)
    {
        var registry = CompositionHost.Current;
        var plan = FirstRunPlan.Current(registry);
        if (!plan.Available)
        {
            if (!initial) ToastHost.Show(I18nCore.Tr("向导没能打开"), I18nCore.Tr("区块不可用"), ToastKind.Warning);
            return;
        }
        var steps = plan.Steps(initial, supportsImport: true);
        bool Active() => ReferenceEquals(plan, FirstRunPlan.Current(registry));
        var api = InProcessApi.Instance;
        string curDir = Config.CONFIG.instances_dir;
        var gameDir = UiClass.Input(I18nCore.Tr("游戏目录"), curDir);
        var browse = U.Btn("浏览...", BtnKind.Chip, null, "Folder");
        browse.Click += (_, _) => _ = BrowseAsync();
        var dirRow = UiClass.G(null, "*,Auto");
        dirRow.Add(gameDir, 0, 0);
        browse.Mk(8, 0, 0, 0).VCenter();
        dirRow.Add(browse, 0, 1);

        var src = UiClass.Combo(SrcOpts.Select(o => o.Label));
        string curSrc = Py.S(Config.CONFIG.Get("download_source", "auto"));
        src.SelectedIndex = Math.Max(0, Array.FindIndex(SrcOpts, o => o.Key == (curSrc.Length > 0 ? curSrc : "auto")));

        var mem = UiClass.Sld(512, 32768, Clamp(Py.Int(Config.CONFIG.Get("default_memory_mb", 4096)), 512, 32768), 256);
        var memLbl = UiClass.Txt($"{(int)mem.Value} MB", 12, bold: true);
        mem.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty) memLbl.Text = $"{(int)mem.Value} MB";
        };
        var memRow = UiClass.G(null, "*,Auto");
        memRow.Add(mem.VCenter(), 0, 0);
        memLbl.Mk(10, 0, 0, 0).VCenter();
        memRow.Add(memLbl, 0, 1);

        var iso = UiClass.Combo(IsoOpts.Select(o => o.Label));
        string curIso = Py.S(Config.CONFIG.Get("default_isolation", "all"));
        iso.SelectedIndex = Math.Max(0, Array.FindIndex(IsoOpts, o => o.Key == (curIso.Length > 0 ? curIso : "all")));

        // AI 那一步:模型名 + API Key(键名与设置页一致;留空就整条不提交,不覆盖已有配置)
        string previousModel = steps.Contains("ai") ? Py.S(Config.CONFIG.Get("ai_model", "")) : "";
        var aiModel = UiClass.Input("deepseek-v4-flash / gpt-4o-mini", previousModel);
        var aiKey = UiClass.Pw();
        var aiTest = UiClass.Btn(I18nCore.Tr("测试连接"), BtnKind.Chip);
        var aiPage = UiClass.V(8,
            UiClass.Txt(I18nCore.Tr("AI 模型与 API Key（可以先留空）"), 14, bold: true),
            UiClass.Txt(I18nCore.Tr("模型名")), aiModel,
            UiClass.Small(I18nCore.Tr("常用的有 deepseek-v4-flash / gpt-4o-mini / qwen-plus；也可以填端点支持的任意模型名。")).Wrap(),
            UiClass.Txt("API Key"), aiKey,
            UiClass.Small(I18nCore.Tr("留空就不改；以后随时能在「设置 → AI 助手」里填。")).Wrap(),
            UiClass.H(8, aiTest),
            UiClass.Small(I18nCore.Tr("内置 AI 不用填这两项；想换成自己的网关，还要在「设置 → AI 助手」里把接入方式切成「自定义」并填端点地址。")).Wrap());

        var overview = UiClass.V(6, UiClass.Txt(I18nCore.Tr("启动向导"), 14, bold: true));
        var pages = new Control[steps.Length + 1];
        pages[0] = overview;
        for (int i = 0; i < steps.Length; ++i)
        {
            overview.Children.Add(UiClass.Muted($"{i + 1}. {FirstRunPlan.Label(steps[i])}"));
            pages[i + 1] = steps[i] switch
            {
                "directory" => UiClass.V(8,
                    UiClass.Txt(I18nCore.Tr("游戏目录（版本都装在这里）")), dirRow,
                    UiClass.Txt(I18nCore.Tr("文件下载源")), src,
                    UiClass.Small(I18nCore.Tr("国内网络建议保持「自动」：官方慢的时候会自己切到 BMCLAPI 镜像。")).Wrap()),
                "runtime" => RuntimePage(),
                "import" => TipCL.App.Pages.Library.LauncherImportDialog.Intro(),
                "ai" => aiPage,
                "tips" => BuildHighlights(),
                _ => throw new InvalidOperationException(steps[i])
            };
        }

        Control RuntimePage()
        {
            var page = UiClass.V(8, UiClass.Txt(I18nCore.Tr("默认内存")), memRow,
                UiClass.Txt(I18nCore.Tr("新版本默认隔离")), iso,
                UiClass.Small(I18nCore.Tr("「完全独立」= 每个版本有自己的 mods / 配置 / 存档，换版本不会把上一个版本的模组拖进去。")).Wrap());
            foreach (var preset in plan.Presets)
            {
                int option = Array.FindIndex(IsoOpts, item => item.Key == preset.Isolation);
                page.Children.Add(UiClass.Btn($"{preset.Memory} MB · {IsoOpts[option].Label}", BtnKind.Chip, (_, _) =>
                {
                    mem.Value = preset.Memory;
                    iso.SelectedIndex = option;
                }));
            }
            return page;
        }

        var hint = UiClass.Muted("");
        hint.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var step = UiClass.Small("");
        var host = new Grid { MinWidth = 470, MinHeight = 250 };
        foreach (var p in pages)
        {
            p.IsVisible = false;
            host.Children.Add(p);
        }

        var back = UiClass.Btn(I18nCore.Tr("上一步"));
        var next = UiClass.Btn(I18nCore.Tr("下一步"), BtnKind.Primary);
        var skip = UiClass.Btn(I18nCore.Tr("跳过向导"), BtnKind.Ghost);

        int index = 0;
        var done = new TaskCompletionSource<bool>();
        var footer = UiClass.G(null, "Auto,*,Auto,Auto");
        footer.Add(step.VCenter(), 0, 0);
        skip.Mk(0, 0, 8, 0).VCenter();
        footer.Add(skip, 0, 1);
        back.Mk(8, 0, 0, 0).VCenter();
        footer.Add(back, 0, 2);
        next.Mk(8, 0, 0, 0).VCenter();
        footer.Add(next, 0, 3);
        var body = UiClass.V(12, hint, host, UiClass.Sep(), footer);

        back.Click += (_, _) => Show(index - 1);
        next.Click += (_, _) =>
        {
            if (index < pages.Length - 1) Show(index + 1);
            else done.TrySetResult(true);
        };
        skip.Click += (_, _) => done.TrySetResult(false);

        // 「测试连接」:把这次填的模型 / Key 与已存的模式、地址合并再试一次;失败只提示,不阻断向导
        aiTest.Click += async (_, _) =>
        {
            if (!Active()) return;
            aiTest.IsEnabled = false;
            try
            {
                string model = AiModelTyped();
                string key = AiKeyTyped();
                var probe = new PyDict
                {
                    ["ai_mode"] = Py.S(Config.CONFIG.Get("ai_mode", "builtin")),
                    ["ai_base_url"] = Py.S(Config.CONFIG.Get("ai_base_url", "")),
                    ["ai_api_key"] = key.Length > 0 ? key : Py.S(Config.CONFIG.Get("ai_api_key", "")),
                    ["ai_model"] = model.Length > 0 ? model : Py.S(Config.CONFIG.Get("ai_model", "")),
                };
                string? reply = await api.CallAsync<string>("test_ai_connection", new { settings = probe });
                ToastHost.Show(I18nCore.Tr("AI 连接成功"), reply ?? "", ToastKind.Success);
            }
            catch (Exception ex)
            {
                ToastHost.Show(I18nCore.Tr("AI 连接失败"), I18nCore.Tr("没连上，可继续；以后在「设置 → AI 助手」里再试。") + "\n" + ex.Message, ToastKind.Warning);
            }
            finally
            {
                aiTest.IsEnabled = true;
            }
        };
        Show(0);

        // 非模态面板:三个按钮自己决定结果,拿到结果就关窗(照 Windows Dlg.Panel + layer.Close)
        var handle = Dlg.OpenPanel(I18nCore.Tr("欢迎使用 TipCL"), body, 560);
        bool? finished = await plan.DecisionAsync(registry, done.Task, handle.Closed);
        handle.Close();
        using var lease = registry.Acquire(FirstRunPlan.Capability);
        if (finished == null || !Active()) return;
        if (finished == false)
        {
            await SaveAsync(new { first_run = false });
            return;
        }

        string typed = gameDir.Text?.Trim() ?? "";
        if (steps.Contains("directory") && typed.Length > 0 && typed != curDir)
        {
            try
            {
                if (await TipCL.ExtensionUi.GameLocationDialog.ConfirmAsync(typed, curDir,
                    Py.Truthy(Config.CONFIG.Get("shared_libraries")), Py.Truthy(Config.CONFIG.Get("shared_assets")), Active) == null)
                    return;
            }
            catch (Exception ex)
            {
                await Dlg.Alert(I18nCore.Tr("游戏目录没能设置"), $"{typed}\n\n{ex.Message}\n\n已保留原来的目录,可到「设置」里重新选择。");
            }
        }
        if (!Active()) return;
        var data = plan.Settings(initial, SrcOpts[Math.Max(0, src.SelectedIndex)].Key,
            (int)mem.Value, IsoOpts[Math.Max(0, iso.SelectedIndex)].Key);
        if (steps.Contains("ai"))
        {
            string model = AiModelTyped(), key = AiKeyTyped();
            if (model.Length > 0 && model != previousModel) data["ai_model"] = model;
            if (key.Length > 0) data["ai_api_key"] = key;
        }
        if (await SaveAsync(data))
            ToastHost.Show(I18nCore.Tr("向导已完成"), "", ToastKind.Success);

        async Task<bool> SaveAsync(object settings)
        {
            if (await api.TryCallAsync<PyDict>("save_settings", null, new { data = settings, first_run_commit = true }) != null)
                return true;
            ToastHost.Show(I18nCore.Tr("保存失败"), I18nCore.Tr("启动向导"), ToastKind.Warning);
            return false;
        }

        void Show(int i)
        {
            index = Math.Clamp(i, 0, pages.Length - 1);
            for (int j = 0; j < pages.Length; j++) pages[j].IsVisible = j == index;
            hint.Text = FirstRunPlan.Hint(index == 0 ? "overview" : steps[index - 1]);
            step.Text = index == 0 ? "" : string.Format(I18nCore.Tr("第 {0} / {1} 步"), index, pages.Length - 1);
            back.IsEnabled = index > 0;
            string action = index == pages.Length - 1 ? I18nCore.Tr("开始使用") : I18nCore.Tr("下一步");
            next.Content = UiClass.Txt(action);
            Avalonia.Automation.AutomationProperties.SetName(next, action);
            Motion.FadeIn(pages[index], 200, 8);
        }

        async Task BrowseAsync()
        {
            if (!Active()) return;
            string? picked = await Dlg.PickFolder(I18nCore.Tr("选择游戏目录"));
            if (picked != null) gameDir.Text = picked;
        }

        string AiModelTyped() => (aiModel.Text ?? "").Trim();

        string AiKeyTyped() => (aiKey.Text ?? "").Trim();
    }

    private static Control BuildHighlights()
    {
        var col = UiClass.V(9);
        foreach (var (title, body) in Highlights)
        {
            col.Children.Add(UiClass.Txt(title, 13, bold: true));
            col.Children.Add(UiClass.Small(body).Wrap());
        }
        return col;
    }

    private static long Clamp(long v, long min, long max) => v < min ? min : v > max ? max : v;
}
