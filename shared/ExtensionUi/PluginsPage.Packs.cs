using System;
using System.IO;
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

    private void ShowPacks()
    {
        var list = U.V(10);
        list.Margin = new Thickness(22, 4, 22, 18);
        list.Children.Add(U.Small(Tr("使用同一版本发布的 .tipclx 文件。安装后默认关闭，启用或停用后请重启。卸载不会删除配置和存档。")).Wrap());
        foreach (var pack in ExtensionPacks.Store.Catalog)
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
            if (!status.Installed || status.Problem.Length > 0)
            {
                var install = U.Btn(status.Installed ? Tr("重新安装") : Tr("安装"), BtnKind.Primary, async delegate
                {
                    string? path = Path.Combine(AppContext.BaseDirectory, "extensions", pack.FileName);
                    if (!File.Exists(path))
                    {
#if NETFRAMEWORK
                        path = Dlg.PickFile("TipCL (*.tipclx)|*.tipclx", pack.FileName);
#else
                        path = await Dlg.PickFile(pack.FileName, "*.tipclx");
#endif
                    }
                    if (path != null) await InstallPackAsync(path, pack.Id);
                });
                install.IsEnabled = available;
                actions.Children.Add(install);
            }
            if (status.Installed)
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
                await Dlg.Alert(name, pack.FileName + "\nTipCL " + pack.Engine + " · API " + pack.HostApi +
                    "\n" + string.Join(" · ", pack.Platforms) + "\n" + string.Join(" · ", pack.Capabilities) +
                    "\nSHA-256: " + (available ? pack.Sha256 : Tr("此构建没有匹配的官方扩展包。")));
            }));
            body.Children.Add(actions);
            if (!available) body.Children.Add(U.Small(Tr("此构建没有匹配的官方扩展包。")));
            list.Children.Add(U.Card(body, 16));
        }
#if NETFRAMEWORK
        _body.Content = Ui.Scroll(list);
#else
        _body.Content = new ScrollViewer { Content = list };
#endif
    }

    private async Task ChangePackAsync(Action change)
    {
        try
        {
            await Task.Run(change);
            if (_tab == Tab.Packs) ShowPacks();
        }
        catch (Exception ex) { await Dlg.Alert(Tr("操作失败"), ex.Message); }
    }

    private async Task InstallPackAsync(string path, string? expectedId = null)
    {
        SelectTab(Tab.Packs);
        await ChangePackAsync(() => ExtensionPacks.Store.Install(path, expectedId));
    }
}
