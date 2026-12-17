using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Pages.Layout;
using TipCL.Services;
using U = TipCL.Services.Ui;
namespace TipCL.Pages.Plugins;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using TipCL.App.Common;
using PluginRuntime = TipCL.App.Common.Plugins.PluginRuntime;
using TipCL.App.Controls;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using U = TipCL.App.Ui.Ui;
namespace TipCL.App.Pages.Plugins;
#endif

public sealed partial class PluginsPage
{
    private TextBox? _installedQuery;
#if NETFRAMEWORK
    private ExtensionPackStore InstalledStore => ExtensionPacks.Store;
    private ExtensionMarket OfficialMarket => ExtensionPacks.Market;
#else
    private Control? _legacyNotice;
#endif
    private List<ExtensionPackStatus> _installedPacks = new List<ExtensionPackStatus>();
    private int _installedColumns = 3;

    private Panel InstalledContent()
    {
        _installedQuery = U.Input(Tr("搜索已安装扩展"));
        AutomationProperties.SetName(_installedQuery, Tr("搜索已安装扩展"));
        _installedQuery.Margin = new Thickness(20, 5, 20, 4);
        _installedQuery.TextChanged += delegate { DrawInstalled(); };
        _installedHost.SizeChanged += delegate { FitInstalledColumns(); };
        TipCL.Presentation.SimpleLayoutHost.BindGrid(_installedHost, FitInstalledColumns);
#if NETFRAMEWORK
        return U.V(4, _installedQuery, _installedHost);
#else
        _legacyNotice = RuntimeNotice();
        return U.V(4, _installedQuery, _installedHost, _legacyNotice);
#endif
    }

    private void FitInstalledColumns()
    {
#if NETFRAMEWORK
        double width = _installedHost.ActualWidth;
#else
        double width = _installedHost.Bounds.Width;
#endif
        int normal = Math.Min(_installedColumns, Math.Max(1, (int)(width / 310)));
        _installedHost.Columns = TipCL.Presentation.SimpleLayoutHost.Columns(_installedHost, normal);
    }

    // Names, publisher labels and the third-party "system" permission never
    // establish identity. Only the host store owns the reserved package IDs.
    internal static List<PluginInfo> LegacyRows(IEnumerable<PluginInfo> records) =>
        records.Where(p => PluginManifest.IsValidId(p.Id) && !IsOfficialId(p.Id))
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

    internal static bool ShowInstalledPack(ExtensionPackStatus status) => status.Installed || status.Active || status.RestartRequired;

    private void RenderInstalled()
    {
        // Read local state once, not once per search keystroke. A connected
        // catalog, adjacent archive or retained preferences are not installs.
        var store = InstalledStore;
        _installedPacks = store.Catalog.Select(pack => store.Status(pack.Id))
            .Where(ShowInstalledPack).ToList();
        DrawInstalled();
    }

