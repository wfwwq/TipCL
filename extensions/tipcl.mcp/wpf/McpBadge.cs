using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TipCL.Services;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Pages;

public sealed class McpBadge : Border
{
	private readonly Border _mcpBadge;
	private readonly TextBlock _mcpText = Ui.Txt("", 11.5, bold: false, "B.InkMuted");

	public McpBadge()
	{
		Border mcpDot = new Border
		{
			Width = 7.0,
			Height = 7.0,
			CornerRadius = new CornerRadius(999.0)
		};
		mcpDot.SetResourceReference(Border.BackgroundProperty, "B.Ok");
		_mcpText.TextTrimming = TextTrimming.CharacterEllipsis;
		_mcpBadge = new Border
		{
			Margin = new Thickness(10.0, 0.0, 0.0, 0.0),
			Child = Ui.H(5.0, mcpDot.VCenter(), _mcpText.VCenter()),
			Visibility = Visibility.Collapsed,
			Background = Brushes.Transparent
		};
		Child = _mcpBadge;
		Loaded += (_, _) =>
		{
			McpServer.StateChanged += Changed;
			McpServer.ToolCalled += Called;
			SyncMcp();
		};
		Unloaded += (_, _) =>
		{
			McpServer.StateChanged -= Changed;
			McpServer.ToolCalled -= Called;
		};
	}

	private void Changed() => Dispatcher.BeginInvoke((Action)SyncMcp);
	private void Called(string name, DateTime at) => Changed();

	private void SyncMcp()
	{
		bool running = McpServer.Running;
		_mcpBadge.Visibility = ((!running) ? Visibility.Collapsed : Visibility.Visible);
		if (!running)
		{
			return;
		}
		string last = McpServer.LastTool;
		_mcpText.Text = (last.Length > 0) ? I18n.L("MCP 已开启 · {0} {1}", last, McpServer.LastToolAt.ToString("HH:mm")) : I18n.L("MCP 已开启");
		string tip = I18n.L("MCP Server 地址：{0}", McpServer.Url);
		if (last.Length > 0)
		{
			tip = tip + "\n" + I18n.L("最近一次外部调用：{0}（{1}）", last, McpServer.LastToolAt.ToString("yyyy-MM-dd HH:mm:ss"));
		}
		_mcpBadge.ToolTip = tip;
	}
}
