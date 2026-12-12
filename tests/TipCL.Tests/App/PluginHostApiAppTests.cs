// 插件宿主 API 的 App 侧接线用例：
//   · PluginLauncherBackend —— 白名单 → IApi 的映射（用记录的假 IApi，不起真后端）；
//   · PluginUiBackend —— 真的开无头对话框 / 真的走 Toast 图层 / 真的调 ShellOpen（测试钩子吞掉）；
//   · PluginHostBridge.Init —— 把两个后端注入 Core 的 PluginHostApi。
//
// 对话框用例与 DlgCloseTests 挂在同一个串行集合（Dlg.Owner / AnyOpen 是进程级静态状态）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Common.Launch;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;
using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

/// <summary>记录调用、按脚本应答的 IApi。</summary>
internal sealed class RecordingApi : IApi
{
    public readonly List<(string Method, PyDict Args)> Calls = new();
    public readonly Dictionary<string, Func<PyDict, object?>> Answers = new(StringComparer.Ordinal);
    public bool ThrowOnCall;

#pragma warning disable CS0067
    public event Action<ApiEvent>? BridgeEvent;
#pragma warning restore CS0067

    public void RaiseEvent(ApiEvent ev) { }

    public bool CancelTask(string taskId) => false;

    public Task<TaskRow> StartTaskAsync(string title, Func<TaskProgress, CancellationToken, Task> work, CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
    {
        PyDict dict = args as PyDict ?? (args == null ? new PyDict() : ToDict(args));
        Calls.Add((method, dict));
        if (ThrowOnCall)
        {
            throw new InvalidOperationException("后端炸了");
        }
        object? answer = Answers.TryGetValue(method, out var f) ? f(dict) : null;
        if (answer is T typed)
        {
            return Task.FromResult<T?>(typed);
        }
        if (answer == null)
        {
            return Task.FromResult<T?>(default);
        }
        return Task.FromResult<T?>((T)answer);
    }

    public Task<T?> TryCallAsync<T>(string method, T? fallback = default, object? args = null, CancellationToken ct = default)
        => Task.FromResult(fallback);

    private static PyDict ToDict(object o)
    {
        PyDict d = new PyDict();
        foreach (var p in o.GetType().GetProperties())
        {
            d[p.Name] = p.GetValue(o);
        }
        return d;
    }
}

[Collection("TipCL 真机交互回归")]
public class PluginHostApiAppTests
{
    // ───────────────────────────── launcher 后端 ─────────────────────────────

