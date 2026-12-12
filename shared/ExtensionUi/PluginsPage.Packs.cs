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

    private static string PackState(ExtensionPackStatus status) =>
        !status.Installed ? Tr("未安装") : status.Problem.Length != 0 ? Tr("需要修复") :
        status.Enabled ? Tr("已启用") : Tr("已禁用");

    private static string PackGuide(string id) => id switch
    {
        ExtensionPacks.Layout => Tr("在页面空白处右键打开布局编辑器，或从设置中管理布局方案。"),
        ExtensionPacks.Wallpaper => Tr("在壁纸设置中选择动态壁纸、场景和显示时段。"),
        ExtensionPacks.TimeMachine => Tr("从存档管理进入时光机，先预览变化，再选择要回到的时间点。"),
        ExtensionPacks.DevTools => Tr("从「扩展 → 更多 → 开发者」查看日志或连接开发目录。"),
        ExtensionPacks.Mcp => Tr("从设置中打开 MCP。只开启本次需要的连接，用完即可关闭。"),
        ExtensionPacks.PhoneSync => Tr("在手机同步设置中配对设备。开始同步前，请在手机上启动兼容的服务。"),
        _ => ""
    };

    private void FillPackDetail(Panel body, ExtensionPack pack)
    {
        var market = ExtensionPacks.Market;
        var status = ExtensionPacks.Store.Status(pack.Id);
        string name = English ? pack.NameEn : pack.Name;
        body.Children.Add(U.Small("v" + pack.Version + "  ·  " + pack.Id + "  ·  " + PackState(status) +
            (status.RestartRequired ? "  ·  " + Tr("重启后生效") : "")).Wrap());
        body.Children.Add(U.Small(Tr("来源") + ": " + market.Publisher).Wrap());
        body.Children.Add(U.Small("TipCL " + pack.Engine + "  ·  API " + pack.HostApi + "  ·  " +
            string.Join(" / ", pack.Platforms) + (pack.Compatible ? "" : "  ·  " + Tr("不兼容"))).Wrap());

        bool available = market.Available && pack.Compatible && pack.Sha256.Length == 64;
        bool busy = _installingPacks.Contains(pack.Id);
        var actions = new WrapPanel();
        Uri? download = market.DownloadUri(pack);
        bool local = market.Connected || market.Adjacent(pack) != null;
        bool remote = !local && download != null;
        bool needsCatalog = !local && !remote && available;
        bool installing = !status.Installed || status.Problem.Length > 0;
        if (installing)
        {
            var label = busy ? Tr("正在安装…") : remote ? Tr("下载并安装") : needsCatalog ? Tr("连接离线目录") :
                status.Installed ? Tr("重新安装") : Tr("安装");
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
            AddAction(actions, U.Btn(Tr("卸载"), BtnKind.Normal, async delegate
            {
                if (await Dlg.Ask(string.Format(Tr("卸载「{0}」？"), name),
                    U.Txt(Tr("仅删除扩展包和缓存，保留设置与存档。")).Wrap(), Tr("卸载"), danger: true))
                    await ChangePackAsync(() => ExtensionPacks.Store.Uninstall(pack.Id));
            }));
        }
        body.Children.Add(actions);
        if (!available) body.Children.Add(U.Small(Tr("此构建没有匹配的官方扩展包。")).Wrap());
        if (status.HasSavedData && !status.Enabled) body.Children.Add(U.Small(Tr("配置已保留。")));
        if (status.Problem.Length != 0) body.Children.Add(U.Small(status.Problem).Wrap());
        body.Children.Add(U.Txt(English ? pack.DescriptionEn : pack.Description).Wrap());
        string guide = PackGuide(pack.Id);
        if (guide.Length > 0) body.Children.Add(U.Muted(guide).Wrap());
        body.Children.Add(U.Small(Tr("使用同一版本发布的 .tipclx 文件。安装后默认关闭，启用或停用后请重启。卸载不会删除配置和存档。")).Wrap());

        if (market.Available && !busy)
        {
            var sources = new WrapPanel();
            if (market.Connected)
                AddAction(sources, U.Btn(Tr("断开离线目录"), BtnKind.Chip,
                    async delegate { await ChangePackAsync(market.Disconnect); }));
            else
            {
                if (!market.OnlineSource && market.BuildUrl != null)
                    AddExternalLink(sources, Tr("获取离线目录"), market.BuildUrl);
                if (!needsCatalog || !installing)
                    AddAction(sources, U.Btn(Tr("连接离线目录"), BtnKind.Chip, async delegate { await ConnectCatalogAsync(); }));
            }
            if (sources.Children.Count > 0) body.Children.Add(sources);
        }
        body.Children.Add(U.Small(pack.FileName + "  ·  " + market.CatalogFile).Wrap());
        if (pack.Capabilities.Count > 0) body.Children.Add(U.Small(string.Join(" · ", pack.Capabilities)).Wrap());
        if (pack.Sha256.Length == 64) body.Children.Add(U.Small("SHA-256: " + pack.Sha256).Wrap());
        if (download != null) body.Children.Add(U.Small(download.AbsoluteUri).Wrap());
    }

    private async Task ConnectCatalogAsync()
    {
#if NETFRAMEWORK
        string? path = Dlg.PickFile("TipCL (*.json)|*.json", Tr("选择同一次构建的官方目录文件。"));
#else
        string? path = await Dlg.PickFile(Tr("选择同一次构建的官方目录文件。"), "*.json");
#endif
        if (!string.IsNullOrEmpty(path)) await ChangePackAsync(() => ExtensionPacks.Market.Connect(path));
    }

    private void RefreshPackCards()
    {
        if (_tab == Tab.Market) RenderMarket();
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

    private async Task ChangePackAsync(Action change)
    {
        try
        {
            await Task.Run(change);
            RefreshPackCards();
        }
        catch (Exception ex) { await Dlg.Alert(Tr("操作失败"), ex.Message); }
    }

    private async Task InstallPackAsync(string path, string? expectedId = null)
    {
        SelectTab(Tab.Market);
        await ChangePackAsync(() => ExtensionPacks.Store.Install(path, expectedId));
    }
}
