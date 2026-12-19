using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.App.Shell;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui; // 命名空间 TipCL.App.Pages.* 下 `Ui` 会被解析成命名空间而非类（B0/B2 同款约定）
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

namespace TipCL.App.Pages.Install;

// 安装页（移植自 Windows 版 Pages/InstallPage.cs compact 分支，install2 设计）：
// 由下载页原版列表「安装」进入，作为下载页的子视图（不进导航注册）。
// 业务：list_loader_versions 探测（并发）/ create_instance / install_game（IApi StartTask 队列）/
// Fabric API（Modrinth fabric-api，主任务成功后追加安装任务）。
public sealed class InstallPage : UserControl
{
    private static readonly string[] Names = { I18nCore.Tr("不安装"), "Fabric", "Forge", "NeoForge", "Quilt" };

    private static readonly string[] LoaderKeys = { "fabric", "forge", "neoforge", "quilt", "optifine", "liteloader" };

    /// <summary>粗略体积估算（MB，不含首次下载的共享资源文件）。</summary>
    private static readonly int[] Mb = { 30, 1, 15, 15, 2 };

    private readonly string _ver;

    private readonly TextBox _name;

    private readonly TextBlock _nameHint = UiClass.Small("");

    private readonly Border[] _cards = new Border[5];

    private readonly Border?[] _chks = new Border[5];

    private readonly TextBlock[] _subs = new TextBlock[5];

    private readonly List<LoaderRow>?[] _vers = new List<LoaderRow>?[5];

    private readonly ComboBox _loaderVer = UiClass.Combo(null, null, 220);

    private readonly TextBlock _verLabel = UiClass.Txt("", 13.5);

    private readonly CheckBox _api = UiClass.Switch();

    private readonly CheckBox _of = UiClass.Switch();

    private readonly CheckBox _lite = UiClass.Switch();

    private readonly TextBlock _ofWhy = UiClass.Small("");

    private readonly TextBlock _ofName = UiClass.Txt("OptiFine", 13.5);

    private readonly Control _verRow;

    private readonly Control _apiRow;

    private readonly Control _liteRow;

    private readonly TextBlock _sum = UiClass.Txt("", 13, bold: true);

    private readonly TextBlock _size = UiClass.Muted("");

    private readonly Button _go;

    private List<string> _instances = new();

    private int _sel;

    private readonly TextBlock _liteName = UiClass.Txt("LiteLoader", 13.5);

    private readonly ComboBox _ofVersion = UiClass.Combo(null, null, 190);

    private readonly ComboBox _liteVersion = UiClass.Combo(null, null, 190);

    private LoaderChoicePlan? _choice;

    private bool _installing;

    private string _ofStatus = "…";

    private CancellationTokenSource? _probe;

    private bool _loaded;

    private bool _autoName = true;

    private string _lastAutoName = "";

    public InstallPage(string version, string typeLabel, Action back)
    {
        _ver = version;
        // R36-F4:名字框不再默认填版本号(仅作占位),加载后回填“当前实例”,默认装入已有实例。
        _name = UiClass.Input(version, "");
        _name.Height = 38;
        _name.Padding = new Thickness(10, 3, 10, 3);
        _name.FontWeight = FontWeight.SemiBold;
        _name.TextChanged += (_, _) =>
        {
            if (_name.Text != _lastAutoName)
                _autoName = false;
            SyncName();
        };
        var bk = UiClass.Btn("", BtnKind.Normal, (_, _) => back());
        bk.Content = IconLib.Make("Back", "B.Ink", 14);
        bk.Width = bk.Height = 32;
        bk.Padding = new Thickness(0);
        var title = UiClass.Txt($"安装 Minecraft {version}", 20, bold: true);
        title.FontWeight = FontWeight.ExtraBold;
        var head = UiClass.H(10, bk, title, UiClass.Tag(typeLabel, "B.Ok", "B.AccentSoft"));
        title.VerticalAlignment = VerticalAlignment.Center;
        // [layout-fix 第三批] 标题行成了「标题」区块:左右 22 改由宿主边距给,块内只留上下 14 / 10
        head.Margin = new Thickness(0, 14, 0, 10);

        // ── 加载器 5 卡 ──
        var lds = UiClass.G(null, "*,*,*,*,*");
        for (int i = 0; i < 5; i++)
        {
            int k = i;
            _subs[i] = UiClass.Small(i == 0 ? I18nCore.Tr("纯原版") : "…");
            var chk = new Border
            {
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 9, 10, 0),
                Child = IconLib.Make("Check", "B.OnAccent", 9),
            }.Dyn(Border.BackgroundProperty, "B.Accent");
            var name = UiClass.Txt(Names[i], 14, bold: true);
            var tile = LoaderIcons.Tile(i == 0 ? "vanilla" : Names[i], Names[i]);
            var g = new Grid();
            var left = UiClass.H(10, tile, UiClass.V(1, name, _subs[i]));
            left.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(left);
            g.Children.Add(chk);
            var card = UiClass.Card(g, 11);
            card.BorderThickness = new Thickness(1.5);
            card.Cursor = new Cursor(StandardCursorType.Hand);
            card.Margin = new Thickness(i == 0 ? 0 : 5, 0, i == 4 ? 0 : 5, 0);
            card.PointerReleased += (_, e) =>
            {
                if (card.IsEnabled && k != _sel)
                    Select(k);
                e.Handled = true;
            };
            card.IsEnabled = i == 0;
            card.Opacity = i == 0 ? 1.0 : 0.45;
            _cards[i] = card;
            _chks[i] = chk;
            lds.Add(card, 0, i);
        }

