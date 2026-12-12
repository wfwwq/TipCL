using System.Windows.Controls;
using TipCL.Core.Launcher.Layout;
using TipCL.Pages;
using TipCL.Services;

namespace TipCL.Extensions;

internal sealed partial class LayoutFeature
{
	public void AttachLibrary(BlockHost host)
	{
		// 每次弹出前重建:菜单文字/勾选状态跟着当前布局走
		host.ContextMenu = LayoutMenu(host);
		host.ContextMenuOpening += delegate
		{
			host.ContextMenu = LayoutMenu(host);
		};
	}

	// 右键菜单:四项平铺同级。「自定义布局...」现在点了真的进编辑态(以前是个只有子菜单的死项)。
	// R34(§5.5 / D-81 Q2):保留区块编辑,只整理文案 ——
	//   • 文件夹栏改成一个固定的勾选项「显示文件夹栏」(勾 = 正在显示)。原来标题在「隐藏 / 显示」之间来回变、
	//     勾选状态又反着标,隐藏后会看到一个打了勾的「显示文件夹栏」;
	//   • 导出时建议的文件名不再带内部页面 id(原来是「library:main.json」,冒号在 Windows 文件名里本来就不合法)。
	//     导出内容不变:PageLayoutIO 导出的一直是全部页面(LoadAll),传进去的名字只决定建议的文件名。
	private static ContextMenu LayoutMenu(BlockHost host)
	{
		bool folders = !host.IsBlockHidden("folders");
		ContextMenu menu = new ContextMenu();
		MenuItem edit = new MenuItem
		{
			Header = I18n.L("自定义布局...")
		};
		edit.Click += delegate
		{
			host.EnterEdit();
		};
		menu.Items.Add(edit);
		MenuItem foldersItem = new MenuItem
		{
			Header = I18n.L("显示文件夹栏"),
			IsCheckable = true,
			IsChecked = folders
		};
		foldersItem.Click += delegate
		{
			SetFoldersVisible(host, !folders);
		};
		menu.Items.Add(foldersItem);
		MenuItem exportItem = new MenuItem
		{
			Header = I18n.L("导出布局")
		};
		exportItem.Click += delegate
		{
			PageLayoutIO.ExportToFileDialog("library");
		};
		menu.Items.Add(exportItem);
		MenuItem importItem = new MenuItem
		{
			Header = I18n.L("导入布局")
		};
		importItem.Click += delegate
		{
			PageLayoutIO.ImportFromFileDialog();
		};
		menu.Items.Add(importItem);
		return menu;
	}

	// 文件夹栏显隐:隐藏时版本选择自动铺满整行(0..12),恢复时回到右侧 8 列。
	private static void SetFoldersVisible(BlockHost host, bool visible)
	{
		host.SetBlockHidden("folders", !visible);
		host.MutatePage(delegate(PageLayoutV2 page)
		{
			BlockLayout? block = null;
			foreach (BlockLayout item in page.Blocks)
			{
				if (item.Id == "versions")
				{
					block = item;
				}
			}
			if (block == null)
			{
				return;
			}
			block.X = (visible ? 4.0 : 0.0);
			block.W = (visible ? 8.0 : 12.0);
			block.Span = (visible ? 8 : 12);
		});
	}
}