    [Fact]
    public void LauncherBackendMapsWhitelistToApi()
    {
        RecordingApi api = new RecordingApi();
        PluginLauncherBackend backend = new PluginLauncherBackend(api);
        foreach (string method in PluginHostApi.LauncherMethods)
        {
            Assert.True(backend.Supports(method), "白名单方法没接上：" + method);
        }
        Assert.False(backend.Supports("plugins_list"));
        Assert.False(backend.Supports("shutdown"));

        api.Answers["get_instances"] = _ => Py.L(PyDict.Of("name", "甲"), PyDict.Of("name", "乙"));
        api.Answers["get_installed_versions"] = a => Py.L("1.20.1", "1.21");
        api.Answers["scan_official_versions"] = _ => Py.L("1.19.2");
        api.Answers["list_loader_versions"] = a => Py.L(PyDict.Of("id", "0.15.0"));
        api.Answers["get_installed_mod_entries"] = a => Py.L(PyDict.Of("file", "a.jar"));
        api.Answers["create_instance"] = a => PyDict.Of("name", a.Get("name"));
        api.Answers["delete_instance"] = a => PyDict.Of("ok", true);
        api.Answers["launch_game"] = a => PyDict.Of("task_id", "task-1");

        object? rows = backend.Call("list_instances", new PyDict());
        Assert.Equal("get_instances", api.Calls[0].Method);
        Assert.Equal(2, Py.ListOr(rows).Count);

        object? one = backend.Call("get_instance", PyDict.Of("name", "乙"));
        Assert.Equal("乙", Py.S(((PyDict)one!).Get("name")));

        Assert.Equal("1.20.1", Py.S(Py.ListOr(backend.Call("list_versions", PyDict.Of("instance", "甲")))[0]));
        Assert.Equal("get_installed_versions", api.Calls[^1].Method);
        Assert.Equal("甲", Py.S(api.Calls[^1].Args.Get("instance")));

        backend.Call("scan_official_versions", new PyDict());
        Assert.Equal("scan_official_versions", api.Calls[^1].Method);

        backend.Call("list_loader_versions", PyDict.Of("mc_version", "1.20.1", "loader", "fabric"));
        Assert.Equal("list_loader_versions", api.Calls[^1].Method);
        Assert.Equal("fabric", Py.S(api.Calls[^1].Args.Get("loader")));

        backend.Call("mods_list", PyDict.Of("instance", "甲", "version", "1.20.1"));
        Assert.Equal("get_installed_mod_entries", api.Calls[^1].Method);
        Assert.Equal("1.20.1", Py.S(api.Calls[^1].Args.Get("version")));

        backend.Call("create_instance", PyDict.Of("name", "新实例"));
        Assert.Equal("create_instance", api.Calls[^1].Method);
        Assert.Equal("新实例", Py.S(api.Calls[^1].Args.Get("name")));

        backend.Call("delete_instance", PyDict.Of("name", "旧实例"));
        Assert.Equal("delete_instance", api.Calls[^1].Method);
        Assert.Equal("旧实例", Py.S(api.Calls[^1].Args.Get("instance")));

        object? launched = backend.Call("launch_game", PyDict.Of("instance", "甲", "version", "1.20.1"));
        Assert.Equal("task-1", Py.S(((PyDict)launched!).Get("task_id")));
        Assert.Equal("launch_game", api.Calls[^1].Method);
    }

    [Fact]
    public void LauncherBackendRejectsUnknownInstanceAndMissingName()
    {
        RecordingApi api = new RecordingApi();
        api.Answers["get_instances"] = _ => Py.L(PyDict.Of("name", "甲"));
        PluginLauncherBackend backend = new PluginLauncherBackend(api);

        PluginRpcException missing = Assert.Throws<PluginRpcException>(() => backend.Call("get_instance", PyDict.Of("name", "不存在")));
        Assert.Equal("invalid_args", Py.S(missing.Code));

        PluginRpcException noName = Assert.Throws<PluginRpcException>(() => backend.Call("create_instance", new PyDict()));
        Assert.Equal("invalid_args", Py.S(noName.Code));
    }

    [Fact]
    public void LauncherBackendWrapsBackendFailures()
    {
        RecordingApi api = new RecordingApi { ThrowOnCall = true };
        PluginLauncherBackend backend = new PluginLauncherBackend(api);
        PluginRpcException ex = Assert.Throws<PluginRpcException>(() => backend.Call("list_instances", new PyDict()));
        Assert.Equal("launcher_error", Py.S(ex.Code));
        Assert.Contains("后端炸了", ex.Message);
    }

    // ───────────────────────────── ui 后端（无头真界面） ─────────────────────────────

    private sealed class Host : IDisposable
    {
        private readonly TopLevel? _prevToast;
        private readonly Window? _prevDlg;
        private readonly Action<string>? _prevShell;

        public Window Window { get; }

        public Host()
        {
            _prevToast = ToastHost.Owner;
            _prevDlg = Dlg.Owner;
            _prevShell = ShellOpen.Hook;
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
            ShellOpen.Hook = _prevShell;
        }
    }

    private static async Task<bool> PumpAsync(Func<bool> ready, int timeoutMs = 5000)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < end)
        {
            if (ready())
            {
                return true;
            }
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        return ready();
    }

    private static Button FindButton(Window dlg, string text)
    {
        Button? hit = dlg.GetVisualDescendants().OfType<Button>()
            .Concat(dlg.GetLogicalDescendants().OfType<Button>())
            .FirstOrDefault(b => string.Equals(b.Content as string, text, StringComparison.Ordinal));
        Assert.NotNull(hit);
        return hit!;
    }