        // ── 开关卡 ──
        _loaderVer.SelectionChanged += (_, _) => Sync();
        _api.IsCheckedChanged += (_, _) => Sync();
        _of.IsCheckedChanged += (_, _) => Sync();
        _lite.IsCheckedChanged += (_, _) => Sync();
        _verRow = Row(_verLabel, null, _loaderVer);
        _apiRow = SepRow(Row(UiClass.Txt("Fabric API", 13.5), I18nCore.Tr("大多数 Fabric 模组都需要"), _api));
        var ofGrid = Row(_ofName, null, _of);
        var why = _ofWhy;
        why.VerticalAlignment = VerticalAlignment.Center;
        why.Margin = new Thickness(8, 0, 0, 0);
        ((Grid)ofGrid).Add(why, 0, 1);
        ((Grid)ofGrid).Add(_ofVersion, 0, 1);
        _ofVersion.SelectionChanged += (_, _) => Sync();
        _liteVersion.SelectionChanged += (_, _) => Sync();
        _lite.IsEnabled = false;
        var liteGrid = Row(_liteName, null, _lite);
        ((Grid)liteGrid).Add(_liteVersion, 0, 1);
        _liteRow = SepRow(liteGrid);
        _liteRow.IsVisible = false;
        var vbox = UiClass.Card(UiClass.V(0, _verRow, _apiRow, SepRow(ofGrid), _liteRow), 0);
        vbox.Padding = new Thickness(0, 4, 0, 4);
        vbox.Margin = new Thickness(0, 10, 0, 0);

        // ── 实例名称 ──
        var nm = new Grid();
        nm.Children.Add(_name);
        var hint = _nameHint;
        hint.HorizontalAlignment = HorizontalAlignment.Right;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.Margin = new Thickness(0, 0, 14, 0);
        hint.IsHitTestVisible = false;
        nm.Children.Add(hint);

        // [layout-fix 第三批] 原来的 body = V(0, 实例名称标签, 名称框, 模组加载器标签, 5 卡, 开关卡),外边距 22,0,22,16。
        // 现在按小节拆成区块(间距 0,边距同值),小节内部原样 ⇒ 没有存档时逐行位置不变。
        var nameBlock = UiClass.V(0, Label(I18nCore.Tr("实例名称"), 8), nm);
        var loaderBlock = UiClass.V(0, Label(I18nCore.Tr("模组加载器"), 14), lds);

        // ── 底部固定栏 ──
        _go = UiClass.Btn("", BtnKind.Primary, (_, _) => _ = InstallAsync());
        _go.Content = UiClass.H(8, IconLib.Make("Download", "B.OnAccentStrong", 14), UiClass.Txt(I18nCore.Tr("开始安装"), 13, bold: true).Dyn(TextBlock.ForegroundProperty, "B.OnAccentStrong"));
        _go.Height = 38;
        _go.Padding = new Thickness(20, 0, 20, 0);
        ToolTip.SetTip(_size, I18nCore.Tr("估算值，不含首次下载的共享资源文件"));
        var foot = UiClass.G(null, "Auto,*,Auto");
        foot.Add(UiClass.H(6, UiClass.Muted(I18nCore.Tr("将安装")), _sum, _size), 0);
        ((StackPanel)foot.Children[0]).VerticalAlignment = VerticalAlignment.Center;
        foot.Add(_go, 0, 2);
        var footBar = new Border
        {
            Child = foot,
            Padding = new Thickness(22, 12, 22, 12),
            BorderThickness = new Thickness(0, 1, 0, 0),
        }.Dyn(Border.BackgroundProperty, "B.GlassStrong")
         .Dyn(Border.BorderBrushProperty, "B.RowLine");

