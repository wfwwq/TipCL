using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TipCL.Core.Launcher;
using TipCL.Services;

using static TipCL.Pages.LaunchPage;

namespace TipCL.Pages;

// 需求 3/4(2026-12-04,D-27):启动页上的动态壁纸入口。
//   · 右下角「编辑组件」左边一颗玻璃钮:显示「樱花溪桥 · 黄昏（跟随时间）」,点一下切到下一时段(手动锁定),
//     右键:跟随本机时间 / 直接选某个时段 / 关闭动态壁纸。只在用着动态壁纸时出现。
//   · 「更改壁纸」抽屉顶部:动态壁纸一栏(内置 4 套 + 用户导入的),下一时段 / 跟随时间,导入动态壁纸文件夹。
internal sealed class WallpaperDrawer
{
	private readonly LaunchPage _page;
	internal WallpaperDrawer(LaunchPage page) => _page = page;

	private Border? _zDynBtn;

	private readonly TextBlock _zDynBtnText = new TextBlock();

	private readonly StackPanel _zDynSection = new StackPanel { Margin = new Thickness(12.0, 0.0, 12.0, 6.0) };

	private readonly WrapPanel _zDynList = new WrapPanel();

	private readonly TextBlock _zDynState = new TextBlock();

	internal Border BuildDynWallButton()
	{
		_zDynBtnText.FontSize = 12.0;
		_zDynBtnText.MaxWidth = 260.0;
		_zDynBtnText.TextTrimming = TextTrimming.CharacterEllipsis;
		_zDynBtnText.VerticalAlignment = VerticalAlignment.Center;
		// 壁纸下可读性（需求 1.2 审计）：原来写死 W80（80% 白），在 B.Paper 浅色玻璃上等于白字压白底，
		// 图 1.6 右下那个「空白输入框」就是它。改为继承按钮的 TextElement.Foreground（ZToneGlass 按底色切白 / B.Ink）。
		Border b = new Border
		{
			Height = 28.0,
			CornerRadius = new CornerRadius(8.0),
			Padding = new Thickness(10.0, 0.0, 10.0, 0.0),
			BorderThickness = new Thickness(1.0),
			Margin = new Thickness(0.0, 0.0, 8.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center,
			Opacity = 0.92,
			Cursor = Cursors.Hand,
			Visibility = Visibility.Collapsed,
			ToolTip = I18n.L("点一下切到下一时段；右键可恢复跟随本机时间"),
			Child = ZRow(6.0, ZIcon(IcoImage, 13.0), _zDynBtnText)
		};
		_page.ZGlass(b, 31, 51, 56);
		b.MouseEnter += delegate
		{
			b.Opacity = 1.0;
		};
		b.MouseLeave += delegate
		{
			b.Opacity = 0.92;
		};
		b.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true;
			PageBase.Run(DynamicWallpaper.NextSlotAsync, I18n.L("切换失败"));
		};
		ContextMenu cm = new ContextMenu();
		b.ContextMenu = cm;
		b.ContextMenuOpening += delegate(object _, ContextMenuEventArgs e)
		{
			cm.Items.Clear();
			DynamicWallpaperPack? p = DynamicWallpaper.DynamicPack;
			if (p == null)
			{
				e.Handled = true;
				return;
			}
			MenuItem follow = new MenuItem { Header = I18n.L("跟随本机时间"), IsCheckable = true, IsChecked = !DynamicWallpaper.DynamicLocked };
			follow.Click += delegate
			{
				PageBase.Run(DynamicWallpaper.FollowTimeAsync, I18n.L("切换失败"));
			};
			cm.Items.Add(follow);
			cm.Items.Add(new Separator());
			for (int i = 0; i < p.Slots.Count; i++)
			{
				DynamicWallpaperSlot s = p.Slots[i];
				MenuItem mi = new MenuItem
				{
					Header = DynamicWallpaper.SlotLabel(s.Time) + "  " + DynamicWallpaperPack.FormatClock(s.Start),
					IsCheckable = true,
					IsChecked = DynamicWallpaper.DynamicLocked && i == DynamicWallpaper.DynamicIndex
				};
				string t = s.Time;
				mi.Click += delegate
				{
					PageBase.Run(() => DynamicWallpaper.LockSlotAsync(t), I18n.L("切换失败"));
				};
				cm.Items.Add(mi);
			}
			cm.Items.Add(new Separator());
			// 需求 4：按时间切换的壁纸可以改切换时间
			MenuItem times = new MenuItem { Header = I18n.L("调整时段时间…") };
			string packId = p.Id;
			times.Click += delegate
			{
				PageBase.Run(() => DynWallTimeDialog.ShowAsync(packId), I18n.L("保存失败"));
			};
			cm.Items.Add(times);
			MenuItem off = new MenuItem { Header = I18n.L("关闭动态壁纸") };
			off.Click += delegate
			{
				PageBase.Run(DynamicWallpaper.DisableAsync, I18n.L("切换失败"));
			};
			cm.Items.Add(off);
		};
		_zDynBtn = b;
		b.Loaded += (_, _) =>
		{
			DynamicWallpaper.DynamicChanged -= SyncDynWall;
			DynamicWallpaper.DynamicChanged += SyncDynWall;
			SyncDynWall();
		};
		b.Unloaded += (_, _) => DynamicWallpaper.DynamicChanged -= SyncDynWall;
		SyncDynWall();
		return b;
	}

