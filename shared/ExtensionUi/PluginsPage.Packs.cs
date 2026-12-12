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

    private const string OfficialTag = "\u001fTipCL:official";
    private const string CommunityTag = "\u001fTipCL:community";
    private readonly HashSet<string> _installingPacks = new HashSet<string>();

    // A community index may supply a display name or tags, never a reserved identity.
    private static bool IsOfficialId(string id) => ExtensionPacks.Market.Listings.Any(
        p => string.Equals(id, p.Id, StringComparison.OrdinalIgnoreCase));

    private static bool IsSourceTag(string tag) => tag == OfficialTag || tag == CommunityTag;
    private static bool CommunityTagAllowed(string tag) => !IsSourceTag(tag) &&
        tag != Tr("官方扩展") && tag != Tr("第三方扩展");

    private void ShowPacks()
    {
        var list = U.V(10);
        list.Margin = new Thickness(22, 4, 22, 18);
        AddPackCards(list, ExtensionPacks.Market.Listings);
#if NETFRAMEWORK
        _body.Content = Ui.Scroll(list);
#else
        _body.Content = new ScrollViewer { Content = list };
#endif
    }

    private bool ShowMarketPacks(string query)
    {
        if (_tag.Length != 0 && _tag != OfficialTag) return false;
        var packs = ExtensionPacks.Market.Search(query).ToList();
        if (packs.Count == 0) return false;
        AddPackCards(_marketHost, packs);
        return true;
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

    private void AddPackCards(Panel list, IEnumerable<ExtensionPack> packs)
    {
        var market = ExtensionPacks.Market;
        bool connected = market.Connected;
        var header = U.H(8, U.Txt(Tr("官方扩展"), 15, bold: true), U.Tag(Tr("官方来源")),
            U.Small(market.Publisher + " · " + ExtensionPack.Target + " / " + ExtensionPack.Platform));
        list.Children.Add(header);
        if (market.Available)
        {
            var sources = U.H(8);
            if (connected)
            {
                sources.Children.Add(U.Tag(Tr("离线目录")));
                sources.Children.Add(U.Btn(Tr("断开离线目录"), BtnKind.Chip, async delegate
                {
                    await ChangePackAsync(market.Disconnect);
                }));
            }
            else
            {
                if (market.BuildUrl != null && !market.OnlineSource)
                {
                    sources.Children.Add(U.Btn(Tr("获取离线目录"), BtnKind.Chip, delegate
                    {
#if NETFRAMEWORK
                        Ui.OpenUrl(market.BuildUrl);
#else
                        OpenUrl(market.BuildUrl);
#endif
                    }));
                    list.Children.Add(U.Small(Tr("请先登录 GitHub，再下载并解压同一构建的扩展包。")).Wrap());
                }
                sources.Children.Add(U.Btn(Tr("连接离线目录"), BtnKind.Chip, async delegate
                {
                    await ConnectCatalogAsync();
                }));
            }
            sources.Children.Add(U.Small(market.CatalogFile));
            list.Children.Add(sources);
        }
        list.Children.Add(U.Small(Tr("使用同一版本发布的 .tipclx 文件。安装后默认关闭，启用或停用后请重启。卸载不会删除配置和存档。")).Wrap());
        foreach (var pack in packs)
        {
            var status = ExtensionPacks.Store.Status(pack.Id);
            var name = English ? pack.NameEn : pack.Name;
            var state = !status.Installed ? Tr("未安装") :
                status.Problem.Length != 0 ? Tr("需要修复") : status.Enabled ? Tr("已启用") : Tr("已禁用");
            var tags = U.H(8, U.Txt(name, 15, bold: true), U.Small("v" + pack.Version), U.Tag(state));
            if (status.RestartRequired) tags.Children.Add(U.Tag(Tr("重启后生效"), "B.Warn", "B.WarnSoft"));
            var body = U.V(8, tags, U.Muted(English ? pack.DescriptionEn : pack.Description).Wrap());
            if (status.HasSavedData && !status.Enabled) body.Children.Add(U.Small(Tr("配置已保留。")));
            if (status.Problem.Length != 0) body.Children.Add(U.Small(status.Problem).Wrap());
            var actions = U.H(8);
            bool available = pack.Compatible && pack.Sha256.Length == 64;
            bool busy = _installingPacks.Contains(pack.Id);
            Uri? download = market.DownloadUri(pack);
            if (!status.Installed || status.Problem.Length > 0)
            {
                bool local = connected || market.Adjacent(pack) != null;
                bool remote = !local && download != null;
                bool needsCatalog = !local && !remote && market.Available;
                var label = busy ? Tr("正在安装…") : remote ? Tr("下载并安装") : needsCatalog ? Tr("连接离线目录") :
                    status.Installed ? Tr("重新安装") : Tr("安装");
                var install = U.Btn(label, BtnKind.Primary, async delegate
                {
                    if (needsCatalog) await ConnectCatalogAsync();
                    else await InstallMarketPackAsync(pack, remote);
                });
                install.IsEnabled = available && market.Available && !busy;
                actions.Children.Add(install);
            }
            if (status.Installed && !busy)
            {
                if (status.Enabled || (available && status.Problem.Length == 0))
                    actions.Children.Add(U.Btn(status.Enabled ? Tr("禁用") : Tr("启用"), BtnKind.Soft, async delegate
                    {
                        await ChangePackAsync(() => ExtensionPacks.Store.SetEnabled(pack.Id, !status.Enabled));
                    }));
                actions.Children.Add(U.Btn(Tr("卸载"), BtnKind.Normal, async delegate
                {
                    if (await Dlg.Ask(string.Format(Tr("卸载「{0}」？"), name),
                        U.Txt(Tr("仅删除扩展包和缓存，保留设置与存档。")).Wrap(), Tr("卸载"), danger: true))
                        await ChangePackAsync(() => ExtensionPacks.Store.Uninstall(pack.Id));
                }));
            }
            actions.Children.Add(U.Btn(Tr("详情"), BtnKind.Ghost, async delegate
            {
                await Dlg.Alert(name, Tr("官方来源") + ": " + market.Publisher + "\n" + pack.FileName +
                    "\nTipCL " + pack.Engine + " · API " + pack.HostApi + "\n" + string.Join(" · ", pack.Platforms) +
                    "\n" + string.Join(" · ", pack.Capabilities) +
                    "\nSHA-256: " + (available ? pack.Sha256 : Tr("此构建没有匹配的官方扩展包。")) +
                    (download == null ? "" : "\n" + download.AbsoluteUri));
            }));
            body.Children.Add(actions);
            if (!available) body.Children.Add(U.Small(Tr("此构建没有匹配的官方扩展包。")));
            list.Children.Add(U.Card(body, 16));
        }
    }

    private void RefreshPackCards()
    {
        if (_tab == Tab.Packs) ShowPacks();
        else if (_tab == Tab.Market) RenderMarket();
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
        SelectTab(Tab.Packs);
        await ChangePackAsync(() => ExtensionPacks.Store.Install(path, expectedId));
    }
}