        // [layout-fix 第三批] 可拖区域 = 区块宿主 BlockHost("install"):标题 / 实例名称 / 模组加载器 / 安装选项;
        // 底部「将安装 … / 开始安装」栏**固定在页面底部**,不进可拖区域(宿主外的第二行)。
        // 宿主自带纵向滚动(原来 head 之下那块 ScrollViewer 的角色);标题行现在跟着内容一起滚,静止时位置不变。
        var blocks = new TipCL.App.Pages.Layout.BlockHost(LayoutPageId, new List<TipCL.App.Pages.Layout.BlockSpec>
        {
            new() { Id = "header", Title = I18nCore.Tr("标题"), Content = head },
            new() { Id = "name", Title = I18nCore.Tr("实例名称"), Content = nameBlock },
            new() { Id = "loaders", Title = I18nCore.Tr("模组加载器"), Content = loaderBlock },
            new() { Id = "options", Title = I18nCore.Tr("安装选项"), Content = vbox },
        }, new Thickness(22, 0, 22, 16), DefaultLayout())
        {
            // 非编辑态收起宿主底部托盘外壳 ⇒ 滚动视口一直到安装栏上沿,与拆块前一致
            CollapseIdleBottom = true,
        };
        var root = UiClass.G("*,Auto");
        root.Add(blocks, 0);
        root.Add(footBar, 1);
        TipCL.Presentation.SimpleLayoutHost.Bind(lds, "catalog.install", footBar, foot, bk);
        Content = root;
        Select(0);
        Loaded += (_, _) => _ = LoadAsync();
        Unloaded += (_, _) => _probe?.Cancel();
    }

    /// <summary>布局文档里的页面 id(设置 → 布局 → 页面区块里的「版本安装」)。</summary>
    public const string LayoutPageId = "install";

    /// <summary>[layout-fix 第三批] 出厂布局:单列纵向、间距 0、边距 22,0,22,16(= 原 body 外边距)。</summary>
    internal static TipCL.Core.Launcher.Layout.PageLayoutV2 DefaultLayout()
    {
        var page = new TipCL.Core.Launcher.Layout.PageLayoutV2
        {
            Mode = TipCL.Core.Launcher.Layout.LayoutSchema.ModeStack,
            Gap = 0.0,
            Pad = new double[] { 22.0, 0.0, 22.0, 16.0 },
        };
        string[] ids = { "header", "name", "loaders", "options" };
        for (int i = 0; i < ids.Length; i++)
            page.Blocks.Add(new TipCL.Core.Launcher.Layout.BlockLayout { Id = ids[i], Span = 1, Z = i });
        return page;
    }

    // ───────────────────────────── 构建小工具 ─────────────────────────────

    private static TextBlock Label(string text, double top)
    {
        var t = UiClass.Txt(text, 12.5, bold: true, "B.InkMuted");
        t.Margin = new Thickness(2, top, 0, 7);
        return t;
    }

    private static Grid Row(TextBlock name, string? hint, Control right)
    {
        var g = UiClass.G(null, "Auto,*,Auto");
        g.Height = 42;
        g.Margin = new Thickness(16, 0, 16, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        g.Add(name, 0);
        if (hint != null)
        {
            var h = UiClass.Small(hint);
            h.VerticalAlignment = VerticalAlignment.Center;
            h.Margin = new Thickness(8, 0, 0, 0);
            g.Add(h, 0, 1);
        }
        right.VerticalAlignment = VerticalAlignment.Center;
        g.Add(right, 0, 2);
        return g;
    }

    /// <summary>行上方 1px 分隔线（install2 .vr，随行一起折叠）。</summary>
    private static Control SepRow(Control row)
    {
        var b = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
        b.Dyn(Border.BorderBrushProperty, "B.RowLine");
        return b;
    }

    // ───────────────────────────── 数据加载 ─────────────────────────────

    private async Task LoadAsync()
    {
        if (_loaded) return;
        using var request = new CancellationTokenSource();
        _probe = request;
        try
        {
            await LoadAsync(request.Token);
        }
        finally
        {
            if (_probe == request) _probe = null;
        }
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        var infos = await InProcessApi.Instance.TryCallAsync<object?>("get_instances", null);
        if (ct.IsCancellationRequested) return;
        _instances = ParseNames(infos);
        await ApplyDefaultInstanceAsync(ct);
        if (ct.IsCancellationRequested) return;
        SyncName();
        // 加载器版本探测：6 请求并发（fabric/forge/neoforge/quilt/optifine/liteloader × 当前 MC 版本）
        _choice = LoaderChoicePlan.Current(CompositionHost.Current);
        var res = await Task.WhenAll(LoaderKeys.Select(k => ProbeAsync(k, ct)));
        if (ct.IsCancellationRequested) return;
        _loaded = true;
        for (int i = 1; i < 5; i++)
        {
            var rows = _vers[i] = res[i - 1];
            _subs[i].Text = rows == null ? I18nCore.Tr("加载失败")
                : rows.Count == 0 ? I18nCore.Tr("不支持此版本") : rows.FirstOrDefault(v => v.Recommended)?.Id ?? I18nCore.Tr("手动选择");
            _cards[i].IsEnabled = rows is { Count: > 0 };
            _cards[i].Opacity = _cards[i].IsEnabled ? 1.0 : 0.45;
        }
        SetAddonVersions(_ofVersion, res[4]);
        SetAddonVersions(_liteVersion, res[5]);
        _ofStatus = res[4] == null ? I18nCore.Tr("加载失败")
            : res[4] is { Count: 0 } ? I18nCore.Tr("此版本没有可用的 OptiFine") : "";
        _lite.IsEnabled = res[5] is { Count: > 0 };
        if (res[5] == null) _liteName.Text = "LiteLoader · " + I18nCore.Tr("加载失败");
        _liteRow.IsVisible = res[5] is not { Count: 0 };
        Select(_sel);
    }

    // R36-F4:回填“当前实例”作为默认装入目标(已有实例),避免默认按版本号新建实例。
    // 当前实例 = default_instance 指向的实例;若它失效/不在列表里,则回落到游戏根目录。
    private async Task ApplyDefaultInstanceAsync(CancellationToken ct)
    {
        if (!_autoName)
            return;
        string def = await InProcessApi.Instance.TryCallAsync<string>("get_setting", "", new { key = "default_instance", dflt = "" }) ?? "";
        if (def.Length == 0 || !_instances.Contains(def))
            def = await InProcessApi.Instance.TryCallAsync<string>("game_root_name", "") ?? "";
        if (ct.IsCancellationRequested || !_autoName) return;
        if (def.Length > 0 && _instances.Contains(def))
        {
            _lastAutoName = def;
            _name.Text = def;
        }
        else
        {
            // 一个可用实例都没有时退回版本号,至少不是空名(正常环境下根实例恒在,走不到这里)
            _lastAutoName = _ver;
            _name.Text = _ver;
        }
    }

    private static List<string> ParseNames(object? data)
    {
        var names = new List<string>();
        if (data is System.Collections.IEnumerable en && data is not string)
        {
            foreach (var item in en)
            {
                if (item is PyDict d && Py.S(d.Get("name")) is { Length: > 0 } n)
                    names.Add(n);
            }
        }
        return names;
    }

    // null = 获取失败；只有确认收到空列表，才表示该版本不受支持。
    private async Task<List<LoaderRow>?> ProbeAsync(string key, CancellationToken ct)
    {
        try
        {
            var data = await InProcessApi.Instance.CallAsync<List<object>>("list_loader_versions",
                new { mc_version = _ver, loader = key, include_recommendation = true }, ct);
            if (data == null) return null;
            var rows = new List<LoaderRow>();
            foreach (var item in data)
            {
                if (item is not PyDict d || d.Get("id") is not string { Length: > 0 } id || d.Get("recommended") is not bool recommended)
                    return null;
                rows.Add(new LoaderRow(id, recommended));
            }
            return rows;
        }
        catch (Exception ex) when (ex is InstallError or TaskCancelled or OperationCanceledException or InvalidCastException)
        {
            return null;
        }
    }

    private static void SetAddonVersions(ComboBox picker, List<LoaderRow>? rows)
    {
        if (rows == null) return;
        picker.ItemsSource = rows.Select(r => r.Id).ToArray();
        picker.SelectedIndex = rows.FindIndex(r => r.Recommended);
    }

    private void Select(int k)
    {
        var l = _vers[k];
        if (k > 0 && l is not { Count: > 0 }) return;
        _sel = k;
        for (int i = 0; i < 5; i++)
        {
            bool on = i == k;
            _cards[i].Dyn(Border.BorderBrushProperty, on ? "B.Accent" : "B.CardBorder");
            _cards[i].Dyn(Border.BackgroundProperty, on ? "B.AccentTint" : "B.Card");
            if (_chks[i] != null)
                _chks[i]!.IsVisible = on;
        }
        _verRow.IsVisible = k != 0;
        _verLabel.Text = $"{Names[k]} 版本";
        if (k > 0 && l != null)
        {
            int recommended = l.FindIndex(v => v.Recommended);
            _loaderVer.Items.Clear();
            foreach (var v in l) _loaderVer.Items.Add(v.Recommended ? $"{v.Id} · 推荐" : v.Id);
            _loaderVer.SelectedIndex = recommended;
        }
        bool fab = k == 1 || k == 4;
        _apiRow.IsVisible = fab;
        _api.IsChecked = fab;
        bool ofOk = _ofStatus.Length == 0 && (k == 0 || k == 2);
        _of.IsEnabled = ofOk;
        if (!ofOk)
            _of.IsChecked = false;
        _ofName.Opacity = ofOk ? 1.0 : 0.5;
        _ofWhy.Text = ofOk ? "" : (_ofStatus.Length > 0 ? _ofStatus : $"与 {Names[k]} 不兼容，可改装 Sodium + Iris");
        // R36-F4:不再随加载器选择把名字改成“加载器 + 版本号”;名字保持为加载时回填的当前实例。
        Sync();
    }

    private string LoaderVersion()
    {
        var l = _vers[_sel];
        int i = _loaderVer.SelectedIndex;
        if (_sel == 0 || l == null || i < 0 || i >= l.Count)
            return "";
        return l[i].Id;
    }

    // ───────────────────────────── 汇总 ─────────────────────────────

    private void Sync()
    {
        var parts = new List<string> { _ver };
        int mb = Mb[0];
        if (_sel > 0)
        {
            string v = LoaderVersion();
            parts.Add(Names[_sel] + (v.Length > 0 ? $" {v}" : ""));
            mb += Mb[_sel];
        }
        if (_sel > 0 && (_sel == 1 || _sel == 4) && _api.IsChecked == true)
        {
            parts.Add("Fabric API");
            mb += 2;
        }
        if (_of.IsChecked == true)
        {
            parts.Add("OptiFine");
            mb += 7;
        }
        if (_lite.IsChecked == true && _liteRow.IsVisible)
        {
            parts.Add("LiteLoader");
            mb += 1;
        }
        _ofVersion.IsVisible = _of.IsChecked == true;
        _liteVersion.IsVisible = _lite.IsChecked == true;
        _go.IsEnabled = !_installing && (_sel == 0 || LoaderVersion().Length > 0)
            && (_of.IsChecked != true || _ofVersion.SelectedItem is string)
            && (_lite.IsChecked != true || _liteVersion.SelectedItem is string);
        _sum.Text = string.Join(" + ", parts);
        _size.Text = $"· 约 {mb} MB";
    }

    private void SyncName()
    {
        string n = _name.Text?.Trim() ?? "";
        _nameHint.Text = n.Length == 0 ? "" : _instances.Contains(n) ? I18nCore.Tr("装入已有实例") : I18nCore.Tr("将新建实例");
    }

    // ───────────────────────────── 安装流 ─────────────────────────────

    private async Task InstallAsync()
    {
        if (!_go.IsEnabled) return;
        if ((_sel > 0 || _of.IsChecked == true || _lite.IsChecked == true)
            && _choice != LoaderChoicePlan.Current(CompositionHost.Current))
        {
            ToastHost.Show(I18nCore.Tr("加载器规则已变化，请重新打开安装页。"), "", ToastKind.Warning);
            return;
        }
        string name = _name.Text?.Trim() ?? "";
        if (name.Length == 0)
        {
            ToastHost.Show(I18nCore.Tr("请填写实例名称"), "", ToastKind.Warning);
            return;
        }
        _installing = true;
        _go.IsEnabled = false;
        // 任务体跑在线程池:控件状态必须先在 UI 线程取出再进任务,
        // 否则 _of.IsChecked / IsVisible 会触发 Avalonia VerifyAccess("Call from invalid thread")。
        bool optifine = _of.IsChecked == true;
        bool liteloader = _lite.IsChecked == true && _liteRow.IsVisible;
        string? ofVersion = optifine ? _ofVersion.SelectedItem as string : null;
        string? liteVersion = liteloader ? _liteVersion.SelectedItem as string : null;
        int sel = _sel;
        bool installFabricApi = (sel == 1 || sel == 4) && _api.IsChecked == true;
        string title = ComposeTaskTitle();
        string ver = _ver;
        string loader = sel == 0 ? "" : Names[sel];
        string? loaderVersion = LoaderVersion();
        try
        {
            if (!_instances.Contains(name))
            {
                var created = await InProcessApi.Instance.CallAsync<PyDict>("create_instance", new { name });
                name = (string)created!.Req("name");
            }

            var followUp = installFabricApi ? GameInstall.InstallTarget(name) : null;
            var mainRow = await InProcessApi.Instance.StartTaskAsync(title, async (progress, ct) =>
            {
                void Pump(ApiEvent ev)
                {
                    // 只搬运「后端原始事件」(不带 taskId);progress.Report 自己会再发一条带
                    // taskId 的事件,若不过滤会 Report→BridgeEvent→Pump→Report 无限递归(栈溢出)。
                    if (ev.TaskId.Length > 0) return;
                    if (ev.Event == "progress")
                        progress.Report(ev.Message, ev.Current, ev.Total);
                    else if (ev.Event == "log")
                        progress.Log(ev.Text);
                }
                var api = InProcessApi.Instance;
                api.BridgeEvent += Pump;
                try
                {
                    var extra = PyDict.Of(
                        "optifine", optifine,
                        "liteloader", liteloader);
                    if (ofVersion != null) extra["optifine_version"] = ofVersion;
                    if (liteVersion != null) extra["liteloader_version"] = liteVersion;
                    var installed = await api.CallAsync<PyDict>("install_game", new
                    {
                        version = ver,
                        loader,
                        loader_version = loaderVersion,
                        instance = name,
                        extra,
                    }, ct);
                    // Fabric API:主任务成功后追加(对齐 Windows 版 install_mod 链)
                    if (followUp != null)
                    {
                        string installedId = (string)installed!.Req("version_id");
                        await api.StartTaskAsync("安装模组 Fabric API", (p2, ct2) => Task.Run(() =>
                        {
                            var dm = new DownloadManager(2, (msg, cur, total) => p2.Report(msg, cur, total), token: ct2);
                            var target = GameInstall.RecheckTarget(followUp, installedId);
                            Mods.InstallModrinthMod(dm, "fabric-api", target, ver, loader: loader.ToLowerInvariant(),
                                mods_dir: VersionSettings.ModsDir(target, installedId));
                        }, ct2));
                    }
                }
                finally
                {
                    api.BridgeEvent -= Pump;
                }
            });

            // 飞行动画 FlyToTasks 在 Linux 降级为直接跳转（R2 §2.3）
            ToastHost.Show(I18nCore.Tr("已加入队列"), _sum.Text ?? "", ToastKind.Success);
            if (this.GetVisualRoot() is MainWindow win)
                win.Navigate("tasks");
        }
        catch (Exception ex)
        {
            ToastHost.Show(I18nCore.Tr("安装失败"), ex.Message, ToastKind.Warning);
        }
        finally
        {
            _installing = false;
            Sync();
        }
    }

    /// <summary>任务标题（对齐 Windows 版 install_game 后端的拼接文案）。</summary>
    private string ComposeTaskTitle()
    {
        var list = new List<string> { _ver };
        if (_sel > 0) list.Add(Names[_sel]);
        if (_of.IsChecked == true) list.Add("OptiFine");
        if (_lite.IsChecked == true && _liteRow.IsVisible) list.Add("LiteLoader");
        return I18nCore.Tr("安装游戏 ") + string.Join(" + ", list);
    }

    private sealed record LoaderRow(string Id, bool Recommended);
}