    [Fact]
    public Task UiBackendToastShowsInOverlay() => TestApp.RunAsync(async () =>
    {
        using Host host = new Host();
        PluginUiBackend backend = new PluginUiBackend();
        var layer = Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(host.Window);
        Assert.NotNull(layer);
        int before = layer!.Children.Count;
        backend.Toast("p", "插件提示", "warning");

        bool shown = await PumpAsync(() => layer.Children.Count > before);
        Assert.True(shown, "Toast 没有进 OverlayLayer；children=" + layer.Children.Count);
    });

    [Fact]
    public Task UiBackendConfirmReturnsTrueWhenConfirmed() => TestApp.RunAsync(async () =>
    {
        using Host host = new Host();
        PluginUiBackend backend = new PluginUiBackend();
        Task<bool> call = Task.Run(() => backend.Confirm("p", PyDict.Of("title", "插件要确认", "text", "继续吗", "ok", "继续", "cancel", "算了")));

        Window? dlg = null;
        await PumpAsync(() =>
        {
            dlg = host.Window.OwnedWindows.FirstOrDefault();
            return dlg != null;
        });
        Assert.NotNull(dlg);
        FindButton(dlg!, "继续").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Assert.True(await call);
    });

    [Fact]
    public Task UiBackendConfirmReturnsFalseWhenCancelled() => TestApp.RunAsync(async () =>
    {
        using Host host = new Host();
        PluginUiBackend backend = new PluginUiBackend();
        Task<bool> call = Task.Run(() => backend.Confirm("p", PyDict.Of("title", "插件要确认", "text", "继续吗")));

        Window? dlg = null;
        await PumpAsync(() =>
        {
            dlg = host.Window.OwnedWindows.FirstOrDefault();
            return dlg != null;
        });
        Assert.NotNull(dlg);
        FindButton(dlg!, "取消").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Assert.False(await call);
    });

    [Fact]
    public Task UiBackendPromptReturnsTypedText() => TestApp.RunAsync(async () =>
    {
        using Host host = new Host();
        PluginUiBackend backend = new PluginUiBackend();
        Task<string?> call = Task.Run(() => backend.Prompt("p", PyDict.Of("title", "起个名字", "text", "实例名", "default", "默认", "placeholder", "写点什么")));

        Window? dlg = null;
        await PumpAsync(() =>
        {
            dlg = host.Window.OwnedWindows.FirstOrDefault();
            return dlg != null;
        });
        Assert.NotNull(dlg);
        TextBox box = dlg!.GetVisualDescendants().OfType<TextBox>().First();
        box.Text = "新名字";
        FindButton(dlg, "确定").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

        Assert.Equal("新名字", await call);
    });

