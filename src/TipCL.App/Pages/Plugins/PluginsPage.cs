// 来源: Windows 版参考仓库 src/TipCL/Pages/Plugins/PluginsPage*.cs（M2-B4，WPF → Avalonia 移植整合）。
// M2 阶段数据面：列表 / 启停 / 卸载 / 本地安装 / 开发链接走 Core 的 PluginStateStore + PluginDirs +
// PluginManifest（无 RPC 桥）；市场索引经 Core.PluginMarket 直连（镜像语义同后端）；扩展运行时
// （Node/.NET 宿主）留 M3，安装/更新按钮与运行状态按 R3 §7 的降级口径给占位提示。
// WebView2 承载面（page/aiView/overlay）按 UiDispatch 降级为「占位 + 在浏览器打开」。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;

using PluginRuntime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Pages.Plugins;

/// <summary>
/// 顶部页签「扩展」：扩展市场 / 已安装；开发者、扩展设置（市场源等）收在右上 ⋯ 菜单。
/// 扩展设置是本页里的子视图（Windows 版同构：不是对话框）。
/// </summary>
public sealed partial class PluginsPage : PageBase
{
    private enum Tab { Market, Installed, Dev }

    private const string MoreGlyph = "⋯";
    private const string RefreshGlyph = "⟳";
    private const string SettingsGlyph = "⚙";
    private const string DevGlyph = "⌨";
    private const string SearchGlyph = "⌕";
    private const string BackGlyph = "←";

    private readonly ToggleButton _tInstalled;
    private readonly ToggleButton _tMarket;
    private readonly ContentControl _body = new ContentControl { Focusable = false };

    private Tab _tab;

    private readonly UniformGrid _installedHost = new UniformGrid { Margin = new Thickness(15, 0, 15, 16) };
    /// <summary>「已安装」分段的容器:只在第一次进分段时建一次 —— 每次重建会把 _installedHost 从旧父节点上摘下来,
    /// 旧容器仍持有它,再 Add 就抛「already has a visual parent」(切走再切回必崩)。</summary>
    private Control _installedView = null!;
    private List<PluginInfo> _installed = new List<PluginInfo>();

    private TextBox _search = null!;
    private WrapPanel _tagBar = null!;
    private StackPanel _marketHost = new StackPanel { Spacing = 10 };
    private bool _marketLoaded;
    private List<MarketItem> _market = new List<MarketItem>();
    /// <summary>「有更新」徽标只在读市场索引时顺带取一次(避免每次进已安装分段都联网)。</summary>
    private bool _badgeFetching;
    private readonly Dictionary<string, PyDict> _entries = new Dictionary<string, PyDict>(StringComparer.Ordinal);
    private TextBlock _marketInfo = null!;
    private string _tag = "";
    private Control _marketView = null!;

    private Control _devView = null!;

    private readonly PluginDirs _dirs;
    private readonly PluginStateStore _store;

    private ExtensionPackStore InstalledStore { get; }

    private ExtensionMarket OfficialMarket { get; }

    public PluginsPage() : this(PluginRuntime.Host.Dirs, PluginRuntime.Host.StateStore, ExtensionPacks.Store, ExtensionPacks.Market) { }

