using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;
using U = TipCL.Services.Ui;
namespace TipCL.Pages.Plugins;
#else
using Avalonia;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
namespace TipCL.App.Pages.Plugins;
#endif

/// <summary>One official catalog and the same lifecycle on WPF and Avalonia.</summary>
public sealed partial class PluginsPage
{
#if NETFRAMEWORK
    private static bool English => I18n.Current == "en";
    private static string Tr(string key) => I18n.L(key);
#else
    private static bool English => I18nCore.CurrentLanguage() == "en";
    private static string Tr(string key) => I18nCore.Tr(key);
#endif

    private readonly HashSet<string> _installingPacks = new HashSet<string>();

    internal static string PackState(ExtensionPackStatus status) =>
        !status.Installed ? (status.RestartRequired ? Tr("已移除，重启后生效") : Tr("未安装")) :
        status.UpgradeAvailable ? Tr("有更新") : status.Problem.Length != 0 ? Tr("需要修复") :
        status.Enabled ? Tr("已启用") : Tr("已禁用");

    private static string PackGuide(string id) => id switch
    {
        ExtensionPacks.TimedWallpaper => Tr("在「设置 → 壁纸 → 分时壁纸」中设置昼夜时间，选择本地 PNG 或 JPEG，再点「应用并启用」。"),
        ExtensionPacks.InstanceIcons => Tr("在实例库打开实例右侧的「…」，选择「更换实例图标…」或「恢复默认图标」。"),
        ExtensionPacks.SimpleLayout => Tr("点击左上角 T 标志旁的「简洁」或「完整」切换布局。"),
        ExtensionPacks.Layout => Tr("在页面空白处右键打开布局编辑器，或从设置中管理布局方案。"),
        ExtensionPacks.Wallpaper => Tr("在壁纸设置中选择动态壁纸、场景和显示时段。"),
        ExtensionPacks.TimeMachine => Tr("从存档管理进入时光机，先预览变化，再选择要回到的时间点。"),
        ExtensionPacks.DevTools => Tr("从「扩展 → 更多 → 开发者」查看日志或连接开发目录。"),
        ExtensionPacks.Mcp => Tr("从设置中打开 MCP。只开启本次需要的连接，用完即可关闭。"),
        ExtensionPacks.PhoneSync => Tr("在手机同步设置中配对设备。开始同步前，请在手机上启动兼容的服务。"),
        _ => ""
    };

    private static string PackNotice(ExtensionPack pack) => ExtensionPacks.CanApplyLive(pack.Id)
        ? Tr("此扩展支持即时刷新，安装后默认关闭。")
        : Tr("使用同一版本发布的 .tipclx 文件。安装后默认关闭，启用或停用后请重启。卸载不会删除配置和存档。");

    private static bool PackAvailable(ExtensionPack pack) =>
        ExtensionPacks.Market.Available && pack.Compatible && pack.Sha256.Length == 64;

    private Task<bool> ConfirmPackageAction(string title, Panel body, string action, bool danger = false)
    {
#if NETFRAMEWORK
        return Dlg.Ask(title, body, action, danger: danger);
#else
        return Dlg.Ask(title, body, action, danger: danger, owner: TopLevel.GetTopLevel(this) as Window);
#endif
    }

    private async Task<bool> ConfirmCardDownloadAsync(MarketItem item)
    {
        var body = U.V(8,
            U.Txt(SingleLine(item.DisplayName), 15, bold: true).Wrap(),
            U.Small(item.Id + "  ·  v" + item.Version).Wrap(),
            U.Txt(Tr("来源") + ": " + CommunitySource(item)).Wrap());
        // This is only consent to download for review. The original installer
        // still checks the package, dependencies and effective permissions.
        return await ConfirmPackageAction(Tr("安装第三方扩展？"), body, Tr("下载扩展"))
            && _market.Contains(item);
    }

