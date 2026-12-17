using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using TipCL.Services;
using U = TipCL.Services.Ui;
#else
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using U = TipCL.App.Ui.Ui;
#endif

#if NETFRAMEWORK
namespace TipCL.Pages.Plugins;
#else
namespace TipCL.App.Pages.Plugins;
#endif

public sealed partial class PluginsPage
{
    // Only the host's embedded manifests can produce a Pack. A community index
    // cannot assign that reference, including via "verified", tags, name or ID.
    private sealed class Listing
    {
        public readonly ExtensionPack? Pack;
        public readonly MarketItem? Community;
        public readonly string[] Tags;
        public string Id => Pack?.Id ?? Community!.Id;
        public string Name => Pack != null ? (English ? Pack.NameEn : Pack.Name) : Community!.DisplayName;
        public string Author => Pack != null ? ExtensionPacks.Market.Publisher : Community!.Author;
        public string Version => Pack?.Version ?? Community!.Version;
        public string Description => Pack != null ? (English ? Pack.DescriptionEn : Pack.Description) : Community!.Description;
        public string Summary => !string.IsNullOrWhiteSpace(Community?.Summary) ? Community!.Summary : Description;

        public Listing(ExtensionPackStatus status)
        {
            PackStatus = status;
            Pack = status.Manifest;
            Tags = new[] { Pack.Id switch
            {
                ExtensionPacks.Layout or ExtensionPacks.Wallpaper or ExtensionPacks.TimedWallpaper
                    or ExtensionPacks.InstanceIcons or ExtensionPacks.SimpleLayout => Tr("个性化"),
                ExtensionPacks.TimeMachine => Tr("存档"),
                ExtensionPacks.Mcp or ExtensionPacks.PhoneSync => Tr("互联"),
                ExtensionPacks.DevTools => Tr("开发工具"),
                _ => Tr("其他")
            } };
        }

        public Listing(MarketItem plugin, HashSet<string> reserved)
        {
            Community = plugin;
            Tags = plugin.Tags.Where(t => t.Length is > 0 and <= 24 && t.Trim() == t &&
                    !t.Any(char.IsControl) && !reserved.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (Tags.Length == 0) Tags = new[] { Tr("其他") };
        }

        public bool Compatible
        {
            get
            {
                if (Pack != null) return Pack.Compatible;
#if !NETFRAMEWORK
                if (Community!.Runtime == "dotnet") return false;
#endif
                return Community!.Compatible;
            }
        }

        public bool Matches(string query)
        {
            if (query.Length == 0) return true;
            IEnumerable<string> terms = new[] { Name, Id, Author, Description, Summary }.Concat(Tags);
            if (Pack != null)
                terms = terms.Concat(new[] { Pack.Name, Pack.NameEn, Pack.Description, Pack.DescriptionEn }).Concat(Pack.Capabilities);
            return terms.Any(s => s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public ExtensionPackStatus PackStatus { get; } = null!;
        public bool Installed => Pack != null ? PackStatus.Installed : Community!.Installed;
        public string State => !Compatible ? Tr("不兼容") :
            Pack != null ? (PackStatus.RestartRequired && PackStatus.Installed ? Tr("需重启") : PackState(PackStatus)) :
            Community!.Updatable ? Tr("有更新") : Community.Installed ? Tr("已安装") : Tr("未安装");
    }

    private static bool IsOfficialId(string id) => ExtensionPacks.Market.Listings.Any(
        p => string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase));

    private string? _marketSection;
    private readonly ContentControl _marketDetail = new ContentControl { Focusable = false };
    private readonly UniformGrid _marketGrid = new UniformGrid { Columns = 1, Margin = new Thickness(-5, 0, -5, 0) };
    private readonly CompositionHost _marketComposition = CompositionHost.Current;
    private ComboBox _marketOrder = null!;
    private CheckBox _compatibleOnly = null!;
    private TextBlock _marketCount = null!;

    private Panel MarketToolbar(Button sources)
    {
        _marketOrder = U.Combo(new[] { Tr("推荐排序"), Tr("名称排序"), Tr("已安装优先") }, width: English ? 155 : 115);
        AutomationProperties.SetName(_marketOrder, Tr("排序"));
        AutomationProperties.SetName(_search, Tr("搜索扩展、作者、标签或 ID"));
        _marketOrder.SelectionChanged += delegate { RenderMarket(); };
        // Re-read the current plan on the UI thread; changes may come from a worker.
        bool attached = false;
        void Redraw() { if (attached && _tab == Tab.Market) RenderMarket(); }
        void Changed(string key)
        {
            if (key != MarketBrowsePlan.Capability) return;
#if NETFRAMEWORK
            Dispatcher.BeginInvoke(new Action(Redraw));
#else
            Dispatcher.UIThread.Post(Redraw);
#endif
        }
        void Attach() { attached = true; _marketComposition.Changed += Changed; Redraw(); }
        void Detach() { attached = false; _marketComposition.Changed -= Changed; }
#if NETFRAMEWORK
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
#else
        AttachedToVisualTree += (_, _) => Attach();
        DetachedFromVisualTree += (_, _) => Detach();
#endif
        _compatibleOnly = U.Check(Tr("仅兼容"), false, delegate { RenderMarket(); });
        _compatibleOnly.Margin = new Thickness(12, 0, 12, 0);
        var controls = new WrapPanel();
        controls.Children.Add(_marketOrder.VCenter());
        controls.Children.Add(_compatibleOnly.VCenter());
        controls.Children.Add(sources.VCenter());
        var bar = U.G("Auto,Auto", "*,Auto");
        bar.Add(_search.VCenter(), 0);
        bar.Add(controls.VCenter(), 0, 1);
        bar.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < (English ? 710 : 620);
            Grid.SetRow(controls, narrow ? 1 : 0);
            Grid.SetColumn(controls, narrow ? 0 : 1);
            _search.Margin = narrow ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 12, 0);
        };

