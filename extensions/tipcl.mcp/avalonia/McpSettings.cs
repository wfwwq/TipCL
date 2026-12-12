// AI-engine-mcp:设置 → AI 助手 → MCP Server 一行(开关 + 端口 + 状态 + 复制地址)。
// 对位 Windows 版 SettingsPage.cs:1070-1100 的 MCP Server 开关(状态文案「未开启 / 启动失败：… / 地址」照搬);
// 参考版只有开关、端口要手改 mcp_server.json,Linux 侧把端口也放到这一行(同一个文件、同一个键,默认 25585)。
using System;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;

namespace TipCL.App.Pages.Settings;

public sealed class McpSettings : Border
{
    public McpSettings()
    {
        TipCL.Core.Plugins.ServiceLifetime.Mcp.Connected = () => McpServer.Running;
        TipCL.App.Common.Ai.McpServerHost.Init();
        Child = UiClass.Card(UiClass.V(8,
            UiClass.Field("127.0.0.1", BuildMcpRow(), McpReader.Label(
                "仅本次启动有效。外部工具只能查询游戏列表，每次读取都要确认。",
                "Off after restart. Each read of a game list needs your permission.")),
            BuildReader()));
    }

    /// <summary>MCP Server 一行:开关落 mcp_server.json 的 enabled,端口落 port(与参考版同名同默认值)。</summary>
    private Control BuildMcpRow()
    {
        (bool enabled, int port) = McpServer.LoadPrefs();
        var status = UiClass.Small("");
        var portBox = UiClass.Input(McpServer.DefaultPort.ToString(), port.ToString(), 90);
        bool syncing = false;
        CheckBox sw = null!;
        void Render()
        {
            void Apply()
            {
                syncing = true;
                sw.IsChecked = McpServer.Running;
                syncing = false;
                status.Text = McpServer.Running
                    ? McpServer.Url
                    : (string.IsNullOrEmpty(McpServer.LastError) ? I18nCore.Tr("未开启") : I18nCore.Tr("启动失败：") + McpServer.LastError);
            }
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Apply();
            else Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
        }
        sw = UiClass.Switch(enabled && McpServer.Running, (_, _) =>
        {
            if (syncing) return;
            bool on = sw.IsChecked == true;
            bool running = McpServer.SetEnabled(on);
            if (on && !running)
                ToastHost.Show(I18nCore.Tr("MCP Server 启动失败"), McpServer.LastError, ToastKind.Warning);
            Render();
        });
        // AI-integration:给开关一个稳定的 Name,界面「全点一遍」测试(ClickSweepTests.SideEffectNames)靠它跳过,免得测试进程占用 25585
        sw.Name = "McpServerSwitch";
        var applyPort = UiClass.Btn(I18nCore.Tr("应用端口"), BtnKind.Chip, (_, _) =>
        {
            if (!int.TryParse((portBox.Text ?? "").Trim(), out int p) || !McpServer.SetPort(p))
            {
                ToastHost.Show(I18nCore.Tr("端口无效"), I18nCore.Tr("端口要在 1–65535 之间"), ToastKind.Warning);
                return;
            }
            Render();
        });
        var copy = UiClass.Btn(I18nCore.Tr("复制地址"), BtnKind.Chip, async (_, _) =>
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clip != null)
                await clip.SetTextAsync(McpServer.Url);
            ToastHost.Show(I18nCore.Tr("已复制"), McpServer.Url, ToastKind.Success);
        });
        Action onState = Render;
        AttachedToVisualTree += (_, _) => { McpServer.StateChanged -= onState; McpServer.StateChanged += onState; Render(); };
        DetachedFromVisualTree += (_, _) => McpServer.StateChanged -= onState;
        Render();
        return UiClass.V(4, UiClass.H(8, sw, portBox, applyPort, copy), status.Wrap());
    }

    private Control BuildReader()
    {
        var address = UiClass.Input("https://example.com/mcp", "", 260);
        var list = UiClass.Combo(McpReader.Lists, "list_instances", 190);
        var output = UiClass.Muted("");
        output.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
        var read = UiClass.Btn(McpReader.Label("读取一次", "Read once"), BtnKind.Chip);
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
        return UiClass.Field("MCP · HTTPS", UiClass.V(4, address, UiClass.H(8, list, read), output),
            McpReader.Label("仅查询受信任的公开服务。地址不保存，结果不发送给 AI。",
                "Use a trusted public server. The address is not saved and results stay out of AI chats."));
    }
}
