using System;
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Pages;

public sealed class McpSettings : Border
{
	private static bool _initialized;

	public McpSettings()
	{
		TipCL.Core.Plugins.ServiceLifetime.Mcp.Connected = () => McpServer.Running;
		McpServer.Backend = BridgeHost.LocalBackend;
		if (!_initialized)
		{
			McpConfirmUi.Install();
			Application.Current.Exit += (_, _) => McpServer.Stop();
			_initialized = true;
		}
		Child = Ui.Card(Ui.V(8, BuildMcpField(), BuildReader()));
	}

	private Grid BuildMcpField()
	{
		TextBlock status = Ui.Muted("");
		CheckBox sw = null;
		void Refresh()
		{
			status.Text = TipCL.Core.Launcher.Ai.McpServer.Running ? TipCL.Core.Launcher.Ai.McpServer.Url : (string.IsNullOrEmpty(TipCL.Core.Launcher.Ai.McpServer.LastError) ? I18n.L("未开启") : I18n.L("启动失败：") + TipCL.Core.Launcher.Ai.McpServer.LastError);
		}
		sw = Ui.Switch(TipCL.Core.Launcher.Ai.McpServer.Enabled && TipCL.Core.Launcher.Ai.McpServer.Running, delegate
		{
			bool on = sw.IsChecked == true;
			if (on) McpServer.Backend = BridgeHost.LocalBackend;
			bool running = TipCL.Core.Launcher.Ai.McpServer.SetEnabled(on);
			if (on && !running)
			{
				sw.IsChecked = false;
			}
			Refresh();
		});
		Button copy = Ui.Btn(I18n.L("复制地址"), BtnKind.Chip, delegate
		{
			try
			{
				Clipboard.SetText(TipCL.Core.Launcher.Ai.McpServer.Url);
			}
			catch (Exception)
			{
			}
		});
		Refresh();
		return Ui.Field("MCP Server", Ui.H(8.0, sw, copy.VCenter(), status.VCenter()), I18n.L("仅本次启动有效。只监听 127.0.0.1，外部工具只能查游戏列表，每次读取都要确认"));
	}

	private Grid BuildReader()
	{
		var address = Ui.Input("https://example.com/mcp", "", 260);
		var list = Ui.Combo(McpReader.Lists, "list_instances", 190);
		var output = Ui.Muted("");
		output.TextWrapping = TextWrapping.Wrap;
		var read = Ui.Btn(McpReader.Label("读取一次", "Read once"), BtnKind.Chip);
		read.Name = "McpReaderButton";
		read.Click += async (_, _) =>
		{
			using var activity = TipCL.Core.Plugins.ServiceLifetime.Mcp.Enter();
			read.IsEnabled = false;
			try
			{
				var reader = new McpReader();
				output.Text = await reader.ReadAsync((address.Text ?? "").Trim(),
					list.SelectedItem as string ?? "", body => Dlg.Confirm(
						McpReader.Label("允许本次 HTTPS 请求？", "Allow this HTTPS request?"), body,
						McpReader.Label("允许这一次", "Allow once"), McpReader.Label("拒绝", "Deny"), danger: true));
			}
			finally { read.IsEnabled = true; }
		};
		return Ui.Field("MCP · HTTPS", Ui.V(4, address, Ui.H(8, list, read), output),
			McpReader.Label("仅查询受信任的公开服务。地址不保存，结果不发送给 AI。",
				"Use a trusted public server. The address is not saved and results stay out of AI chats."));
	}
}