    private void DrawInstalled()
    {
        _installedHost.Children.Clear();
#if !NETFRAMEWORK
        if (_legacyNotice != null) _legacyNotice.IsVisible = _installed.Count != 0;
#else
        foreach (var bars in _bars.Values) bars.RemoveAll(b => b.Tag as string == "installed");
#endif
        string query = (_installedQuery?.Text ?? "").Trim();
        bool Match(params string[] terms) => query.Length == 0 ||
            terms.Any(s => s.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        var rows = new List<(string Name, string Id, Func<Border> Card)>();
        foreach (var status in _installedPacks)
        {
            var pack = status.Manifest;
            var name = English ? pack.NameEn : pack.Name;
            if (!Match(pack.Name, pack.NameEn, pack.Id, PackState(status),
                TrustedInstalled(status) ? Tr("系统扩展") + " " + Tr("官方扩展") + " " + ExtensionPacks.Market.Publisher : "")) continue;
            rows.Add((name, pack.Id, () => InstalledPackCard(status)));
        }
        foreach (var p in _installed)
        {
            if (!Match(p.DisplayName, p.Author, p.Id, p.Runtime, Tr("第三方扩展"))) continue;
            rows.Add((p.DisplayName, p.Id, () => InstalledCard(p)));
        }

        _installedColumns = rows.Count == 0 ? 1 : SplitRatioStore.PageColumns("plugins", 3, 1, 6);
        FitInstalledColumns();
        if (rows.Count == 0)
        {
            _installedHost.Children.Add(query.Length == 0
                ? U.Empty("◇", Tr("还没有安装扩展"), Tr("去扩展市场看看，或者把扩展 zip 拖进这个页面。"))
                : U.Empty("⌕", Tr("没有匹配的已安装扩展")));
            return;
        }

        foreach (var row in rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(r => r.Id, StringComparer.Ordinal))
        {
            var card = row.Card();
            card.Tag = row.Id;
            _installedHost.Children.Add(card);
        }
#if NETFRAMEWORK
        string key = string.Join("\n", rows.Select(r => r.Id));
        if (Motion.Enabled && key != _lastInstalledKey) Motion.Stagger(_installedHost, 22, 180, 8);
        _lastInstalledKey = key;
#endif
    }

    private static bool TrustedInstalled(ExtensionPackStatus status) =>
        status.Installed && status.Problem.Length == 0 && !status.UpgradeAvailable &&
        status.Manifest.Sha256.Length == 64 && status.InstalledVersion == status.Manifest.Version;

    private Border InstalledPackCard(ExtensionPackStatus status)
    {
        var row = new Listing(status);
        var body = U.V(10);
        if (TrustedInstalled(status))
        {
            var identity = MarketIdentity(row, detail: false);
            TipCL.Presentation.SimpleLayoutHost.Bind(identity, "market.identity");
            body.Children.Add(identity);
        }
        else
        {
            // Never present an unknown archive as a verified current version.
            body.Children.Add(U.Txt(row.Name, 15, bold: true).Wrap());
            body.Children.Add(U.Small(row.Id + (status.UpgradeAvailable ? "  ·  v" + status.InstalledVersion : "")).Wrap());
        }

        if (status.Installed)
        {
            var state = new WrapPanel();
            state.Children.Add(U.Tag(PackState(status)));
            if (status.RestartRequired)
            {
                var pending = U.Tag(Tr("需重启"), "B.Warn", "B.WarnSoft");
                pending.Margin = new Thickness(6, 0, 0, 0);
                state.Children.Add(pending);
            }
            body.Children.Add(state);

            var actions = new WrapPanel();
            bool busy = _installingPacks.Contains(row.Id);
            string label = busy ? Tr("正在更新…") : status.UpgradeAvailable ? UpdateLabel(row.Pack!) :
                status.Problem.Length > 0 ? Tr("修复") : Tr("管理");
            var manage = U.Btn(label, BtnKind.Chip, async delegate
            {
                if (status.UpgradeAvailable) await InstallMarketPackAsync(row);
                else ShowMarketDetail(row);
            });
            manage.IsEnabled = !busy;
            AutomationProperties.SetName(manage, label + " · " + row.Name);
            AddAction(actions, manage);
            if (!busy && (status.Enabled || TrustedInstalled(status)))
            {
                var toggle = U.Btn(status.Enabled ? Tr("禁用") : Tr("启用"), BtnKind.Soft);
                toggle.Click += async delegate
                {
                    if (!toggle.IsEnabled) return;
                    toggle.IsEnabled = false;
                    try { await ChangePackAsync(() => InstalledStore.SetEnabled(row.Id, !status.Enabled)); }
                    finally { toggle.IsEnabled = true; }
                };
                AddAction(actions, toggle);
            }
            if (status.Enabled && status.Active && !status.RestartRequired && TrustedInstalled(status))
                AddReloadControl(actions, row.Id, row.Name);
            body.Children.Add(actions);
            TipCL.Presentation.SimpleLayoutHost.Bind(actions, "market.installed", state);
        }
        else body.Children.Add(U.Txt(Tr("已移除，重启后生效"), 13, fg: "B.Warn").Wrap());

        var card = U.Card(body, 16);
        card.Margin = new Thickness(7);
        card.VerticalAlignment = VerticalAlignment.Top;
        TipCL.Presentation.SimpleLayoutHost.Bind(card, "extensions.card");
        return card;
    }

    private static string CapabilityLabel(string key) => key switch
    {
        "slot.launch.news" => Tr("启动页资讯"),
        "slot.download.sources" => Tr("下载页来源"),
        "service.download.search" => Tr("内容搜索与结果合并"),
        "service.first.run" => Tr("启动向导"),
        "service.game.location" => Tr("游戏目录"),
        "service.appearance" => Tr("界面外观"),
        "service.language" => Tr("语言"),
        "service.update.notice" => Tr("启动更新提醒"),
        "service.settings.search" => Tr("搜索设置"),
        "service.catalog.manage" => Tr("已装内容管理"),
        "service.mods.global" => Tr("全局模组"),
        "service.market.browse" => Tr("扩展市场排序"),
        "service.catalog.favorites" => Tr("目录收藏"),
        "service.catalog.files" => Tr("目录版本选择"),
        ModpackExportPolicy.Capability => Tr("导出整合包"),
        "service.catalog.export" => Tr("内容导出"),
        "service.download.transfer" => Tr("下载并发与分段"),
        "service.download.versions" => Tr("原版版本筛选"),
        "service.install.assets" => Tr("原版资源下载顺序"),
        "service.install.loader" => Tr("加载器版本筛选与推荐"),
        "service.news" => Tr("新闻加载方式"),
        "service.instances" => Tr("实例和版本筛选"),
        "service.saves" => Tr("存档与备份列表"),
        "service.launch.account" => Tr("启动账号选择"),
        "service.java.runtime" => Tr("Java 自动选择"),
        "service.crash.diagnosis" => Tr("崩溃诊断"),
        "service.playtime" => Tr("时长显示格式"),
        "service.playtime.summary" => Tr("游戏时长统计"),
        "service.launch" => Tr("启动显示规则"),
        "service.launch.workflow" => Tr("游戏启动流程"),
        "service.saves.backup" => Tr("存档备份压缩"),
        "service.saves.restore" => Tr("存档恢复规则"),
        "service.instances.copy" => Tr("实例复制"),
        "service.instances.repair" => Tr("版本修复"),
        "service.saves.import" => Tr("存档导入"),
        "service.saves.copy" => Tr("存档复制"),
        "service.saves.remove" => Tr("存档删除保护"),
        "service.saves.export" => Tr("存档导出保护"),
        "service.saves.backup.remove" => Tr("备份删除保护"),
        "service.saves.datapack" => Tr("存档数据包安装"),
        "page.launch" => Tr("启动页"),
        "page.library" => Tr("实例库"),
        "page.download" => Tr("下载"),
        "page.instance" => Tr("实例详情"),
        "page.multiplayer" => Tr("联机"),
        "page.tasks" => Tr("任务"),
        "page.ai" => Tr("AI 助手"),
        _ => key
    };

    // Only actually registered, enabled and reviewed offers are actionable.
    // Selecting an offer never installs, grants, enables or launches anything.
    internal static WrapPanel? ProviderActions(PluginInfo plugin, CompositionHost host, Action redraw)
    {
        if (!plugin.Enabled || plugin.State != "running" || plugin.Error.Length > 0 ||
            !plugin.Granted.Any(ProviderManifest.IsCapability)) return null;
        var entries = host.Describe();
        var actions = new WrapPanel();
        var owner = ProviderManifest.ProviderId(plugin.Id);
        foreach (var entry in entries.Where(e => e.IsAdapter && e.Provider == owner && e.Version == plugin.Version &&
            plugin.Granted.Contains(e.Capability) && entries.Any(d => d.IsDefault && d.Capability == e.Capability)))
        {
            string label = (entry.Selected ? Tr("恢复默认") : Tr("选用")) + " · " + CapabilityLabel(entry.Capability);
            var button = U.Btn(label, entry.Selected ? BtnKind.Soft : BtnKind.Chip);
            button.IsEnabled = !host.SafeMode;
            AutomationProperties.SetAutomationId(button, "provider." + entry.Capability);
            AutomationProperties.SetName(button, label + " · " + plugin.DisplayName);
            button.Tip(entry.Capability + " · " + owner + "@" + entry.Version);
            button.Click += async delegate
            {
                try
                {
                    if (!host.Describe().Any(now => now.IsAdapter && now.Provider == owner &&
                        now.Version == entry.Version && now.Capability == entry.Capability && now.Selected == entry.Selected))
                        return;
                    host.Select(entry.Capability, entry.Selected ? null : owner + "@" + entry.Version);
                }
                catch (Exception ex) { await Dlg.Alert(Tr("无法切换此功能"), ex.Message); }
                finally { redraw(); }
            };
            AddAction(actions, button);
        }
        return actions.Children.Count == 0 ? null : actions;
    }

    private readonly HashSet<string> _reloading = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private void AddReloadControl(Panel container, string id, string name, bool official = true)
    {
        bool busy = _reloading.Contains(id);
        string waiting = official ? InstalledStore.BusyReason(id) : "";
        if (!busy && waiting.Length > 0)
        {
            container.Children.Add(U.Tag(Tr("使用中")).Tip(waiting));
            return;
        }
#if NETFRAMEWORK
        bool supported = official ? InstalledStore.CanRefresh(id) : PluginManager.Instance?.Providers.Bound(id) == true;
#else
        bool supported = official ? InstalledStore.CanRefresh(id) : PluginRuntime.CanReload(id);
#endif
        if (!busy && !supported)
        {
            var hint = official ? Tr("不支持热重载，更改需重启。") : Tr("当前扩展无法重载。请确认启用状态或重启启动器。");
            container.Children.Add(U.Tag(Tr("需重启")).Tip(hint));
            return;
        }
        var reload = U.Btn(busy ? Tr("处理中…") : Tr("重载"), BtnKind.Soft);
        reload.HorizontalAlignment = HorizontalAlignment.Left;
        reload.IsEnabled = !busy;
        AutomationProperties.SetName(reload, Tr("重载") + " · " + name);
        reload.Click += async delegate
        {
            if (!reload.IsEnabled || !_reloading.Add(id)) return;
            reload.IsEnabled = false;
            reload.Content = U.Txt(Tr("处理中…"));
            try
            {
                // Both operations revalidate their approval receipts and current
                // state. Never replace a native assembly or launch a new host here.
                if (official) InstalledStore.Refresh(id);
#if NETFRAMEWORK
                else PluginManager.Instance.ReloadView(id);
                PageBase.Toast(Tr("已重新加载"), name, ToastKind.Success);
#else
                else
                {
                    await PluginRuntime.ReloadReviewedAsync(id);
                    PluginUiRefresh();
                }
                ToastHost.Show(Tr("已重新加载"), name, ToastKind.Success);
#endif
            }
            catch (Exception ex) { await Dlg.Alert(Tr("重新加载失败"), ex.Message); }
            finally
            {
                _reloading.Remove(id);
                if (official) RefreshPackCards();
                else await LoadInstalledAsync();
            }
        };
        container.Children.Add(reload);
    }

    private void ReturnToInstalled(string? id)
    {
        _body.Content = _installedView;
        _marketDetail.Content = null;
        RenderInstalled();
        var card = _installedHost.Children.OfType<Border>().FirstOrDefault(c => c.Tag as string == id);
        if (card?.Child is Panel body)
        {
            var manage = body.Children.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<Button>()).FirstOrDefault();
            if (manage != null) { FocusWhenVisible(manage); return; }
        }
        _installedQuery?.Focus();
    }
}
