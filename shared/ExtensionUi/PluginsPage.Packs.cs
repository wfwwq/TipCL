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

    private static string UpdateLabel(ExtensionPack pack) => string.Format(Tr("更新到 {0}"), pack.Version);

    // A new UI-only pack can offer one explicit install-and-enable action.
    // Don't infer this from an ID alone or apply it to repairs and reinstalls.
    internal static bool OfferPackEnable(ExtensionPackStatus status)
    {
        var pack = status.Manifest;
        if (!pack.Compatible || pack.Sha256.Length != 64) return false;
        if (status.Installed) return status.UpgradeAvailable && status.PreviouslyEnabled;
        if (status.RestartRequired) return false;
        return pack.Id switch
        {
            ExtensionPacks.Layout => pack.Capabilities.SequenceEqual(new[] { "ui.layout", "ui.widgets" }),
            ExtensionPacks.Wallpaper or ExtensionPacks.TimedWallpaper => pack.Capabilities.SequenceEqual(new[] { "ui.appearance" }),
            ExtensionPacks.SimpleLayout => pack.Capabilities.SequenceEqual(new[] { "ui.simple-layout" }),
            ExtensionPacks.InstanceIcons => pack.Capabilities.SequenceEqual(new[] { "ui.instance-icons" }),
            _ => false
        };
    }

    private static string PackNotice(ExtensionPackStore store, ExtensionPackStatus status)
    {
        if (status.UpgradeAvailable && !status.PreviouslyEnabled) return Tr("更新后保持禁用。");
        if (status.Installed && !status.UpgradeAvailable) return status.RestartRequired ? Tr("重启后生效") : "";
        if (!OfferPackEnable(status)) return Tr("安装后默认关闭，请在已安装中手动启用。");
        return (status.UpgradeAvailable ? Tr("旧版已启用，确认后将启用新版。") : Tr("确认安装后将启用此扩展。"))
            + (store.CanApplyLive(status.Manifest.Id) ? "" : " " + Tr("重启后生效"));
    }

    private bool PackAvailable(ExtensionPack pack) =>
        OfficialMarket.Available && pack.Compatible && pack.Sha256.Length == 64;

    private Window? DialogOwner =>
#if NETFRAMEWORK
        Window.GetWindow(this);
#else
        TopLevel.GetTopLevel(this) as Window;