    // Both inventories must describe the same profile. Use the launcher's live
    // session in the app, not a new store that loses pending-restart state.
    internal PluginsPage(PluginDirs dirs, PluginStateStore state, ExtensionPackStore inventory, ExtensionMarket? market = null)
        : base("plugins", I18nCore.Tr("扩展系统"))
    {
        _dirs = dirs;
        _store = state;
        InstalledStore = inventory;
        OfficialMarket = market ?? ExtensionMarket.Open(inventory);
        _tInstalled = TabBtn(I18nCore.Tr("已安装"), Tab.Installed);
        _tMarket = TabBtn(I18nCore.Tr("扩展市场"), Tab.Market);
        var more = U.IconBtn(MoreGlyph, I18nCore.Tr("更多"));
        var menu = new ContextMenu();
        AddItem(menu, I18nCore.Tr("刷新"), RefreshGlyph, delegate { _ = ReloadAllAsync(); });
        if (ExtensionPacks.IsEnabled(ExtensionPacks.DevTools))
            AddItem(menu, I18nCore.Tr("开发者"), DevGlyph, delegate { SelectTab(Tab.Dev); });
        AddItem(menu, I18nCore.Tr("扩展设置"), SettingsGlyph, delegate { ShowSubView(I18nCore.Tr("扩展设置"), new ScrollViewer { Content = PluginSettingsCard.Build() }); });
        more.ContextMenu = menu;
        more.Click += delegate
        {
            // [audit/B] 菜单要挂在**已进可视树**的按钮上才能定位;卡片刚被移出列表 / 连点时
            // 目标可能没有可视根,Open 会抛(Avalonia 侧是 InvalidOperationException;
            // aud-wpf 报的 WPF「⋯」抛 ArgumentException 属同一类)。这里先判可视根,再兜住异常,
            // 保证一个菜单打不开不会把整个界面带走。
            if (more.GetVisualRoot() == null)
            {
                return;
            }
            try
            {
                menu.PlacementTarget = more;
                menu.Open(menu.PlacementTarget);
            }
            catch (Exception ex)
            {
                AppLog.Warn("扩展页「更多」菜单打不开: " + ex.Message);
            }
        };
        var head = U.G(null, "*,Auto");
        TipCL.Presentation.SimpleLayoutHost.Bind(head, "extensions.tabs", _tMarket, _tInstalled);
        head.Margin = new Thickness(22, 16, 22, 12);
        head.Add(new Border
        {
            Theme = U.Theme("Seg.Rail"),
            Child = U.H(0, _tMarket, _tInstalled),
            HorizontalAlignment = HorizontalAlignment.Left,
        }, 0);
        head.Add(U.H(6,
            new PluginSlotHost(PluginSlots.PluginsToolbar), // PLUGIN-UI-EXT：plugins.toolbar
            U.Btn(I18nCore.Tr("从文件安装"), BtnKind.Normal, async delegate
            {
                string? path = await Dlg.PickFile(I18nCore.Tr("选择扩展包"), "*.zip", "*.tipclx");
                if (path?.EndsWith(".tipclx", StringComparison.OrdinalIgnoreCase) == true) await InstallPackAsync(path);
                else if (path != null) await InstallLocalAsync(path, dev: false);
            }), more).VCenter(), 0, 1);
        // [R32-LINMORE] 规格 §3-问题3:扩展页整体改成区块宿主 BlockHost("plugins"),两个区块 =「页签」「内容」。
        // 边距 / 间距都传 0:head 与 _body 自己管各自的边距,区块之间不额外留空隙
        // (原来就是 Grid("Auto,*") 两行贴合,这样默认(非编辑态)渲染与旧版一致)。
        // V-1(Windows 复验单):「内容」块在非编辑态吃掉内容区剩下的高度 —— 原来 _body 在 Grid 的 * 行,
        // 空状态占位(U.Empty 自带 VerticalAlignment=Center)是页面中部居中的;挂上这个标记后仍然居中。
        LayoutFill.SetFillsBody(_body, true);
        Content = new BlockHost("plugins", new List<BlockSpec>
        {
            // [2026-11-19 修复 #7] 网格模式下的最小列宽:旧存档里被缩成 1 列的块渲染时撑回来,
            // 否则扩展卡片网格「被压成一条细线、扩展全看不见」(录屏 1:06–1:16)。只影响渲染,不改写存档。
            new BlockSpec { Id = "tabs", Title = I18nCore.Tr("页签"), Content = head, MinCols = 4 },
            new BlockSpec { Id = "body", Title = I18nCore.Tr("内容"), Content = _body, MinCols = 6 },
        }, new Thickness(0), PluginsDefaultPage());
        BuildMarketChrome();
        if (ExtensionPacks.IsEnabled(ExtensionPacks.DevTools)) BuildDev();
        HookDrop();
        SelectTab(Tab.Market);
        AttachedToVisualTree += delegate { _ = LoadInstalledAsync(); };
    }