	private void SyncDynWall()
	{
		string label = DynamicWallpaper.DynamicLabel();
		if (_zDynBtn != null)
		{
			_zDynBtnText.Text = label;
			_zDynBtn.Visibility = (label.Length > 0) ? Visibility.Visible : Visibility.Collapsed;
		}
		_zDynState.Text = (label.Length > 0) ? (I18n.L("正在使用：") + label) : I18n.L("按本机时间在 清晨 / 白天 / 黄昏 / 夜晚 之间自动渐变");
		if (_page.WallpaperDrawerOpen)
		{
			ZDynRender();
		}
	}

	// ————— 「更改壁纸」抽屉里的动态壁纸一栏 —————

	internal FrameworkElement BuildDynSection()
	{
		_zDynSection.Children.Clear();
		TextBlock h = ZText(I18n.L("动态壁纸"), 13.0, bold: true);
		h.Margin = new Thickness(4.0, 0.0, 0.0, 2.0);
		_zDynState.FontSize = 11.5;
		_zDynState.Foreground = ZInk3;
		_zDynState.TextWrapping = TextWrapping.Wrap;
		_zDynState.Margin = new Thickness(4.0, 0.0, 4.0, 8.0);
		Border next = _page.ZBarBtn(I18n.L("下一时段"), IcoArrow, 1, delegate
		{
			PageBase.Run(DynamicWallpaper.NextSlotAsync, I18n.L("切换失败"));
		});
		Border follow = _page.ZBarBtn(I18n.L("跟随时间"), IcoImage, 1, delegate
		{
			PageBase.Run(DynamicWallpaper.FollowTimeAsync, I18n.L("切换失败"));
		});
		follow.Margin = new Thickness(6.0, 0.0, 0.0, 0.0);
		StackPanel ctl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4.0, 0.0, 0.0, 8.0) };
		ctl.Children.Add(next);
		ctl.Children.Add(follow);
		Border import = _page.ZBarBtn(I18n.L("导入动态壁纸文件夹"), IcoPlus, 1, ZDynImport);
		import.HorizontalAlignment = HorizontalAlignment.Stretch;
		import.Margin = new Thickness(4.0, 0.0, 4.0, 4.0);
		import.ToolTip = I18n.L("文件夹里放几张图，文件名带 晨/午/暮/夜（或 morning/noon/dusk/night）即可；也可以自带 pack.json 指定每段几点开始");
		TextBlock sep = ZText(I18n.L("静态壁纸"), 13.0, bold: true);
		sep.Margin = new Thickness(4.0, 10.0, 0.0, 6.0);
		_zDynSection.Children.Add(h);
		_zDynSection.Children.Add(_zDynState);
		_zDynSection.Children.Add(_zDynList);
		_zDynSection.Children.Add(ctl);
		_zDynSection.Children.Add(import);
		_zDynSection.Children.Add(sep);
		return _zDynSection;
	}

	internal async void ZDynRender()
	{
		List<DynamicWallpaperPack> packs = await Task.Run(() => DynamicWallpaper.ListPacks());
		_zDynList.Children.Clear();
		string cur = DynamicWallpaper.DynamicPack?.Id ?? "";
		foreach (DynamicWallpaperPack p in packs)
		{
			_zDynList.Children.Add(ZDynTile(p, string.Equals(p.Id, cur, StringComparison.OrdinalIgnoreCase)));
		}
		SyncDynStateOnly();
	}

	private void SyncDynStateOnly()
	{
		string label = DynamicWallpaper.DynamicLabel();
		_zDynState.Text = (label.Length > 0) ? (I18n.L("正在使用：") + label) : I18n.L("按本机时间在 清晨 / 白天 / 黄昏 / 夜晚 之间自动渐变");
	}

	private FrameworkElement ZDynTile(DynamicWallpaperPack p, bool current)
	{
		Grid g = new Grid { Width = 148.0, Height = 84.0 };
		g.Children.Add(new Rectangle { Fill = ZSc(255, 0x1B, 0x22, 0x30) });
		ImageSource? src = ZWpThumb(DynamicWallpaper.ThumbPath(p));
		if (src != null)
		{
			g.Children.Add(new Image { Source = src, Stretch = Stretch.UniformToFill });
		}
		Border tag = new Border
		{
			CornerRadius = new CornerRadius(4.0),
			Padding = new Thickness(5.0, 1.0, 5.0, 1.0),
			Background = ZSc(170, 0, 0, 0),
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(6.0),
			Child = ZText(I18n.L("{0} 个时段", p.Slots.Count), 10.5)
		};
		tag.SetValue(TextElement.ForegroundProperty, W100);
		g.Children.Add(tag);
		if (current)
		{
			Border badge = new Border
			{
				CornerRadius = new CornerRadius(4.0),
				Padding = new Thickness(5.0, 1.0, 5.0, 1.0),
				Background = _page.AccentA(255),
				HorizontalAlignment = HorizontalAlignment.Right,
				VerticalAlignment = VerticalAlignment.Top,
				Margin = new Thickness(6.0),
				Child = ZText(I18n.L("当前"), 10.5, bold: true)
			};
			badge.SetValue(TextElement.ForegroundProperty, W100);
			g.Children.Add(badge);
		}
		Border frame = new Border
		{
			CornerRadius = new CornerRadius(8.0),
			ClipToBounds = true,
			BorderThickness = new Thickness(2.0),
			BorderBrush = current ? _page.AccentA(255) : Brushes.Transparent,
			Child = g
		};
		TextBlock name = ZText(p.DisplayName(DynamicWallpaper.English), 12.0);
		name.Foreground = current ? ZInk : ZInk2;
		name.TextTrimming = TextTrimming.CharacterEllipsis;
		name.Margin = new Thickness(2.0, 4.0, 2.0, 0.0);
		name.MaxWidth = 148.0;
		StackPanel cell = new StackPanel { Width = 148.0, Margin = new Thickness(4.0, 0.0, 4.0, 10.0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
		cell.ToolTip = string.Join("\n", p.Slots.ConvertAll((DynamicWallpaperSlot s) => DynamicWallpaperPack.FormatClock(s.Start) + "  " + DynamicWallpaper.SlotLabel(s.Time)));
		cell.Children.Add(new Border { CornerRadius = new CornerRadius(7.0), Child = frame });
		cell.Children.Add(name);
		cell.MouseEnter += delegate
		{
			if (!current)
			{
				frame.BorderBrush = _page.AccentA(120);
			}
		};
		cell.MouseLeave += delegate
		{
			frame.BorderBrush = current ? _page.AccentA(255) : Brushes.Transparent;
		};
		string id = p.Id;
		cell.MouseLeftButtonUp += async delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true;
			try
			{
				await DynamicWallpaper.EnableAsync(id);
				_page.ZToast(I18n.L("已换成动态壁纸，会跟着本机时间变化"));
			}
			catch (Exception ex)
			{
				_page.ZToast(I18n.L("壁纸没能应用：") + ex.Message);
			}
			_page.ZoneRenderWallpapers();
		};
		if (!DynamicWallpaper.IsBuiltin(id))
		{
			ContextMenu cm = new ContextMenu();
			MenuItem open = new MenuItem { Header = I18n.L("打开所在文件夹") };
			open.Click += delegate
			{
				try
				{
					System.Diagnostics.Process.Start("explorer.exe", "\"" + p.Dir + "\"");
				}
				catch
				{
				}
			};
			MenuItem del = new MenuItem { Header = I18n.L("删除这套动态壁纸") };
			del.Click += async delegate
			{
				if (!(await Dlg.Ask(I18n.L("删除这套动态壁纸？"), Ui.Small(p.DisplayName(DynamicWallpaper.English)).Wrap(), I18n.L("删除"), I18n.L("算了"), danger: true, 380.0)))
				{
					return;
				}
				try
				{
					if (current)
					{
						await DynamicWallpaper.DisableAsync();
					}
					DynamicWallpaper.DeleteUserPack(id);
					_page.ZToast(I18n.L("已删除"));
				}
				catch (Exception ex)
				{
					_page.ZToast(I18n.L("删除失败：") + ex.Message);
				}
				_page.ZoneRenderWallpapers();
			};
			cm.Items.Add(open);
			cm.Items.Add(del);
			cell.ContextMenu = cm;
		}
		return cell;
	}

	private async void ZDynImport()
	{
		string? folder = Dlg.PickFolder(I18n.L("选择放着各时段图片的文件夹"));
		if (string.IsNullOrEmpty(folder))
		{
			return;
		}
		string err = "";
		string? id = await Task.Run(() => DynamicWallpaper.ImportFolder(folder!, out err));
		if (id == null)
		{
			_page.ZToast(I18n.L("没能导入：") + err);
			return;
		}
		try
		{
			await DynamicWallpaper.EnableAsync(id);
			_page.ZToast(I18n.L("已导入并换上，会跟着本机时间变化"));
		}
		catch (Exception ex)
		{
			_page.ZToast(I18n.L("壁纸没能应用：") + ex.Message);
		}
		_page.ZoneRenderWallpapers();
	}
}