    [Fact]
    public Task UiBackendOpenExternalUsesShellHook() => TestApp.RunAsync(() =>
    {
        string opened = "";
        ShellOpen.Hook = url => opened = url;
        try
        {
            new PluginUiBackend().OpenExternal("p", "https://example.com/x");
            Assert.Equal("https://example.com/x", opened);
        }
        finally
        {
            ShellOpen.Hook = null;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task UiBackendOpenPageDispatchesContributionAndRejectsUnknown() => TestApp.RunAsync(() =>
    {
        string id = "app-page-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        PluginDirs dirs = new PluginDirs();
        var installed = new PluginStateStore(dirs.StateFile);
        installed.Update(id, r => r.Enabled = true);
        string dir = dirs.PluginDir(id);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
            "{\"id\":\"" + id + "\",\"name\":\"t\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"i.js\"," +
            "\"permissions\":[\"ui\"],\"contributes\":{\"pages\":[{\"id\":\"dash\",\"view\":\"dash.html\",\"url\":\"https://example.com/dash\"}]}}");
        try
        {
            string opened = "";
            ShellOpen.Hook = url => opened = url;
            new PluginUiBackend().OpenPage(id, "dash");
            Assert.Equal("https://example.com/dash", opened);

            PluginRpcException ex = Assert.Throws<PluginRpcException>(() => new PluginUiBackend().OpenPage(id, "没有这页"));
            Assert.Equal("invalid_args", Py.S(ex.Code));
        }
        finally
        {
            ShellOpen.Hook = null;
            installed.Load();
            installed.Remove(id);
            try { Directory.Delete(dir, recursive: true); } catch (Exception) { }
        }
        return Task.CompletedTask;
    });

    // ───────────────────────────── 事件桥 ─────────────────────────────

    [Fact]
    public Task BridgeFeedsRealLauncherEvents() => TestApp.RunAsync(async () =>
    {
        PluginHostBridge.Init();
        List<(string Topic, object? Data)> seen = new();
        PluginHostBridge.Sink = (topic, data, only) =>
        {
            lock (seen)
            {
                seen.Add((topic, data));
            }
        };
        try
        {
            InProcessApi.Instance.RaiseEvent(new ApiEvent { Event = "game_started", Message = "实例A", Text = "1.20.1", Current = 4242 });
            InProcessApi.Instance.RaiseEvent(new ApiEvent { Event = "game_exited", Message = "实例A", Text = "1.20.1", Current = 4242 });
            InProcessApi.Instance.RaiseEvent(new ApiEvent { Event = "crash", TaskId = "task-1", Message = "崩了" });
            await PumpAsync(() => CountOf(seen, "game.started") == 1 && CountOf(seen, "game.exited") == 1 && CountOf(seen, "game.crash") == 1);

            PyDict started = DataOf(seen, "game.started");
            Assert.Equal("实例A", Py.S(started.Get("instance")));
            Assert.Equal("1.20.1", Py.S(started.Get("version")));
            Assert.Equal(4242L, Py.IntOr(started.Get("pid"), 0));

            // 任务：Added → task.added，进度 → task.progress，完成 → task.finished 只发一次
            TaskRow row = TaskStore.Add("task-" + Guid.NewGuid().ToString("N").Substring(0, 6), "装个模组");
            row.Status = "下载中";
            row.Progress = 42;
            TaskStore.Update(row);
            TaskStore.Finish(row, true, "装好了");
            TaskStore.Update(row);   // 完成后又有一次 Updated，不能重复发 task.finished
            await PumpAsync(() => CountOf(seen, "task.added") == 1 && CountOf(seen, "task.progress") >= 1 && CountOf(seen, "task.finished") == 1);
            Assert.Equal(1, CountOf(seen, "task.finished"));
            Assert.Equal(42.0, Py.Or(DataOf(seen, "task.progress").Get("progress"), 0.0));
            Assert.Equal(true, DataOf(seen, "task.finished").Get("success"));

            // 实例增删：新建一个实例目录 → ui_changed → instances.changed
            string name = "ev-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            string path = InstancesApi.EnsureInstance(name).path;
            try
            {
                InProcessApi.Instance.RaiseEvent(new ApiEvent { Event = "ui_changed" });
                await PumpAsync(() => CountOf(seen, "instances.changed") >= 1);
                PyDict diff = DataOf(seen, "instances.changed");
                Assert.Contains(name, Py.ListOr(diff.Get("added")).Select(Py.S));
            }
            finally
            {
                try { Directory.Delete(path, recursive: true); } catch (Exception) { }
            }

            // 主题 / 插件启停
            ThemeService.Apply(null, "default");
            await PumpAsync(() => CountOf(seen, "theme.changed") >= 1);
            Assert.Contains(Py.S(DataOf(seen, "theme.changed").Get("mode")), new[] { "dark", "light" });
        }
        finally
        {
            PluginHostBridge.Sink = null;
        }
    });

    private static int CountOf(List<(string Topic, object? Data)> seen, string topic)
    {
        lock (seen)
        {
            return seen.Count(x => x.Topic == topic);
        }
    }

    private static PyDict DataOf(List<(string Topic, object? Data)> seen, string topic)
    {
        lock (seen)
        {
            return (PyDict)seen.First(x => x.Topic == topic).Data!;
        }
    }

    // ───────────────────────────── 接线 ─────────────────────────────

    [Fact]
    public void BridgeInitInjectsBackends()
    {
        PluginHostBridge.Init();
        Assert.IsType<PluginLauncherBackend>(PluginFacade.Host.Runtime.Api.Launcher);
        Assert.IsType<PluginUiBackend>(PluginFacade.Host.Runtime.Api.Ui);
    }
}