    /// <summary>给外部用：直接打开某个标签（比如设置页里的「模型供应商」入口）。</summary>
    // [R32-LINMORE] 规格 §4-能力2:扩展页的出厂默认布局 —— 单列 stack、间距与页边距都是 0
    // (head 与 _body 自带边距,区块之间不留空隙)。布局文件里还没有 plugins 记录时用它。
    private static PageLayoutV2 PluginsDefaultPage()
    {
        var page = new PageLayoutV2
        {
            Mode = LayoutSchema.ModeStack,
            Gap = 0.0,
            Pad = new double[] { 0.0, 0.0, 0.0, 0.0 },
        };
        page.Blocks.Add(new BlockLayout { Id = "tabs", Span = 1, Z = 0 });
        page.Blocks.Add(new BlockLayout { Id = "body", Span = 1, Z = 1 });
        return page;
    }

    public void ShowTab(string name)
    {
        SelectTab(name switch
        {
            "packs" or "market" => Tab.Market,
            "dev" => Tab.Dev,
            _ => Tab.Installed,
        });
    }

    // ————— 拖放安装(M4-H P7:统一入口 Common/FileDrop) —————

    private void HookDrop()
    {
        // 扩展页的偏好是 plugin:认不出的 zip/文件夹按扩展包处理(与参考版 FileDrop.DropContext.PreferKind 同义)
        FileDrop.Attach(this, () => new FileDrop.DropContext { PreferKind = FileKinds.Plugin });
    }

    private ToggleButton TabBtn(string text, Tab tab)
    {
        var b = new ToggleButton
        {
            Content = U.Txt(text),
            Theme = U.Theme("Seg.Item"),
        };
        b.Click += delegate { SelectTab(tab); };
        return b;
    }

    private void SelectTab(Tab tab)
    {
        if (tab == Tab.Dev && !ExtensionPacks.IsEnabled(ExtensionPacks.DevTools)) tab = Tab.Market;
        _tab = tab;
        _tInstalled.IsChecked = tab == Tab.Installed;
        _tMarket.IsChecked = tab == Tab.Market;
        switch (tab)
        {
            case Tab.Installed:
                _installedView ??= new ScrollViewer { Content = InstalledContent(), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                _body.Content = _installedView;
                _ = LoadInstalledAsync();
                break;
            case Tab.Market:
                _body.Content = _marketView;
                if (!_marketLoaded && !_badgeFetching && this.GetVisualRoot() != null) _ = LoadMarketAsync(refresh: false);
                else RenderMarket();
                break;
            case Tab.Dev:
                _body.Content = _devView;
                _ = LoadDevAsync();
                break;
        }
    }

    internal async Task ReloadAllAsync()
    {
        await LoadInstalledAsync();
        if (_tab == Tab.Market) await LoadMarketAsync(refresh: true);
        else if (_tab == Tab.Dev) await LoadDevAsync();
    }


    // ————— 公共小件 —————

    internal static void AddItem(ItemsControl menu, string header, string glyph, Action act)
    {
        var mi = new MenuItem
        {
            Header = U.H(6, U.Txt(glyph, 13), U.Txt(header)),
        };
        mi.Click += delegate { act(); };
        menu.Items.Add(mi);
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            OpenUrl(path);
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("打不开文件夹"), ex.Message, ToastKind.Warning);
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            ShellOpen.Url(url); // AI2-integration:统一入口
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("打不开链接"), ex.Message, ToastKind.Warning);
        }
    }
    /// <summary>
    /// 已安装分段的固定说明:Node 扩展由宿主子进程真的执行;.NET(WPF)扩展仍然加载不了。
    /// 放在最上面而不是埋在「开发者」里 —— 用户切到这一页就该知道哪些能跑、哪些不能。
    /// </summary>
    private static Control RuntimeNotice()
    {
        var note = U.V(4,
            U.Section(I18nCore.Tr("第三方扩展")),
            U.Small(I18nCore.Tr("声明式扩展只提供视图或内置选项，不运行代码。旧版 WPF 扩展仅限 Windows 桌面版。")).Wrap(),
            U.Small(I18nCore.Tr("Node 扩展启用后可以读写文件、联网和运行程序。请只安装你信任的扩展。")).Wrap());
        var card = U.Card(note, 12);
        card.Margin = new Thickness(15, 8, 15, 4);
        return card;
    }

}
