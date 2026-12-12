// 插件 API v2 §1.1（ui.action 动作槽）的界面侧用例：
// 存档管理的世界行渲染出插件动作按钮（manifest contributes.actions + ui.actions.register 两条来源），
// 按 order 排序；点击真的发起 ui.action 通知（带 instance/version/gameDir/world/worldDir）；
// 插件停用后按钮从已打开的面板上消失。
//
// 动作通知在门面出口（PluginRuntime.ActionSink）截获：点击链路与生产同一条
// SavesDialog → PluginRuntime.DispatchAction，宿主投递本身在 Core 的真 Node 用例里验。
// 面板走 Dlg.Panel，和 DlgCloseTests 同挂「TipCL 真机交互回归」串行集合。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Version;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using Xunit.Abstractions;
using PluginRuntime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public class SavesPluginActionTests : IDisposable
{
    private const string World = "插件动作测试世界";

    private readonly ITestOutputHelper _out;
    private readonly string _inst = "pa-" + Guid.NewGuid().ToString("N").Substring(0, 8);
    private readonly string _id = "act-ui-" + Guid.NewGuid().ToString("N").Substring(0, 6);
    private readonly PluginDirs _dirs = new();

    public SavesPluginActionTests(ITestOutputHelper output)
    {
        _out = output;
    }

    public void Dispose()
    {
        PluginRuntime.ActionSink = null;
        PluginActions.UnregisterPlugin(_id);
        PluginRuntime.Host.StateStore.Remove(_id);
        TestApp.Run(() =>
        {
            try { InProcessApi.Instance.CallAsync<object>("delete_instance", new { name = _inst }).GetAwaiter().GetResult(); } catch (Exception) { }
        });
        try { Directory.Delete(_dirs.PluginDir(_id), recursive: true); } catch (Exception) { }
        try { Directory.Delete(_dirs.DataDir(_id), recursive: true); } catch (Exception) { }
    }

    private void WritePlugin()
    {
        PluginRuntime.Host.StateStore.Update(_id, r => r.Enabled = true);
        string dir = _dirs.PluginDir(_id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
            "{\"id\":\"" + _id + "\",\"name\":\"动作按钮测试\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"main.js\"," +
            "\"permissions\":[\"ui\"],\"contributes\":{\"actions\":[" +
            "{\"id\":\"manifest-open\",\"slot\":\"saves.world.row\",\"label\":\"清单入口\",\"order\":3}]}}");
        File.WriteAllText(Path.Combine(dir, "main.js"), "module.exports = { apply() {} };");
    }

    /// <summary>真插件：apply 里运行时注册动作，点击时把收到的 ui.action 写到 data/action.json。</summary>
    private void WriteNodePlugin()
    {
        string dir = _dirs.PluginDir(_id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
            "{\"id\":\"" + _id + "\",\"name\":\"动作按钮测试\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"main.js\"," +
            "\"permissions\":[\"ui\"]}");
        File.WriteAllText(Path.Combine(dir, "package.json"), "{\"name\":\"" + _id + "\",\"version\":\"1.0.0\"}");
        File.WriteAllText(Path.Combine(dir, "main.js"),
            "const fs = require('node:fs');\n" +
            "module.exports = { apply(ctx) {\n" +
            "  ctx.ui.actions.register({ id: 'node-open', slot: 'saves.world.row', label: '真插件入口', order: 4 });\n" +
            "  ctx.ui.onAction((e) => { fs.writeFileSync(ctx.paths.data + '/action.json', JSON.stringify(e)); });\n" +
            "} };\n");
    }

    private sealed class Host : IDisposable
    {
        private readonly TopLevel? _prevToast;
        private readonly Window? _prevDlg;

        public Window Window { get; }

        public Host()
        {
            _prevToast = ToastHost.Owner;
            _prevDlg = Dlg.Owner;
            Window = new Window { Width = 420, Height = 260, Content = new Border() };
            Window.Show();
            ToastHost.Owner = Window;
            Dlg.Owner = Window;
        }

        public void Dispose()
        {
            foreach (Window w in Window.OwnedWindows.ToList())
            {
                try { w.Close(); } catch (Exception) { }
            }
            try { Window.Close(); } catch (Exception) { }
            ToastHost.Owner = _prevToast;
            Dlg.Owner = _prevDlg;
        }
    }

    private static async Task<bool> PumpAsync(Func<bool> ready, int timeoutMs = 8000)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < end)
        {
            if (ready()) return true;
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        return ready();
    }

    private static List<Button> Buttons(Window w)
        => w.GetVisualDescendants().OfType<Button>()
            .Concat(w.GetLogicalDescendants().OfType<Button>())
            .ToList();

    [Fact]
    public Task WorldRowShowsActionButtonsAndClickSendsUiAction() => TestApp.RunAsync(async () =>
    {
        await InProcessApi.Instance.CallAsync<object>("create_instance", new { name = _inst });
        string instPath = Instances.GetInstancePath(_inst);
        string worldDir = Path.Combine(instPath, "saves", World);
        Directory.CreateDirectory(worldDir);
        WritePlugin();

        // 运行时注册路径（契约 §1.1 的 ui.actions.register）：order=9，排在清单声明（order=3）之后。
        PluginRuntime.Host.Runtime.Api.Handle(_id, "ui.actions.register", PyDict.Of("action", PyDict.Of(
            "id", "runtime-open", "slot", "saves.world.row", "label", "运行时入口", "order", 9L)));

        using Host host = new Host();
        List<(string Plugin, string Action, string Slot, PyDict Context)> seen = new();
        PluginRuntime.ActionSink = (plugin, action, slot, context) =>
        {
            lock (seen)
            {
                seen.Add((plugin, action, slot, context));
            }
        };

        Task panel = SavesDialog.ShowAsync(_inst, "");
        Window? dlg = null;
        try
        {
            Assert.True(await PumpAsync(() =>
            {
                dlg = host.Window.OwnedWindows.FirstOrDefault();
                return dlg != null;
            }), "存档管理面板没打开");

            Button? manifestBtn = null;
            Button? runtimeBtn = null;
            Assert.True(await PumpAsync(() =>
            {
                List<Button> buttons = Buttons(dlg!);
                manifestBtn = buttons.FirstOrDefault(b => b.Name == "PluginAction_" + _id + "_manifest-open");
                runtimeBtn = buttons.FirstOrDefault(b => b.Name == "PluginAction_" + _id + "_runtime-open");
                return manifestBtn != null && runtimeBtn != null;
            }), "世界行没有渲染插件动作按钮");

            // 排序：order 3 的清单动作在 order 9 的运行时动作前面（同一个按钮条里）
            var strip = (StackPanel)runtimeBtn!.Parent!;
            Assert.True(strip.Children.IndexOf(manifestBtn!) < strip.Children.IndexOf(runtimeBtn), "动作按钮没有按 order 排序");

            runtimeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Single(seen);
            (string plugin, string action, string slot, PyDict context) = seen[0];
            _out.WriteLine("world row buttons = " + string.Join(", ",
                Buttons(dlg!).Where(b => b.Name?.StartsWith("PluginAction_" + _id) == true).Select(b => b.Name).OrderBy(x => x, StringComparer.Ordinal)));
            _out.WriteLine("clicked -> dispatched ui.action = " + PyJson.Dumps(PyDict.Of(
                "plugin", plugin, "action", action, "slot", slot, "context", context)));
            Assert.Equal(_id, plugin);
            Assert.Equal("runtime-open", action);
            Assert.Equal(PluginActions.SavesWorldRow, slot);
            Assert.Equal(_inst, Py.S(context.Get("instance")));
            Assert.Equal("", Py.S(context.Get("version")));
            Assert.Equal(World, Py.S(context.Get("world")));
            Assert.Equal(Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(Py.S(context.Get("worldDir"))).TrimEnd(Path.DirectorySeparatorChar));
            Assert.Equal(Path.GetFullPath(instPath).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(Py.S(context.Get("gameDir"))).TrimEnd(Path.DirectorySeparatorChar));

            // 停用插件 → 面板上的按钮跟着消失（订阅 PluginRuntime.Changed 后重画世界行）
            PluginRuntime.SetEnabled(_id, false);
            Assert.True(await PumpAsync(() => !Buttons(dlg!).Any(b => b.Name == "PluginAction_" + _id + "_runtime-open")),
                "插件停用后按钮没有消失");
        }
        finally
        {
            dlg?.Close();
            try { await Task.WhenAny(panel, Task.Delay(5000)); } catch (Exception) { }
        }
    });

    /// <summary>
    /// 真 Node 端到端：世界行渲染真插件注册的按钮 → 点击 → 插件 ctx.ui.onAction 收到 ui.action
    /// （插件把载荷写到数据目录的 action.json）。没有 Node 22+ 的机器跳过（与现有真 Node 用例同口径）。
    /// </summary>
    [Fact]
    public Task WorldRowClickReachesRunningPlugin() => TestApp.RunAsync(async () =>
    {
        NodeRuntime.NodeInfo? node = NodeRuntime.Locate(_dirs);
        if (node == null)
        {
            return;
        }
        await InProcessApi.Instance.CallAsync<object>("create_instance", new { name = _inst });
        string instPath = Instances.GetInstancePath(_inst);
        string worldDir = Path.Combine(instPath, "saves", World);
        Directory.CreateDirectory(worldDir);
        WriteNodePlugin();

        using Host host = new Host();
        Task panel = Task.CompletedTask;
        Window? dlg = null;
        try
        {
            PyDict started = PluginRuntime.Start(_id);
            Assert.True(Py.Truthy(started.Get("ok")), Py.S(started.Get("error")));
            Assert.True(await PumpAsync(() => PluginRuntime.ActionsForSlot(PluginActions.SavesWorldRow)
                .Any(r => Py.S(r.Get("plugin")) == _id && Py.S(r.Get("id")) == "node-open")), "运行时动作没进动作表");
            Assert.Contains(PluginActions.ForSlot(PluginActions.SavesWorldRow), e => e.Plugin == _id && e.Id == "node-open");

            panel = SavesDialog.ShowAsync(_inst, "");
            Assert.True(await PumpAsync(() =>
            {
                dlg = host.Window.OwnedWindows.FirstOrDefault();
                return dlg != null;
            }), "存档管理面板没打开");

            Button? btn = null;
            Assert.True(await PumpAsync(() =>
            {
                btn = Buttons(dlg!).FirstOrDefault(b => b.Name == "PluginAction_" + _id + "_node-open");
                return btn != null;
            }), "世界行没有渲染真插件的动作按钮");

            btn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            _out.WriteLine("world row button = " + btn.Name);
            string marker = Path.Combine(_dirs.DataDir(_id), "action.json");
            Assert.True(await PumpAsync(() => File.Exists(marker)), "插件没有收到 ui.action");
            PyDict got = (PyDict)PyJson.Loads(File.ReadAllText(marker));
            _out.WriteLine("plugin received = " + PyJson.Dumps(got));
            Assert.Equal("ui.action", Py.S(got.Get("type")));
            Assert.Equal("node-open", Py.S(got.Get("action")));
            Assert.Equal(PluginActions.SavesWorldRow, Py.S(got.Get("slot")));
            PyDict received = (PyDict)got.Get("context");
            Assert.Equal(_inst, Py.S(received.Get("instance")));
            Assert.Equal("", Py.S(received.Get("version")));
            Assert.Equal(World, Py.S(received.Get("world")));
            Assert.Equal(Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(Py.S(received.Get("worldDir"))).TrimEnd(Path.DirectorySeparatorChar));
            Assert.Equal(Path.GetFullPath(instPath).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(Py.S(received.Get("gameDir"))).TrimEnd(Path.DirectorySeparatorChar));
        }
        finally
        {
            dlg?.Close();
            try { await Task.WhenAny(panel, Task.Delay(5000)); } catch (Exception) { }
            try { PluginRuntime.Stop(_id); } catch (Exception) { }
            try { PluginRuntime.Host.Runtime.ShutdownHost(); } catch (Exception) { }
        }
    });
}