    private async Task InstallCardPackAsync(Listing row)
    {
        var pack = row.Pack!;
        var market = ExtensionPacks.Market;
        if (!PackAvailable(pack) || _installingPacks.Contains(pack.Id)) return;
        bool local = market.Connected || market.Adjacent(pack) != null;
        var download = local ? null : market.DownloadUri(pack);
        if (!local && download == null)
        {
            // Catalog-only builds need a user-selected matching source first.
            ShowMarketDetail(row);
            return;
        }

        string action = local ? Tr("安装") : Tr("下载并安装");
        var body = U.V(10, MarketIdentity(row, detail: true),
            U.Small("v" + pack.Version + "  ·  " + (download?.AbsoluteUri ?? pack.FileName)).Wrap(),
            U.Txt(PackNotice(pack)).Wrap());
        if (await ConfirmPackageAction(action, body, action) && !ExtensionPacks.Store.Status(pack.Id).Installed)
            await InstallMarketPackAsync(pack, remote: !local);
    }

    private void FillPackDetail(Panel body, Listing row)
    {
        var pack = row.Pack!;
        var market = ExtensionPacks.Market;
        var status = row.PackStatus;
        string name = row.Name;
        bool available = PackAvailable(pack);
        bool busy = _installingPacks.Contains(pack.Id);
        var actions = new WrapPanel();
        Uri? download = market.DownloadUri(pack);
        bool local = market.Connected || market.Adjacent(pack) != null;
        bool remote = !local && download != null;
        bool needsCatalog = !local && !remote && available;
        bool installing = !status.Installed ? !status.RestartRequired : status.UpgradeAvailable || status.Problem.Length > 0;
        if (installing)
        {
            var label = busy ? Tr("正在安装…") : remote ? Tr("下载并安装") : needsCatalog ? Tr("连接离线目录") :
                status.UpgradeAvailable ? Tr("更新") : status.Installed ? Tr("重新安装") : Tr("安装");
            var install = U.Btn(label, BtnKind.Primary, async delegate
            {
                if (needsCatalog) await ConnectCatalogAsync();
                else await InstallMarketPackAsync(pack, remote);
            });
            install.IsEnabled = available && !busy;
            AddAction(actions, install);
        }
        if (status.Installed && !busy)
        {
            if (status.Enabled || (available && status.Problem.Length == 0))
                AddAction(actions, U.Btn(status.Enabled ? Tr("禁用") : Tr("启用"), BtnKind.Soft, async delegate
                {
                    await ChangePackAsync(() => ExtensionPacks.Store.SetEnabled(pack.Id, !status.Enabled));
                }));
            if (status.Enabled && status.Active && !status.RestartRequired && TrustedInstalled(status))
                AddReloadControl(actions, pack.Id, name);
            AddAction(actions, U.Btn(Tr("卸载"), BtnKind.Normal, async delegate
            {
                if (await ConfirmPackageAction(string.Format(Tr("卸载「{0}」？"), name),
                    U.V(0, U.Txt(Tr("仅删除扩展包和缓存，保留设置与存档。")).Wrap()), Tr("卸载"), danger: true))
                    await ChangePackAsync(() => ExtensionPacks.Store.Uninstall(pack.Id));
            }));
        }
        body.Children.Add(actions);
        if (!available) body.Children.Add(U.Small(Tr("此构建没有匹配的官方扩展包。")).Wrap());
        if (status.HasSavedData && !status.Enabled) body.Children.Add(U.Small(Tr("配置已保留。")));
        if (status.UpgradeAvailable)
            body.Children.Add(U.Txt(string.Format(Tr("已安装版本：{0}"), status.InstalledVersion)).Wrap());
        else if (status.Problem.Length != 0) body.Children.Add(U.Small(status.Problem).Wrap());
        body.Children.Add(MarketFacts(row));
        var overview = U.V(10);
        string guide = PackGuide(pack.Id);
        if (guide.Length > 0) overview.Children.Add(U.Txt(guide).Wrap());
        overview.Children.Add(U.Muted(PackNotice(pack)).Wrap());

        if (market.Available && !busy)
        {
            var sources = new WrapPanel();
            if (market.Connected)
            {
                if (!market.OfflineReady)
                {
                    overview.Children.Add(U.Small(Tr("扩展目录不可用。请重新连接离线目录或断开后再试。")).Wrap());
                    AddAction(sources, U.Btn(Tr("连接离线目录"), BtnKind.Chip, async delegate { await ConnectCatalogAsync(); }));
                }
                AddAction(sources, U.Btn(Tr("断开离线目录"), BtnKind.Chip,
                    async delegate { await ChangePackAsync(market.Disconnect); }));
            }
            else
            {
                if (!market.OnlineSource && market.BuildUrl != null)
                    AddExternalLink(sources, Tr("获取离线目录"), market.BuildUrl);
                if (!needsCatalog || !installing)
                    AddAction(sources, U.Btn(Tr("连接离线目录"), BtnKind.Chip, async delegate { await ConnectCatalogAsync(); }));
            }
            if (sources.Children.Count > 0) overview.Children.Add(sources);
        }
        var package = U.V(10,
            U.Txt(Tr("来源") + ": " + market.Publisher + "  ·  API " + pack.HostApi).Wrap(),
            U.Muted(pack.FileName + "  ·  " + market.CatalogFile).Wrap());
        if (pack.Capabilities.Count > 0) package.Children.Add(U.Muted(string.Join(" · ", pack.Capabilities)).Wrap());
        if (pack.Sha256.Length == 64) package.Children.Add(U.Small("SHA-256: " + pack.Sha256).Wrap());
        if (download != null) package.Children.Add(U.Small(download.AbsoluteUri).Wrap());
        body.Children.Add(MarketSections((Tr("介绍"), overview), (Tr("包信息"), package)));
    }

