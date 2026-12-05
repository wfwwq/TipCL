// 壁纸下可读性（需求 1.2：「把整个程序都审一遍」）。
// 根因：卡片是实底，但有几类文字直接压在壁纸上（设置左侧导航、设置组标题、实例库右栏头部……），
// 用的是给浅灰底设计的 B.Ink / B.InkSoft / B.InkMuted，壁纸一花就看不清。
// 统一做法：这些「卡片外的文字」外面套一块底板——没壁纸时完全透明、不占位（逐像素不变）；
// 有壁纸时换成 B.GlassStrong 玻璃底 + 圆角，并用负外边距抵消内边距，内容位置不动。
// 壁纸开关 / 换图时（Wallpaper.ActiveChanged）自动切换；元素卸载时退订，避免静态事件拖住页面。
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TipCL.Services;

public static class WallSafe
{
	/// <summary>给 <paramref name="child"/> 套一块「有壁纸才出现」的玻璃底板。</summary>
	public static Border Plate(UIElement child, double pad = 6.0, double radius = 10.0, Thickness baseMargin = default(Thickness))
	{
		Border plate = new Border
		{
			Child = child,
			CornerRadius = new CornerRadius(radius),
			Background = Brushes.Transparent,
			SnapsToDevicePixels = true
		};
		if (child is FrameworkElement fe)
		{
			plate.HorizontalAlignment = fe.HorizontalAlignment;
			plate.VerticalAlignment = fe.VerticalAlignment;
		}
		Track(plate, delegate(bool on)
		{
			if (on)
			{
				plate.SetResourceReference(Border.BackgroundProperty, "B.GlassStrong");
				plate.Padding = new Thickness(pad);
				plate.Margin = new Thickness(baseMargin.Left - pad, baseMargin.Top - pad, baseMargin.Right - pad, baseMargin.Bottom - pad);
			}
			else
			{
				plate.Background = Brushes.Transparent;
				plate.Padding = new Thickness(0.0);
				plate.Margin = baseMargin;
			}
		});
		return plate;
	}

	/// <summary>立即按当前壁纸状态调用一次 <paramref name="sync"/>，之后壁纸变化时再调；元素卸载时自动退订。</summary>
	public static void Track(FrameworkElement el, Action<bool> sync)
	{
		Action handler = delegate
		{
			el.Dispatcher.BeginInvoke((Action)delegate
			{
				sync(Wallpaper.Active);
			});
		};
		bool subscribed = false;
		void Sub()
		{
			if (subscribed) return;
			Wallpaper.ActiveChanged += handler;
			subscribed = true;
		}
		el.Loaded += delegate
		{
			Sub();
			sync(Wallpaper.Active);
		};
		el.Unloaded += delegate
		{
			Wallpaper.ActiveChanged -= handler;
			subscribed = false;
		};
		sync(Wallpaper.Active);
	}
}
