// 版本行的「⋯」菜单：版本管理页(compact)与默认布局(实例库 / 实例详情)共用同一份动作。
// 默认界面没有版本管理页的右栏，复制一份 / 修复(补全缺失文件) / 重命名 这些版本动作
// 原来只挂在那个页面的行菜单里，实例库和实例详情都到不了。
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Library;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;

namespace TipCL.App.Pages.Version;

internal static class VersionRowMenu
{
    internal static void Show(Control anchor, string inst, string id, bool hidden, Func<Task> reload)
    {
        IApi api = InProcessApi.Instance;
        var menu = new List<MenuItemFx>
        {
            new MenuItemFx(I18nCore.Tr("打开版本文件夹"), async () => { await api.CallAsync<string>("open_version_folder", new { instance = inst, version = id, which = "root" }); }),
            new MenuItemFx(I18nCore.Tr("打开游戏文件夹"), async () => { await api.CallAsync<string>("open_version_folder", new { instance = inst, version = id, which = "game" }); }),
            new MenuItemFx("存档管理...", () => SavesDialog.ShowAsync(inst, id)),
            new MenuItemFx(I18nCore.Tr("重命名"), async () =>
            {
                string? name = await Dlg.Prompt(I18nCore.Tr("重命名版本"), I18nCore.Tr("新版本 ID"), id);
                if (string.IsNullOrWhiteSpace(name) || name == id) return;
                await api.CallAsync<string>("rename_version", new { instance = inst, version = id, new_id = name });
                await reload();
            }),
            new MenuItemFx(I18nCore.Tr("复制一份"), async () =>
            {
                string? name = await Dlg.Prompt(I18nCore.Tr("复制版本"), I18nCore.Tr("新版本 ID"), id + "-copy");
                if (string.IsNullOrWhiteSpace(name)) return;
                await api.CallAsync<string>("copy_version", new { instance = inst, version = id, new_id = name });
                await reload();
            }),
            new MenuItemFx(hidden ? I18nCore.Tr("取消隐藏") : I18nCore.Tr("在列表中隐藏"), async () =>
            {
                await api.CallAsync<PyDict>("hide_version", new { instance = inst, version = id, hidden = !hidden });
                await reload();
                ToastHost.Show(hidden ? I18nCore.Tr("已取消隐藏") : I18nCore.Tr("已隐藏"), id, ToastKind.Success);
            }),
            new MenuItemFx(Shortcut.Exists(inst, id) ? "删除桌面快捷方式" : I18nCore.Tr("创建桌面快捷方式"),
                () => ShortcutAsync(api, inst, id)),
            new MenuItemFx(I18nCore.Tr("导出启动脚本"), async () =>
            {
                string? dest = await Dlg.SaveFile(I18nCore.Tr("导出启动脚本"), $"launch-{inst}-{id}.sh");
                if (dest == null) return;
                await api.CallAsync<string>("export_launch_script", new { instance = inst, version = id, dest });
                ToastHost.Show(I18nCore.Tr("已导出"), dest, ToastKind.Success);
            }),
            new MenuItemFx("修复(补全缺失文件)", async () =>
            {
                await api.CallAsync<string>("repair_version", new { instance = inst, version = id });
                ToastHost.Show(I18nCore.Tr("已开始修复"), id);
                if (anchor.GetVisualRoot() is MainWindow w) w.Navigate("tasks");
            }),
            new MenuItemFx(I18nCore.Tr("卸载这个版本"), async () =>
            {
                if (!await Dlg.Confirm(I18nCore.Tr("卸载版本"),
                        $"确定卸载「{id}」？该版本目录下的独立模组与存档会一并删除。", I18nCore.Tr("卸载"), I18nCore.Tr("取消"), danger: true))
                    return;
                await api.CallAsync<object>("uninstall_version", new { spec = inst + " / " + id });
                await reload();
                ToastHost.Show(I18nCore.Tr("已卸载"), id, ToastKind.Success);
            }),
        };
        ContextMenuFx.Show(anchor, menu, 7);
    }

    private static async Task ShortcutAsync(IApi api, string inst, string ver)
    {
        string name = Shortcut.ShortcutName(inst, ver);
        if (Shortcut.Exists(inst, ver))
        {
            if (!await Dlg.Confirm("删除桌面快捷方式", $"确定删除「{name}」?", I18nCore.Tr("删除"), I18nCore.Tr("取消"), danger: true)) return;
            var r = await api.CallAsync<PyDict>("delete_desktop_shortcut", new { name });
            if (r != null && Py.Truthy(r.Get("ok")))
                ToastHost.Show(I18nCore.Tr("已删除"), Py.S(r.Get("path")), ToastKind.Success);
            else
                ToastHost.Show("没找到快捷方式", name, ToastKind.Warning);
            return;
        }
        try
        {
            string path = await api.CallAsync<string>("create_desktop_shortcut", new { instance = inst, version = ver }) ?? "";
            await Dlg.Alert(I18nCore.Tr("已创建"), $"桌面快捷方式:\n{path}\n\n双击即可直接启动该版本。");
        }
        catch (ShortcutError ex)
        {
            ToastHost.Show(I18nCore.Tr("创建失败"), ex.Message, ToastKind.Warning);
        }
    }
}