#endif

    private Task<bool> ConfirmPackageAction(string title, Panel body, string action, bool danger = false)
    {
#if NETFRAMEWORK
        return Dlg.Ask(title, body, action, danger: danger);
#else
        return Dlg.Ask(title, body, action, danger: danger, owner: DialogOwner);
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

    private async Task InstallMarketPackAsync(Listing row)
    {
        var pack = row.Pack!;
        if (!PackAvailable(pack)) return;
        bool local = OfficialMarket.Connected || OfficialMarket.Adjacent(pack) != null;
        var download = local ? null : OfficialMarket.DownloadUri(pack);
        if (!local && download == null)
        {
            ShowMarketDetail(row);
            return;
        }

        if (!_installingPacks.Add(pack.Id)) return;
        try
        {
            var status = InstalledStore.Status(pack.Id);
            if (status.Installed && !status.UpgradeAvailable && status.Problem.Length == 0) return;
            if (!await ReviewPackAsync(InstalledStore, status, download, DialogOwner)) return;
            RefreshPackCards();
            await Task.Run(() => OfficialMarket.InstallReviewedAsync(pack.Id, status, allowDownload: !local));
            await FinishInstallAsync(InstalledStore, status);
        }
        catch (Exception ex) { await Dlg.Alert(row.PackStatus.UpgradeAvailable ? Tr("更新失败") : Tr("安装失败"), ex.Message); }
        finally
        {
            _installingPacks.Remove(pack.Id);
            RefreshPackCards();
        }
    }

    private static Task<bool> ReviewPackAsync(ExtensionPackStore store, ExtensionPackStatus status,
        Uri? download, Window? owner)
    {
        var pack = status.Manifest;
        bool enable = OfferPackEnable(status);
        string action = status.UpgradeAvailable ? (enable ? Tr("更新并启用") : UpdateLabel(pack)) :
            enable ? Tr("安装并启用") : download == null ? Tr("安装") : Tr("下载并安装");
        var body = U.V(10, MarketIdentity(new Listing(status), detail: true),
            U.Small((status.UpgradeAvailable ? "v" + status.InstalledVersion + " → " : "") +
                "v" + pack.Version + "  ·  " + (download?.AbsoluteUri ?? pack.FileName)).Wrap(),
            U.Small(string.Join(" · ", pack.Capabilities)).Wrap(),
            U.Txt(PackNotice(store, status)).Wrap());
#if NETFRAMEWORK
        return Dlg.Ask(action, body, action);
#else
        return Dlg.Ask(action, body, action, owner: owner);
#endif
    }

    // Run only after the pinned package was installed. SetEnabled revalidates
    // the new bytes and runs reversible bindings on the UI thread.
    private static async Task FinishInstallAsync(ExtensionPackStore store, ExtensionPackStatus before)
    {
        var pack = before.Manifest;
        string title = before.UpgradeAvailable ? Tr("已更新") : Tr("已安装");
        if (OfferPackEnable(before))
        {
            try { store.SetEnabled(pack.Id, true); }
            catch (Exception ex)
            {
                await Dlg.Alert(title + " · " + Tr("启用失败"), PackState(store.Status(pack.Id)) + "\n" + ex.Message);
                return;
            }
        }
        var status = store.Status(pack.Id);
        string message = (English ? pack.NameEn : pack.Name) + " v" + pack.Version + " · " + PackState(status);
        if (status.RestartRequired) message += " · " + Tr("重启后生效");
#if NETFRAMEWORK
        PageBase.Toast(title, message, ToastKind.Success);
#else
        ToastHost.Show(title, message, ToastKind.Success);
#endif
    }

    private void FillPackDetail(Panel body, Listing row)
    {
        var pack = row.Pack!;
        var market = OfficialMarket;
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
            var label = busy ? (status.UpgradeAvailable ? Tr("正在更新…") : Tr("正在安装…")) :
                needsCatalog ? Tr("连接离线目录") : status.UpgradeAvailable ? UpdateLabel(pack) :
                status.Installed ? Tr("重新安装") : remote ? Tr("下载并安装") : Tr("安装");
            var install = U.Btn(label, BtnKind.Primary, async delegate
            {
                if (needsCatalog) await ConnectCatalogAsync();
                else await InstallMarketPackAsync(row);
            });
            install.IsEnabled = available && !busy;
            AddAction(actions, install);
        }
        if (status.Installed && !busy)
        {
            if (status.Enabled || (available && status.Problem.Length == 0))
                AddAction(actions, U.Btn(status.Enabled ? Tr("禁用") : Tr("启用"), BtnKind.Soft, async delegate
                {
                    await ChangePackAsync(() => InstalledStore.SetEnabled(pack.Id, !status.Enabled));
                }));
            if (status.Enabled && status.Active && !status.RestartRequired && TrustedInstalled(status))
                AddReloadControl(actions, pack.Id, name);
            var remove = U.Btn(Tr("卸载"), BtnKind.Normal, async delegate
            {
                if (await ConfirmPackageAction(string.Format(Tr("卸载「{0}」？"), name),
                    U.V(0, U.Txt(Tr("仅删除扩展包和缓存，保留设置与存档。")).Wrap()), Tr("卸载"), danger: true))
                    await ChangePackAsync(() => InstalledStore.Uninstall(pack.Id));
            });
            AddAction(actions, remove);
            if (actions.Children.Count > 1)
                TipCL.Presentation.SimpleLayoutHost.Bind(actions, "market.manage", remove);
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
        string notice = PackNotice(InstalledStore, status);
        if (notice.Length > 0) overview.Children.Add(U.Muted(notice).Wrap());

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
        if (!string.IsNullOrEmpty(path)) await ChangePackAsync(() => OfficialMarket.Connect(path), background: true);
    }

    private void RefreshPackCards()
    {
        if (_tab == Tab.Market) RenderMarket();
        else if (_tab == Tab.Installed)
        {
            if (ReferenceEquals(_body.Content, _marketDetail) && _marketDetail.Tag is string id && IsOfficialId(id))
            {
                var status = InstalledStore.Status(id);
                if (status.Installed) ShowMarketDetail(new Listing(status), focus: _marketDetail.IsKeyboardFocusWithin);
                else ReturnToInstalled(id);
            }
            else RenderInstalled();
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

    internal static async Task<bool> InstallOfficialFileAsync(string path, Window? owner)
    {
        var store = ExtensionPacks.Store;
        var package = await Task.Run(() => VerifiedPack.Read(path, store.Catalog));
        var before = store.Status(package.Manifest.Id);
        if (!await ReviewPackAsync(store, before, null, owner)) return false;
        await Task.Run(() => store.InstallVerified(package, before));
        await FinishInstallAsync(store, before);
        return true;
    }

    private async Task InstallPackAsync(string path)
    {
        try
        {
            if (await InstallOfficialFileAsync(path, DialogOwner)) SelectTab(Tab.Market);
        }
        catch (Exception ex) { await Dlg.Alert(Tr("安装失败"), ex.Message); }
    }
}
