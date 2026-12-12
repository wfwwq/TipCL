using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TipCL.Services;
using U = TipCL.Services.Ui;
#else
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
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
        public string Id => Pack?.Id ?? Community!.Id;
        public string Name => Pack != null ? (English ? Pack.NameEn : Pack.Name) : Community!.DisplayName;
        public string Version => Pack?.Version ?? Community!.Version;
        public string Description => Pack != null ? (English ? Pack.DescriptionEn : Pack.Description) : Community!.Description;
        public string Summary => !string.IsNullOrWhiteSpace(Community?.Summary) ? Community!.Summary : Description;
        public Listing(ExtensionPack pack) => Pack = pack;
        public Listing(MarketItem plugin) => Community = plugin;
    }

    private static bool IsOfficialId(string id) => ExtensionPacks.Market.Listings.Any(
        p => string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase));

    private readonly ContentControl _marketDetail = new ContentControl { Focusable = false };

    private Panel MarketToolbar(Button sources)
    {
        var bar = U.G(null, "*,Auto");
        _search.Margin = new Thickness(0, 0, 8, 0);
        bar.Add(_search, 0);
        bar.Add(sources.VCenter(), 0, 1);
        return U.V(0, bar, _marketInfo.Wrap());
    }

    private void RenderTags()
    {
        _tagBar.Children.Clear();
        // Tags are community keywords, not trusted provenance filters.
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            I18nCore.Tr("官方", "zh_CN"), I18nCore.Tr("官方扩展", "zh_CN"), I18nCore.Tr("第三方扩展", "zh_CN"),
            I18nCore.Tr("官方", "en"), I18nCore.Tr("官方扩展", "en"), I18nCore.Tr("第三方扩展", "en"), Tr("全部")
        };
        var tags = _market.SelectMany(m => m.Tags)
            .Where(t => t.Length is > 0 and <= 24 && t.Trim() == t && !t.Any(char.IsControl) && !reserved.Contains(t))
            .GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => g.Key).Take(12).ToList();
        if (!tags.Contains(_tag)) _tag = "";
        if (tags.Count == 0) return;
        foreach (var key in new[] { "" }.Concat(tags))
        {
            var b = U.Btn(key.Length == 0 ? Tr("全部") : key, _tag == key ? BtnKind.Primary : BtnKind.Chip);
            b.Margin = new Thickness(0, 0, 6, 4);
            b.Click += delegate
            {
                _tag = key;
                RenderTags();
                RenderMarket();
            };
            _tagBar.Children.Add(b);
        }
    }

    private void RenderMarket()
    {
        _marketHost.Children.Clear();
#if NETFRAMEWORK
        foreach (var bars in _bars.Values) bars.RemoveAll(b => b.Tag as string == "market");
#endif
        var query = (_search.Text ?? "").Trim();
        var rows = ExtensionPacks.Market.Search(query).Where(_ => _tag.Length == 0).Select(p => new Listing(p))
            .Concat(_market.Where(m => (_tag.Length == 0 || m.Tags.Contains(_tag)) &&
                (query.Length == 0 || new[] { m.DisplayName, m.Id, m.Author, m.Description, m.Summary }
                    .Any(s => s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))).Select(m => new Listing(m)))
            .OrderByDescending(x => x.Community?.Updatable == true)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.Id, StringComparer.Ordinal).ToList();
        foreach (var row in rows) _marketHost.Children.Add(MarketCard(row));
        if (rows.Count == 0)
            _marketHost.Children.Add(U.Empty("⌕", !_marketLoaded ? Tr("正在读取市场……") :
                query.Length == 0 && _tag.Length == 0 ? Tr("市场里还没有扩展") : Tr("没有找到匹配的扩展")));

        // Rebind after installation, catalog updates or a removed index. Never
        // leave an install button pointing at a stale community market entry.
        if (ReferenceEquals(_body.Content, _marketDetail))
        {
            var current = rows.FirstOrDefault(r => r.Id == (_marketDetail.Tag as string));
            if (current == null) ReturnToMarket();
            else ShowMarketDetail(current, focus: _marketDetail.IsKeyboardFocusWithin);
        }
    }

    private static string SingleLine(string text) =>
        text.Trim().Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');

    private static Grid MarketTitle(Listing row, bool detail)
    {
        var title = U.Txt(detail ? row.Name : SingleLine(row.Name), detail ? 19 : 14, bold: true);
        var grid = U.G(null, "*,Auto");
        grid.Add(detail ? title.Wrap() : title.Trim(), 0);
        if (row.Pack != null)
        {
            var badge = U.Tag(Tr("官方"), "B.AccentText", "B.AccentSoft");
            badge.Margin = new Thickness(8, 0, 0, 0);
            grid.Add(badge, 0, 1);
        }
        return grid;
    }

    private Button MarketCard(Listing row)
    {
        var meta = new List<string> { "v" + row.Version };
        if (row.Pack != null)
        {
            var status = ExtensionPacks.Store.Status(row.Id);
            if (status.Installed) meta.Add(PackState(status));
            if (status.RestartRequired) meta.Add(Tr("重启后生效"));
        }
        else
        {
            var plugin = row.Community!;
            if (!plugin.Compatible) meta.Add(Tr("不兼容"));
            else if (plugin.Updatable) meta.Add(Tr("有更新"));
            else if (plugin.Installed) meta.Add(Tr("已安装"));
            if (plugin.Author.Length > 0) meta.Add(SingleLine(plugin.Author));
        }
        var body = U.V(4, MarketTitle(row, false),
            row.Summary.Length == 0 ? null : U.Muted(SingleLine(row.Summary)).Trim(),
            U.Small(string.Join("  ·  ", meta)).Trim());
#if NETFRAMEWORK
        if (row.Community != null) body.Children.Add(MarketProgress(row.Id));
#endif
        // A single native button covers the entire card (pointer, Enter, Space).
        // Installation is a separate, explicit action inside the detail page.
        var card = U.Btn(row.Name, BtnKind.Normal, delegate { ShowMarketDetail(row); });
        card.Tag = row.Id;
        card.HorizontalAlignment = card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.Padding = new Thickness(15, 11, 15, 11);
        card.Content = body;
        return card;
    }

    private void ShowMarketDetail(Listing row, bool focus = true)
    {
        var back = U.Btn(Tr("返回"), BtnKind.Chip, delegate { ReturnToMarket(); });
        back.HorizontalAlignment = HorizontalAlignment.Left;
        back.Margin = new Thickness(0, 0, 0, 12);
        var content = U.V(12, MarketTitle(row, true));
        if (row.Pack != null) FillPackDetail(content, row.Pack);
        else FillCommunityDetail(content, row.Community!);

        var scroll = new ScrollViewer
        {
            Content = U.Card(content, 18),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var panel = U.G("Auto,*");
        panel.Margin = new Thickness(18, 4, 18, 16);
        panel.Add(back, 0);
        panel.Add(scroll, 1);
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
        _body.Content = _marketView;
        _marketDetail.Content = null;
        var card = _marketHost.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == id);
        if (card != null) FocusWhenVisible(card);
        else _search.Focus();
    }

    private static void AddAction(WrapPanel actions, Button button)
    {
        button.Margin = new Thickness(0, 0, 8, 6);
        actions.Children.Add(button);
    }

    private void FillCommunityDetail(Panel body, MarketItem m)
    {
        var meta = new List<string> { "v" + m.Version, m.Id };
        if (m.Author.Length != 0) meta.Add(Tr("作者") + ": " + m.Author);
        if (m.Size > 0) meta.Add(Fmt.Size(m.Size));
        if (m.Downloads > 0) meta.Add(m.Downloads.ToString("N0") + Tr(" 下载"));
        body.Children.Add(U.Small(string.Join("  ·  ", meta)).Wrap());
        var source = Uri.TryCreate(m.Market, UriKind.Absolute, out var url) &&
            (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            ? url.Authority : Tr("本地索引");
        body.Children.Add(U.Small(Tr("来源") + ": " + source + "  ·  " +
            (m.Verified ? Tr("市场标注已审核") : Tr("未审核"))).Wrap());
        var runtime = m.Runtime == "dotnet" ? ".NET" : "Node.js";
        var engine = string.IsNullOrWhiteSpace(m.Engine) ? Tr("未注明") : m.Engine;
        bool supported = m.Compatible;
#if !NETFRAMEWORK
        supported &= m.Runtime != "dotnet";
#endif
        body.Children.Add(U.Small("TipCL " + engine + "  ·  " + runtime +
            (supported ? "" : "  ·  " + Tr("不兼容"))).Wrap());

        var actions = new WrapPanel();
        var install = InstallButton(m);
        install.IsEnabled &= supported;
        AddAction(actions, install);
        AddExternalLink(actions, Tr("扩展主页"), m.Homepage);
        body.Children.Add(actions);
#if NETFRAMEWORK
        body.Children.Add(MarketProgress(m.Id, detail: true));
#endif
        foreach (var text in new[] { m.Summary, m.Description, m.LongDescription }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct())
            body.Children.Add(U.Txt(text).Wrap());
        body.Children.Add(U.H3(Tr("需要的权限")));
#if NETFRAMEWORK
        body.Children.Add(PluginPerms.List(PluginPerms.Effective(m.Permissions, m.Runtime)));
#else
        body.Children.Add(PluginPermsView.List(EffectivePermissionsOf(m.Permissions, m.Runtime, m.Verified)));
#endif
        if (m.Changelog.Length > 0)
        {
            body.Children.Add(U.H3(Tr("更新日志")));
            body.Children.Add(U.Muted(m.Changelog).Wrap());
        }
        var images = new WrapPanel();
        foreach (string image in m.Screenshots.Take(8))
            AddExternalLink(images, Tr("截图") + " " + (images.Children.Count + 1), image);
        if (images.Children.Count > 0) body.Children.Add(images);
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
