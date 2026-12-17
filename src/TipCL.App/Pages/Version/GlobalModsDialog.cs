// 来源: Windows 版参考仓库 src/TipCL/Pages/GlobalModsDialog.cs(M4-H P2 移植)。
// 全局模组由启动流程与全局模组扩展共同筛选，与实例内的模组分开管理。
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using UiClass = TipCL.App.Ui.Ui;

namespace TipCL.App.Pages.Version;

/// <summary>全局模组对话框(照 Windows 版 GlobalModsDialog)。</summary>
public static class GlobalModsDialog
{
    public static async Task ShowAsync()
    {
        var api = InProcessApi.Instance;
        var host = CompositionHost.Current;
        var list = UiClass.V(6);
        bool active = true;
        int revision = 0;

        bool Current(int request, GlobalModPlan shown) => active && request == revision &&
            ReferenceEquals(shown, GlobalModPlan.Current(host));

        void PlanChanged(string capability)
        {
            if (capability == GlobalModPlan.Capability)
                Dispatcher.UIThread.Post(() => _ = Reload());
        }

        async Task Reload()
        {
            if (!active) return;
            var shown = GlobalModPlan.Current(host);
            int request = ++revision;
            list.Children.Clear();
            List<object?> rows;
            try
            {
                rows = await api.CallAsync<List<object?>>("list_global_mods") ?? new();
            }
            catch (Exception ex)
            {
                if (Current(request, shown)) list.Children.Add(UiClass.Empty("Box", I18nCore.Tr("读取失败"), ex.Message));
                return;
            }
            if (!Current(request, shown)) return;
            if (rows.Count == 0)
            {
                list.Children.Add(UiClass.Empty("Box", I18nCore.Tr("全局模组目录是空的"), I18nCore.Tr("启动时按全局模组规则加载已启用的 JAR")));
                return;
            }
            foreach (var item in rows)
            {
                if (item is not PyDict d) continue;
                string file = Py.S(d.Get("filename"));
                var sw = UiClass.Switch(Py.Truthy(d.Get("enabled", true)));
                sw.IsCheckedChanged += async (_, _) =>
                {
                    if (!sw.IsEnabled || !Current(request, shown)) return;
                    sw.IsEnabled = false;
                    try
                    {
                        using var lease = host.Acquire(GlobalModPlan.Capability);
                        if (!Current(request, shown)) return;
                        await api.CallAsync<string>("set_global_mod_enabled", new { filename = file, enabled = sw.IsChecked == true });
                    }
                    catch (Exception ex)
                    {
                        ToastHost.Show(I18nCore.Tr("开关全局模组失败"), ex.Message, ToastKind.Warning);
                    }
                    await Reload();
                };
                var grid = UiClass.G(null, "Auto,*,Auto");
                sw.Mk(0, 0, 12, 0).VCenter();
                grid.Add(sw, 0, 0);
                grid.Add(UiClass.Txt(file, 12.5).Trim().VCenter(), 0, 1);
                grid.Add(UiClass.Small(SizeText(Py.Int(d.Get("bytes")))).VCenter(), 0, 2);
                var modCard = UiClass.RowCard(grid, null, 9);
                TipCL.Presentation.SimpleLayoutHost.Bind(modCard, "aux.mod-row");
                list.Children.Add(modCard);
            }
        }

        var open = U.Btn(I18nCore.Tr("打开目录"), BtnKind.Soft, async (_, _) =>
        {
            try { await api.CallAsync<string>("open_global_mods"); }
            catch (Exception ex) { ToastHost.Show(I18nCore.Tr("打开失败"), ex.Message, ToastKind.Warning); }
        }, "Folder");
        var refresh = U.Btn(I18nCore.Tr("刷新"), BtnKind.Chip, (_, _) => _ = Reload(), "Refresh");
        var body = UiClass.V(12, UiClass.H(8, open, refresh),
            new ScrollViewer { Content = list, MaxHeight = 380, MinWidth = 460, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        TipCL.Presentation.SimpleLayoutHost.Bind(body, "aux.stack");
        host.Changed += PlanChanged;
        try
        {
            await Reload();
            await Dlg.Panel(I18nCore.Tr("全局模组"), body, 620);
        }
        finally
        {
            active = false;
            host.Changed -= PlanChanged;
        }
    }

    internal static string SizeText(long bytes)
    {
        if (bytes >= 1048576) return (bytes / 1048576.0).ToString("0.#") + " MB";
        if (bytes >= 1024) return (bytes / 1024.0).ToString("0.#") + " KB";
        return bytes + " B";
    }
}
