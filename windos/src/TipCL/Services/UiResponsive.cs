// 工具栏窗口自适配（需求：默认窗口下「实例详情」旁的按钮被裁一半）。
// 原来的写法是一行 Grid「Auto,Auto,*,Auto…」：窗口窄时 * 列先被压到 0，剩下的 Auto 列放不下也不换行，
// 最右边的按钮就被裁掉。这里统一换成「靠右的 WrapPanel + 按宽度分档」：
//   宽 ≥ compactBelow：图标 + 文字；窄于它：只留图标（文字进 ToolTip）；再放不下：WrapPanel 自动换到下一行。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace TipCL.Services;

public static class UiResponsive
{
	/// <summary>
	/// 把一组动作控件放进靠右、可换行的 WrapPanel。<paramref name="measureOn"/> 的宽度小于
	/// <paramref name="compactBelow"/> 时，图文按钮只显示图标。
	/// </summary>
	public static WrapPanel Bar(FrameworkElement measureOn, double compactBelow, params UIElement?[] items)
	{
		WrapPanel bar = new WrapPanel
		{
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Center
		};
		List<Button> buttons = new List<Button>();
		foreach (UIElement? item in items)
		{
			if (item == null) continue;
			if (item is FrameworkElement fe)
			{
				fe.Margin = new Thickness(8.0, 2.0, 0.0, 2.0);
				fe.VerticalAlignment = VerticalAlignment.Center;
			}
			if (item is Button b) buttons.Add(b);
			bar.Children.Add(item);
		}
		void Sync(double width)
		{
			if (width <= 0.0) return;
			bool compact = width < compactBelow;
			foreach (Button b in buttons) SetIconOnly(b, compact);
		}
		measureOn.SizeChanged += delegate(object _, SizeChangedEventArgs e)
		{
			if (e.WidthChanged) Sync(e.NewSize.Width);
		};
		measureOn.Loaded += delegate
		{
			Sync(measureOn.ActualWidth);
		};
		return bar;
	}

	/// <summary>
	/// Ui.Btn(text, kind, click, glyph) 的内容是 H(6, Glyph, Txt)：只留图标时把文字收起来，文字挪进 ToolTip。
	/// 不是图文按钮时什么也不做。
	/// </summary>
	public static void SetIconOnly(Button button, bool iconOnly)
	{
		if (!(button.Content is Panel panel) || panel.Children.Count < 2) return;
		if (!(panel.Children[panel.Children.Count - 1] is TextBlock text)) return;
		text.Visibility = iconOnly ? Visibility.Collapsed : Visibility.Visible;
		if (iconOnly)
		{
			if (button.ToolTip == null || button.ToolTip as string == text.Text) button.ToolTip = text.Text;
		}
		else if (button.ToolTip as string == text.Text)
		{
			button.ClearValue(FrameworkElement.ToolTipProperty);
		}
	}
}
