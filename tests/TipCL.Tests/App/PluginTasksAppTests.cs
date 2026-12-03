// tasks.* 的 App 侧接线：插件任务要真的出现在 TaskStore（任务列表的数据源），
// 并且用户在列表里点取消时，取消通知要按 tasks.cancel 发给插件。
// app.ready 在 App 侧的发布点也要可验证（只发一次、载荷是 {version, home}）。
//
// TaskStore / PluginHostBridge 都是进程级静态量，挂串行集合，避免和别的用例抢任务表。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class PluginTasksAppTests
{
    private sealed class Env : IDisposable
    {
        public readonly string Home;
        public readonly PluginDirs Dirs;

        public Env()
        {
            Home = Path.Combine(Path.GetTempPath(), "tipcl-tasks-app-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Home);
            Dirs = new PluginDirs(Home);
        }

        public PluginManifest Install(string id, params string[] permissions)
        {
            string dir = Dirs.PluginDir(id);
            Directory.CreateDirectory(dir);
            string perms = string.Join(",", permissions.Select(p => "\"" + p + "\""));
            File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
                "{\"id\":\"" + id + "\",\"name\":\"" + id + "\",\"version\":\"1.2.3\",\"runtime\":\"node\"," +
                "\"main\":\"main.js\",\"permissions\":[" + perms + "]}");
            File.WriteAllText(Path.Combine(dir, "main.js"), "export function apply(ctx) {}\n");
            return PluginManifest.LoadDir(dir);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Home, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    private sealed class FakeHost : IPluginHostApiHost
    {
        public readonly Dictionary<string, PluginManifest> Manifests = new(StringComparer.Ordinal);
        public readonly List<(string Topic, object Data, List<string> Plugins)> Emitted = new();
        public PluginDirs Dirs { get; set; } = new PluginDirs(Path.GetTempPath());

        public PluginManifest RequireManifest(string plugin) => Manifests[plugin];

        public void RequirePermission(PluginManifest m, string permission)
        {
            if (!m.Permissions.Contains(permission))
            {
                throw PluginRpcException.Denied(m.Id, permission);
            }
        }

        public bool IsRunning(string plugin) => true;

        public string StateOf(string plugin) => "running";

        public void SubscribeTopic(string plugin, string topic) { }

        public void UnsubscribeTopic(string plugin, string topic) { }

        public void EmitToPlugins(string topic, object data, IList<string> plugins) => Emitted.Add((topic, data, plugins.ToList()));

        public void PublishEvent(string topic, object data) { }

        public PyDict ReloadPlugin(string plugin) => PyDict.Of("ok", true);

        public void LogPlugin(string plugin, string level, string text) { }

        public Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin) => (p, ct) => null;

        public Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook) => (p, ct) => null;
    }

    private sealed class Rig : IDisposable
    {
        public readonly Env Env = new();
        public readonly FakeHost Host = new();
        public readonly PluginHostApi Api;
        public readonly string Plugin = "app-task-plugin";

        public Rig(params string[] permissions)
        {
            Host.Dirs = Env.Dirs;
            Host.Manifests[Plugin] = Env.Install(Plugin, permissions);
            Api = new PluginHostApi(Host);
            Api.Tasks.Backend = new PluginTaskBackend(Api.Tasks);
        }

        public void Dispose() => Env.Dispose();
    }

    [Fact]
    public void TasksStartProgressFinishAppearInTaskStore() => TestApp.Run(() =>
    {
        using Rig rig = new(PluginPermissions.Tasks);
        string id = "";
        try
        {
            PyDict started = (PyDict)rig.Api.Handle(rig.Plugin, "tasks.start",
                PyDict.Of("title", "快照", "detail", "准备中", "total", 10L));
            id = Py.S(started.Get("taskId"));
            Assert.Equal("plugin:app-task-plugin:1", id);

            TaskRow row = TaskStore.Get(id) ?? throw new Xunit.Sdk.XunitException("任务没有进 TaskStore");
            Assert.Equal("app-task-plugin · 快照", row.Title);
            Assert.Equal("准备中", row.Status);
            Assert.False(row.Finished);
            Assert.False(row.Indeterminate);
            Assert.Equal(0.0, row.Progress);

            rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id, "done", 5L, "total", 10L, "detail", "一半"));
            Assert.Equal(50.0, row.Progress, 3);
            Assert.Equal("一半", row.Status);

            rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id, "progress", 0.75));
            Assert.Equal(75.0, row.Progress, 3);

            rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", id, "success", true, "message", "装好了"));
            Assert.True(row.Finished);
            Assert.True(row.Success);
            Assert.Equal("装好了", row.Status);
            Assert.Equal(0, rig.Api.Tasks.ActiveCount);

            // 插件退出：未结束的任务在任务列表里标失败，而不是永远转圈
            string doomed = Py.S(((PyDict)rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "回滚"))).Get("taskId"));
            rig.Api.Tasks.FailPlugin(rig.Plugin, I18nCore.Tr("插件已退出"));
            TaskRow failed = TaskStore.Get(doomed) ?? throw new Xunit.Sdk.XunitException("任务没有进 TaskStore");
            Assert.True(failed.Finished);
            Assert.False(failed.Success);
            Assert.Equal(I18nCore.Tr("插件已退出"), failed.Status);
            TaskStore.Remove(doomed);
        }
        finally
        {
            if (id.Length > 0)
            {
                TaskStore.Remove(id);
            }
            rig.Dispose();
        }
    });

    [Fact]
    public void TaskRowCancelSendsTasksCancelToPlugin() => TestApp.Run(() =>
    {
        using Rig rig = new(PluginPermissions.Tasks);
        string id = "";
        try
        {
            PyDict started = (PyDict)rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "回滚"));
            id = Py.S(started.Get("taskId"));
            TaskRow row = TaskStore.Get(id) ?? throw new Xunit.Sdk.XunitException("任务没有进 TaskStore");
            Assert.NotNull(row.Cancel);

            row.Cancel!.Invoke();

            var emitted = Assert.Single(rig.Host.Emitted);
            Assert.Equal("tasks.cancel", emitted.Topic);
            Assert.Equal(id, Py.S(((PyDict)emitted.Data).Get("taskId")));
            Assert.Equal(I18nCore.Tr("取消中…"), row.Status);
            // 取消只是通知，任务仍然挂着等插件收尾
            Assert.False(row.Finished);
            Assert.Single(rig.Api.Tasks.ActiveIds(rig.Plugin));

            rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", id, "success", false, "message", "已取消"));
            Assert.True(row.Finished);
            Assert.False(row.Success);
        }
        finally
        {
            if (id.Length > 0)
            {
                TaskStore.Remove(id);
            }
            rig.Dispose();
        }
    });

    [Fact]
    public void AppReadyIsBroadcastOnceWithVersionAndHome()
    {
        PluginHostBridge.Init();
        List<(string Topic, object? Data)> seen = new();
        Action<string, object?, IList<string>?>? previous = PluginHostBridge.Sink;
        PluginHostBridge.Sink = (topic, data, only) =>
        {
            lock (seen)
            {
                seen.Add((topic, data));
            }
        };
        try
        {
            PluginHostBridge.ResetAppReadyForTests();
            PluginHostBridge.AnnounceAppReady();
            PluginHostBridge.AnnounceAppReady();   // 第二次不能再发

            Assert.Single(seen);
            Assert.Equal("app.ready", seen[0].Topic);
            PyDict data = (PyDict)seen[0].Data!;
            Assert.Equal(AppInfo.APP_VERSION, Py.S(data.Get("version")));
            Assert.Equal(PluginFacade.Host.Dirs.Home, Py.S(data.Get("home")));
        }
        finally
        {
            PluginHostBridge.Sink = previous;
            PluginHostBridge.ResetAppReadyForTests();
        }
    }
}
