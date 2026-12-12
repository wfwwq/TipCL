using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TipCL.Core.Plugins;
using TipCL.Pages;
using TipCL.Services;

namespace TipCL.Extensions;

internal sealed class WallpaperFeature : IDynamicWallpaper
{
	private static readonly ConditionalWeakTable<LaunchPage, WallpaperDrawer> Drawers = new();
	private static WallpaperDrawer Drawer(LaunchPage page) => Drawers.GetValue(page, p => new WallpaperDrawer(p));

	public bool Active => DynamicWallpaper.DynamicPack != null;
	public Task<bool> ReloadAsync() => DynamicWallpaper.ReloadAsync();
	public void Stop() => DynamicWallpaper.StopDynamic();
	public FrameworkElement Button(LaunchPage page) => Drawer(page).BuildDynWallButton();
	public FrameworkElement Section(LaunchPage page) => Drawer(page).BuildDynSection();
	public void Refresh(LaunchPage page) => Drawer(page).ZDynRender();

	public FrameworkElement Settings(TextBlock _bgInfo)
	{
		// 动态壁纸(需求 3/4,D-27):内置 4 套随本机时间渐变;缩略图直接读程序资源(点了才释放到数据目录)
		SPanel dynThumbs = Ui.H(8.0);
		foreach (string dynId in DynamicWallpaper.BuiltinIds)
		{
			string id = dynId;
			string? asset = ExtensionPacks.AssetPath(ExtensionPacks.Wallpaper, "dynamic/" + id + "-dusk.jpg");
			if (asset == null) continue;
			Border thumb = new Border
			{
				CornerRadius = new CornerRadius(6.0),
				Margin = new Thickness(0.0, 0.0, 2.0, 0.0),
				Cursor = Cursors.Hand,
				ToolTip = I18n.L("随本机时间在 清晨 / 白天 / 黄昏 / 夜晚 之间渐变"),
				Child = new Image
				{
					Source = LaunchPage.ZWpThumb(asset),
					Width = 64.0,
					Height = 40.0,
					Stretch = Stretch.UniformToFill
				}
			};
			thumb.MouseLeftButtonUp += delegate
			{
				PageBase.Run(async delegate
				{
					await DynamicWallpaper.EnableAsync(id);
					_bgInfo.Text = DynamicWallpaper.DynamicLabel();
				}, I18n.L("壁纸没能应用"));
			};
			dynThumbs.Children.Add(thumb);
		}
		SPanel dynCtl = Ui.H(8.0, Ui.Btn(I18n.L("下一时段"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				await DynamicWallpaper.NextSlotAsync();
				_bgInfo.Text = DynamicWallpaper.DynamicLabel();
			}, I18n.L("切换失败"));
		}), Ui.Btn(I18n.L("跟随时间"), BtnKind.Chip, delegate
		{
			PageBase.Run(async delegate
			{
				await DynamicWallpaper.FollowTimeAsync();
				_bgInfo.Text = DynamicWallpaper.DynamicLabel();
			}, I18n.L("切换失败"));
		}), Ui.Btn(I18n.L("导入文件夹…"), BtnKind.Chip, delegate
		{
			string? folder = Dlg.PickFolder(I18n.L("选择放着各时段图片的文件夹"));
			if (string.IsNullOrEmpty(folder))
			{
				return;
			}
			PageBase.Run(async delegate
			{
				string err = "";
				string? newId = await Task.Run(() => DynamicWallpaper.ImportFolder(folder!, out err));
				if (newId == null)
				{
					_bgInfo.Text = I18n.L("没能导入：") + err;
					return;
				}
				await DynamicWallpaper.EnableAsync(newId);
				_bgInfo.Text = DynamicWallpaper.DynamicLabel();
			}, I18n.L("导入失败"));
		}), Ui.Btn(I18n.L("调整时段时间"), BtnKind.Chip, delegate
		{
			// 需求 4：按时间切换的壁纸可以改切换时间
			PageBase.Run(async delegate
			{
				await DynWallTimeDialog.ShowCurrentAsync();
				_bgInfo.Text = DynamicWallpaper.DynamicLabel();
			}, I18n.L("保存失败"));
		}, "\ue823"), Ui.Btn(I18n.L("关闭"), BtnKind.Ghost, delegate
		{
			PageBase.Run(DynamicWallpaper.DisableAsync, I18n.L("切换失败"));
		}));
		return Ui.Field(I18n.L("动态壁纸"), Ui.V(6.0, dynThumbs, dynCtl), I18n.L("按本机时间自动渐变；「下一时段」可手动切换，「跟随时间」恢复自动。自制：文件夹里放几张图，文件名带 晨/午/暮/夜 或 morning/noon/dusk/night"));
	}
}