        _marketCount = U.Txt("", 13, bold: true, "B.Ink");
        var summary = U.G(null, "Auto,*");
        summary.Add(_marketCount, 0);
        _marketInfo.Margin = new Thickness(12, 0, 0, 0);
        summary.Add(_marketInfo.Wrap(), 0, 1);
        _marketHost.Children.Add(summary);
        _marketGrid.SizeChanged += delegate { FitMarketColumns(); };
        TipCL.Presentation.SimpleLayoutHost.BindGrid(_marketGrid, FitMarketColumns);
        return U.V(0, bar);
    }

    private void FitMarketColumns()
    {
#if NETFRAMEWORK
        double width = _marketGrid.ActualWidth;
#else
        double width = _marketGrid.Bounds.Width;
#endif
        int normal = width >= 930 ? 3 : width >= 615 ? 2 : 1;
        _marketGrid.Columns = TipCL.Presentation.SimpleLayoutHost.Columns(_marketGrid, normal);
    }

    private void RenderTags(List<Listing> all, List<Listing> matches)
    {
        // Categories are descriptive only. The counters reflect the search and
        // compatibility filters; a zero-count category can still be cleared.
        var comparer = StringComparer.OrdinalIgnoreCase;
        var tags = all.SelectMany(r => r.Tags).GroupBy(t => t, comparer)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => g.Key).Take(10).ToList();
        if (_tag.Length > 0)
        {
            var selected = tags.FirstOrDefault(t => comparer.Equals(t, _tag));
            if (selected == null)
            {
                selected = all.SelectMany(r => r.Tags).FirstOrDefault(t => comparer.Equals(t, _tag));
                // A refresh may push a still-valid category out of the ten popular chips.
                if (selected != null) tags[tags.Count - 1] = selected;
            }
            _tag = selected ?? "";
        }
        _tagBar.Children.Clear();
        foreach (var key in new[] { "" }.Concat(tags))
        {
            int count = key.Length == 0 ? matches.Count : matches.Count(r => r.Tags.Contains(key, comparer));
            string label = key.Length == 0 ? Tr("全部") : key;
            var button = U.Btn(label + "  " + count, _tag == key ? BtnKind.Primary : BtnKind.Chip);
            button.Margin = new Thickness(0, 0, 6, 4);
            button.Click += delegate
            {
                _tag = key;
                RenderMarket();
                FocusWhenVisible(_tagBar.Children.OfType<Button>().First(b => b.Tag as string == _tag));
            };
            button.Tag = key;
            _tagBar.Children.Add(button);
        }
    }

    private void RenderMarket()
    {
        var focused = _marketGrid.Children.OfType<Grid>().FirstOrDefault(g => g.IsKeyboardFocusWithin);
        bool onInstall = focused?.Children.OfType<Button>().Any(b => b.Tag == null && b.IsKeyboardFocusWithin) == true;
        _marketGrid.Children.Clear();
#if NETFRAMEWORK
        foreach (var bars in _bars.Values) bars.RemoveAll(b => b.Tag as string == "market");
#endif
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            I18nCore.Tr("官方", "zh_CN"), I18nCore.Tr("官方扩展", "zh_CN"), I18nCore.Tr("第三方扩展", "zh_CN"),
            I18nCore.Tr("官方", "en"), I18nCore.Tr("官方扩展", "en"), I18nCore.Tr("第三方扩展", "en"), Tr("全部")
        };
        var all = OfficialMarket.Listings.Select(p => new Listing(InstalledStore.Status(p.Id)))
            .Concat(_market.Select(m => new Listing(m, reserved))).ToList();
        var query = (_search.Text ?? "").Trim();
        var matches = all.Where(r => (_compatibleOnly.IsChecked != true || r.Compatible) && r.Matches(query)).ToList();
        RenderTags(all, matches);
        var plan = MarketBrowsePlan.Current(_marketComposition);
        var rows = matches.Where(r => _tag.Length == 0 || r.Tags.Contains(_tag, StringComparer.OrdinalIgnoreCase))
            .OrderByDescending(x => _marketOrder.SelectedIndex switch
            {
                0 => plan.CardRank(x.Community?.Updatable ?? x.PackStatus.UpgradeAvailable,
                    x.Installed, x.Community?.Runtime == "declarative"),
                2 => x.Installed ? 1 : 0,
                _ => 0
            })
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Id, StringComparer.Ordinal).ToList();

        _marketCount.Text = string.Format(Tr("{0} 个扩展"), rows.Count);
        if (_marketHost.Children.Count > 1) _marketHost.Children.RemoveAt(1);
        if (rows.Count > 0)
        {
            foreach (var row in rows) _marketGrid.Children.Add(MarketCard(row));
            _marketHost.Children.Add(_marketGrid);
        }
        else
        {
            _marketHost.Children.Add(U.Empty("⌕", !_marketLoaded ? Tr("正在读取市场……") :
                all.Count == 0 ? Tr("市场里还没有扩展") : Tr("没有找到匹配的扩展")));
        }

        // Rebind after installation, catalog updates or a removed index. Never
        // leave an install button pointing at a stale community market entry.
        if (_tab == Tab.Market && ReferenceEquals(_body.Content, _marketDetail))
        {
            var current = rows.FirstOrDefault(r => r.Id == (_marketDetail.Tag as string));
            if (current == null) ReturnToMarket();
            else ShowMarketDetail(current, preserveSection: true);
        }
        else if (focused?.Tag is string id) FocusMarketCard(id, onInstall);
    }

    private static string SingleLine(string text) =>
        text.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

    // A local text mark is available offline, has no tracking URL and never
    // takes its color from untrusted catalog data.
    private static Border MarketAvatar(Listing row, int diameter)
    {
        string name = row.Name.Trim();
        string letter = StringInfo.GetNextTextElement(name.Length == 0 ? row.Id : name).ToUpperInvariant();
        var glyph = U.Txt(letter, diameter > 50 ? 27 : 20, bold: true, "B.AccentText").Center().VCenter();
        var avatar = U.Pane(glyph, "B.AccentSoft", padding: 0);
        avatar.Width = avatar.Height = diameter;
        avatar.CornerRadius = new CornerRadius(diameter / 2.0);
        avatar.Margin = new Thickness(0, 0, 12, 0);
        avatar.VerticalAlignment = VerticalAlignment.Top;
        return avatar;
    }

    private static Grid MarketIdentity(Listing row, bool detail)
    {
        var name = U.Txt(SingleLine(row.Name), detail ? 21 : 15, bold: true, "B.Ink");
        string author = SingleLine(row.Author);
        var byline = U.Small((author.Length > 0 ? author + "  ·  " : "") +
            (detail ? row.Id : "v" + row.Version));
        var grid = U.G(null, "Auto,*,Auto");
        grid.Add(MarketAvatar(row, detail ? 64 : 44), 0);
        grid.Add(U.V(4, detail ? name.Wrap() : name.Trim(), detail ? byline.Wrap() : byline.Trim()).VCenter(), 0, 1);
        if (row.Pack != null)
        {
            var badge = U.Tag(Tr("官方"), "B.AccentText", "B.AccentSoft");
            badge.Margin = new Thickness(8, 2, 0, 0);
            grid.Add(badge.VTop(), 0, 2);
        }
        return grid;
    }

    private Grid MarketCard(Listing row)
    {
        var description = U.Txt(SingleLine(row.Summary), 13, fg: "B.InkSoft").Wrap().Trim();
        description.LineHeight = 19;
        description.MaxHeight = 38;
#if !NETFRAMEWORK
        description.MaxLines = 2;
#endif
        description.Margin = new Thickness(0, 8, 0, 6);
        var data = U.G(null, "*,Auto");
        data.MinHeight = 28;
        var tags = string.Join("  ·  ", row.Tags.Take(2));
        var state = row.State;
        Button? install = null;
        if (_installingPacks.Contains(row.Id)) state = row.Installed ? Tr("正在更新…") : Tr("正在安装…");
        else if (row.Compatible && !row.Installed && (row.Pack == null || !row.PackStatus.RestartRequired))
        {
            if (row.Community != null)
            {
                if (row.Community.Downloads > 0)
                    tags += "  ·  " + row.Community.Downloads.ToString("N0") + Tr(" 下载");
                install = InstallButton(row.Community, fromCard: true);
            }
            else if (!PackAvailable(row.Pack!)) state = Tr("未就绪");
            else install = U.Btn(Tr("安装"), BtnKind.Primary, async delegate { await InstallMarketPackAsync(row); });
        }
        data.Add(U.Small(tags).Trim().VCenter(), 0);
        if (install == null)
        {
            var status = U.Txt(state, 12, fg: row.Installed || !row.Compatible ? "B.AccentText" : "B.InkMuted");
            if (row.Pack != null && !row.Installed && !PackAvailable(row.Pack))
                status.Tip(Tr("此构建没有匹配的官方扩展包。"));
            status.Margin = new Thickness(8, 0, 0, 0);
            data.Add(status.VCenter(), 0, 1);
        }
        else data.Margin = new Thickness(0, 0, 78, 0);

        var body = U.G("Auto,*,Auto,Auto");
        var identity = MarketIdentity(row, detail: false);
        body.Add(identity, 0);
        body.Add(description.VTop(), 1);
        body.Add(data, 2);
#if NETFRAMEWORK
        if (row.Community != null) body.Add(MarketProgress(row.Id), 3);
#endif
        // Siblings, not nested buttons. The large hit target still opens details;
        // Tab moves to the independent action in its reserved footer space.
        var slot = new Grid { Tag = row.Id, Margin = new Thickness(5) };
        var card = U.Btn(row.Name, BtnKind.Normal, delegate { ShowMarketDetail(row); });
        card.Tag = row.Id;
        card.HorizontalAlignment = card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.VerticalAlignment = card.VerticalContentAlignment = VerticalAlignment.Stretch;
        card.MinHeight = 150;
        card.Padding = new Thickness(16, 14, 16, 10);
        card.Content = body;
        slot.Children.Add(card);
        if (install != null)
        {
            AutomationProperties.SetName(install, Tr("安装") + " · " + SingleLine(row.Name));
            install.HorizontalAlignment = HorizontalAlignment.Right;
            install.VerticalAlignment = VerticalAlignment.Bottom;
            install.Padding = new Thickness(12, 4, 12, 4);
            install.MinWidth = 62;
            install.Margin = new Thickness(0, 0, 15, 10);
            slot.Children.Add(install);
        }
        TipCL.Presentation.SimpleLayoutHost.Bind(slot, "market.result", identity, description, card, data);
        return slot;
    }

    private void ShowMarketDetail(Listing row, bool preserveSection = false)
    {
        bool focus = !preserveSection || _marketDetail.IsKeyboardFocusWithin;
        if (!preserveSection) _marketSection = null;
        var back = U.Btn(Tr("返回"), BtnKind.Chip, delegate { ReturnToMarket(); });
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.VerticalAlignment = VerticalAlignment.Top;
        back.Margin = new Thickness(0, 0, 12, 0);
        var header = U.G(null, "Auto,*");
        header.Add(back, 0);
        var identity = MarketIdentity(row, detail: true);
        header.Add(identity, 0, 1);
        var content = U.V(14);
        if (!string.IsNullOrWhiteSpace(row.Summary)) content.Children.Add(U.Txt(row.Summary).Wrap());
        if (row.Pack != null) FillPackDetail(content, row);
        else FillCommunityDetail(content, row);

        var scroll = new ScrollViewer
        {
            Content = content,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var panel = U.G("Auto,*");
        panel.Margin = new Thickness(18, 4, 18, 16);
        header.Margin = new Thickness(0, 0, 0, 12);
        panel.Add(header, 0);
        panel.Add(scroll, 1);
        TipCL.Presentation.SimpleLayoutHost.Bind(panel, "market.detail", identity, content);
        panel.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            ReturnToMarket();
        };
        _marketDetail.Content = panel;
        _marketDetail.Tag = row.Id;
        _body.Content = _marketDetail;
        if (focus) FocusWhenVisible(back);
    }

    private static void FocusWhenVisible(Button button)
    {
#if NETFRAMEWORK
        button.Dispatcher.BeginInvoke(new Action(() => button.Focus()));
#else
        Dispatcher.UIThread.Post(() => button.Focus(), DispatcherPriority.Loaded);
#endif
    }

    private void ReturnToMarket()
    {
        var id = _marketDetail.Tag as string;
        if (_tab == Tab.Installed) { ReturnToInstalled(id); return; }
        _body.Content = _marketView;
        _marketDetail.Content = null;
        FocusMarketCard(id, false);
    }

    private void FocusMarketCard(string? id, bool install)
    {
        var slot = _marketGrid.Children.OfType<Grid>().FirstOrDefault(g => g.Tag as string == id);
        var buttons = slot?.Children.OfType<Button>().Where(b => b.IsEnabled);
        var target = install ? buttons?.LastOrDefault() : buttons?.FirstOrDefault();
        if (target != null) FocusWhenVisible(target);
        else _search.Focus();
    }

    private static void AddAction(WrapPanel actions, Button button)
    {
        button.Margin = new Thickness(0, 0, 8, 6);
        actions.Children.Add(button);
    }

    private static Border MarketFacts(Listing row)
    {
        string engine = row.Pack?.Engine ?? row.Community!.Engine;
        var facts = new UniformGrid { Columns = 4 };
        void Field(string name, string value)
        {
            var cell = U.V(5, U.Small(name).Wrap(), U.Txt(value, 13, bold: true, "B.Ink").Wrap());
            cell.Margin = new Thickness(10, 8, 10, 8);
            facts.Children.Add(cell);
        }
        Field(Tr("版本"), "v" + row.Version);
        Field(Tr("适用 TipCL"), string.IsNullOrWhiteSpace(engine) ? Tr("未注明") : engine);
        Field(Tr("运行环境"), row.Pack != null ? string.Join(" / ", row.Pack.Platforms) :
            row.Community!.Runtime switch { "declarative" => Tr("声明式"), "dotnet" => ".NET", "node" => "Node.js", _ => Tr("未注明") });
        Field(Tr("状态"), row.Pack != null && row.Installed && row.PackStatus.RestartRequired && row.Compatible
            ? PackState(row.PackStatus) + "  ·  " + Tr("重启后生效") : row.State);
        facts.SizeChanged += (_, e) =>
            facts.Columns = e.NewSize.Width < 320 ? 1 : e.NewSize.Width < 720 ? 2 : 4;
        return U.Pane(facts, "B.Paper2", padding: 5);
    }

    private Panel MarketSections(params (string Key, Panel? Body)[] sections)
    {
        var strip = new WrapPanel();
        var content = new ContentControl { Focusable = false };
        var choices = new List<(string Key, Button Selector, Panel Body)>();
        void Select(string key)
        {
            _marketSection = key;
            foreach (var (id, selector, body) in choices)
            {
                bool isSelected = id == key;
                if (isSelected) content.Content = body;
                selector.BorderThickness = new Thickness(0, 0, 0, isSelected ? 2 : 0);
                selector.Dyn(Button.BorderBrushProperty, isSelected ? "B.Accent" : "B.Line");
                selector.Content = U.Txt((string)selector.Tag!, 13, isSelected, isSelected ? "B.AccentText" : "B.InkSoft");
            }
        }
        foreach (var (key, body) in sections)
        {
            if (body == null || body.Children.Count == 0) continue;
            var title = Tr(key);
            var button = U.Btn(title, BtnKind.Ghost, delegate { Select(key); });
            button.Tag = title;
            button.Padding = new Thickness(10, 7, 10, 7);
            button.Margin = new Thickness(0, 0, 5, 0);
            strip.Children.Add(button);
            choices.Add((key, button, body));
        }
        if (choices.Count == 0) return U.V(0);
        Select(choices.FirstOrDefault(choice => choice.Key == _marketSection).Key ?? choices[0].Key);
        return U.V(8, strip, U.Card(content, 16));
    }

    // The index ordinal distinguishes multiple URLs on one host without disclosing
    // credentials, paths, query strings, local filenames or transport exceptions.
    internal static string FailedSource(string source, IList<string> indexes)
    {
        int ordinal = indexes.IndexOf(source);
        return (ordinal >= 0 ? "#" + (ordinal + 1) + " " : "") + SourceName(source);
    }

    private static string FailedSources(List<string> sources) => sources.Count == 0 ? "" :
        string.Format(Tr("{0} 个市场地址读取失败"), sources.Count) + " · " + string.Join(" · ", sources);

    private static string CommunitySource(MarketItem m) => SourceName(m.Market);

    private static string SourceName(string source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var url) &&
        (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            ? url.Authority : Tr("本地索引");

    private void FillCommunityDetail(Panel body, Listing row)
    {
        var m = row.Community!;
        var source = CommunitySource(m);
        var actions = new WrapPanel();
        var install = InstallButton(m);
        install.IsEnabled &= row.Compatible;
        AddAction(actions, install);
        AddExternalLink(actions, Tr("扩展主页"), m.Homepage);
        body.Children.Add(actions);
#if NETFRAMEWORK
        body.Children.Add(MarketProgress(m.Id, detail: true));
#endif
        body.Children.Add(MarketFacts(row));
        var overview = U.V(10);
        foreach (var text in new[] { m.Description, m.LongDescription }
            .Where(s => !string.IsNullOrWhiteSpace(s) && s != row.Summary).Distinct())
            overview.Children.Add(U.Txt(text).Wrap());
        var meta = new List<string> { Tr("来源") + ": " + source, m.Verified ? Tr("市场标注已审核") : Tr("未审核") };
        if (m.Size > 0) meta.Add(Fmt.Size(m.Size));
        if (m.Downloads > 0) meta.Add(m.Downloads.ToString("N0") + Tr(" 下载"));
        overview.Children.Add(U.Muted(string.Join("  ·  ", meta)).Wrap());
        var images = new WrapPanel();
        foreach (string image in m.Screenshots.Take(8))
            AddExternalLink(images, Tr("截图") + " " + (images.Children.Count + 1), image);
        if (images.Children.Count > 0) overview.Children.Add(images);

        // The index only previews the requested permissions. Installation still
        // checks the actual manifest, dependencies and effective privileges.
        var permissions = U.V(10);
#if NETFRAMEWORK
        permissions.Children.Add(PluginPerms.List(PluginPerms.Effective(m.Permissions, m.Runtime)));
#else
        permissions.Children.Add(PluginPermsView.List(EffectivePermissionsOf(m.Permissions, m.Runtime, m.Verified)));
#endif
        body.Children.Add(MarketSections(
            ("介绍", overview),
            ("需要的权限", permissions),
            ("更新日志", string.IsNullOrWhiteSpace(m.Changelog) ? null : U.V(8, U.Txt(m.Changelog).Wrap()))));
    }

    // Do not fetch a third-party icon, screenshot or README on view. Only an
    // explicit browser action can open an HTTPS link supplied by an index.
    private static void AddExternalLink(WrapPanel actions, string caption, string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.UserInfo.Length != 0 || url.IsLoopback || url.IsUnc || !url.IsDefaultPort) return;
        AddAction(actions, U.Btn(caption + " ↗", BtnKind.Chip, delegate
        {
#if NETFRAMEWORK
            U.OpenUrl(url.AbsoluteUri);
#else
            OpenUrl(url.AbsoluteUri);
#endif
        }));
    }
#if NETFRAMEWORK
    private ProgressBar MarketProgress(string id, bool detail = false)
    {
        var bar = Ui.Prog();
        bar.Height = 4;
        bar.Tag = "market";
        bar.Visibility = Visibility.Collapsed;
        Track(id, bar);
        if (detail) bar.Unloaded += delegate
        {
            if (_bars.TryGetValue(id, out var bars)) bars.Remove(bar);
        };
        return bar;
    }
#endif
}
