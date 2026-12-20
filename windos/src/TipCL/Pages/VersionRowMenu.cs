using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;

namespace TipCL.Pages;

/// <summary>
/// 版本行的「⋯」菜单：版本管理页与实例库的版本行共用同一份动作。
/// 默认布局（实例库）没有版本管理页的右栏入口，复制一份 / 修复 / 重命名这些
/// 版本动作原来只能在 VersionManagePage 的行菜单里点到。
/// </summary>
internal static class VersionRowMenu
{
	internal static void Show(FrameworkElement anchor, string inst, string id, bool hidden, Func<Task> reload)
	{
		BridgeClient api = AppServices.Client;
		ContextMenu menu = new ContextMenu();
		Item(I18n.L("打开版本文件夹"), async delegate
		{
			await api.CallAsync("open_version_folder", new
			{
				instance = inst,
				version = id,
				which = "root"
			});
		});
		Item(I18n.L("打开游戏文件夹"), async delegate
		{
			await api.CallAsync("open_version_folder", new
			{
				instance = inst,
				version = id,
				which = "game"
			});
		});
		Item(I18n.L("存档管理…"), async delegate
		{
			await SavesDialog.ShowAsync(inst, id);
		});
		((ItemsControl)menu).Items.Add((object)new Separator());
		Item(I18n.L("重命名"), async delegate
		{
			string text = await Dlg.Prompt(I18n.L("重命名版本"), I18n.L("新版本 ID"), id);
			if (!string.IsNullOrWhiteSpace(text) && !(text == id))
			{
				await api.CallAsync("rename_version", new
				{
					instance = inst,
					version = id,
					new_id = text
				});
				await reload();
			}
		});
		Item(I18n.L("复制一份"), async delegate
		{
			string text = await Dlg.Prompt(I18n.L("复制版本"), I18n.L("新版本 ID"), id + "-copy");
			if (!string.IsNullOrWhiteSpace(text))
			{
				await api.CallAsync("copy_version", new
				{
					instance = inst,
					version = id,
					new_id = text
				});
				await reload();
			}
		});
		Item(hidden ? I18n.L("取消隐藏") : I18n.L("在列表中隐藏"), async delegate
		{
			await api.CallAsync("hide_version", new
			{
				instance = inst,
				version = id,
				hidden = !hidden
			});
			await reload();
			AppServices.Window?.Toast(hidden ? I18n.L("已取消隐藏") : I18n.L("已隐藏"), id, ToastKind.Success);
		});
		Item(I18n.L("创建桌面快捷方式"), async delegate
		{
			string path = await api.CallAsync<string>("create_desktop_shortcut", new
			{
				instance = inst,
				version = id
			});
			await Dlg.Alert(I18n.L("已创建"), I18n.L("桌面快捷方式：\n{0}\n\n双击即可直接启动该版本。", path));
		});
		Item(I18n.L("导出启动脚本"), async delegate
		{
			string text = Dlg.SaveFile(I18n.L("批处理 (*.bat)|*.bat"), "launch-" + inst + "-" + id + ".bat", I18n.L("导出启动脚本"));
			if (text != null)
			{
				await api.StartTaskAsync("export_launch_script", new
				{
					instance = inst,
					version = id,
					dest = text
				});
				AppServices.Window?.FlyToTasks(anchor, I18n.L("导出中"));
			}
		});
		Item(I18n.L("修复（补全缺失文件）"), async delegate
		{
			await api.StartTaskAsync("repair_version", new
			{
				instance = inst,
				version = id
			});
			AppServices.Window?.FlyToTasks(anchor, I18n.L("修复中"));
		});
		((ItemsControl)menu).Items.Add((object)new Separator());
		Item(I18n.L("卸载这个版本"), async delegate
		{
			if (!await Dlg.Confirm(I18n.L("卸载版本"), I18n.L("确定卸载「{0}」？该版本目录下的独立模组与存档会一并删除。", id), I18n.L("卸载"), I18n.L("取消"), danger: true))
			{
				return;
			}
			await api.CallAsync("uninstall_version", new
			{
				spec = inst + " / " + id
			});
			await reload();
			AppServices.Window?.Toast(I18n.L("已卸载"), id, ToastKind.Success);
		});
		menu.PlacementTarget = anchor;
		menu.IsOpen = true;
		void Item(string head, Func<Task> act)
		{
			MenuItem mi = new MenuItem
			{
				Header = head
			};
			mi.Click += delegate
			{
				PageBase.Run(act);
			};
			((ItemsControl)menu).Items.Add((object)mi);
		}
	}
}