    private async Task ConnectCatalogAsync()
    {
#if NETFRAMEWORK
        string? path = Dlg.PickFile("TipCL (*.json)|*.json", Tr("选择同一次构建的官方目录文件。"));
#else
        string? path = await Dlg.PickFile(Tr("选择同一次构建的官方目录文件。"), "*.json");
#endif
        if (!string.IsNullOrEmpty(path)) await ChangePackAsync(() => ExtensionPacks.Market.Connect(path), background: true);
    }

    private void RefreshPackCards()
    {
        if (_tab == Tab.Market) RenderMarket();
        else if (_tab == Tab.Installed)
        {
            if (ReferenceEquals(_body.Content, _marketDetail) && _marketDetail.Tag is string id && IsOfficialId(id))
            {
                var status = ExtensionPacks.Store.Status(id);
                if (status.Installed) ShowMarketDetail(new Listing(status.Manifest), focus: _marketDetail.IsKeyboardFocusWithin);
                else ReturnToInstalled(id);
            }
            else RenderInstalled();
        }
    }

    private async Task InstallMarketPackAsync(ExtensionPack pack, bool remote)
    {
        if (!_installingPacks.Add(pack.Id)) return;
        try
        {
            RefreshPackCards();
            await Task.Run(() => ExtensionPacks.Market.InstallAsync(pack.Id, allowDownload: remote));
        }
        catch (Exception ex) { await Dlg.Alert(Tr("操作失败"), ex.Message); }
        finally
        {
            _installingPacks.Remove(pack.Id);
            RefreshPackCards();
        }
    }

    private async Task ChangePackAsync(Action change, bool background = false)
    {
        try
        {
            // Live activation/removal adapters must run on the UI dispatcher.
            if (background) await Task.Run(change);
            else change();
            RefreshPackCards();
        }
        catch (Exception ex) { await Dlg.Alert(Tr("操作失败"), ex.Message); }
    }

    private async Task InstallPackAsync(string path, string? expectedId = null)
    {
        SelectTab(Tab.Market);
        await ChangePackAsync(() => ExtensionPacks.Store.Install(path, expectedId), background: true);
    }
}
