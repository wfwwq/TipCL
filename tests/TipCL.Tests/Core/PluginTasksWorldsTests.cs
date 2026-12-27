// tasks.* / worlds.* / app.ready 的用例（契约 v2 §1.2 / §1.3 / §1.4）。
//
// 分三层：
//   1. PluginHostApi + 假宿主/假任务后端：每个方法的正向、权限、参数错误、取消与插件退出收尾；
//   2. worlds 用真实 fixture 存档（level.dat + region）验证版本隔离路径、levelName / DataVersion、
//      session.lock 锁状态与进程登记表；
//   3. 真 Node 端到端（机器没有 Node 22+ 时跳过）：ctx.tasks / ctx.worlds / tasks.cancel 通知真的能收发。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Rollback.Nbt;
using TipCL.Core.Plugins;
using Xunit;
using Xunit.Abstractions;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class PluginTasksWorldsTests
{
	private readonly ITestOutputHelper _out;

	public PluginTasksWorldsTests(ITestOutputHelper output)
	{
		_out = output;
	}

	// ───────────────────────────── 夹具 ─────────────────────────────

	private sealed class Env : IDisposable
	{
		public readonly string Home;
		public readonly PluginDirs Dirs;

		public Env()
		{
			Home = Path.Combine(Path.GetTempPath(), "tipcl-tasks-worlds-" + Guid.NewGuid().ToString("N"));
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

	/// <summary>记下一切、按脚本应答的假宿主（与 PluginHostApiTests 同一套口径）。</summary>
	private sealed class FakeHost : IPluginHostApiHost
	{
		public readonly Dictionary<string, PluginManifest> Manifests = new(StringComparer.Ordinal);
		public readonly List<(string Topic, object Data, List<string> Plugins)> Emitted = new();
		public readonly Dictionary<string, HashSet<string>> Subs = new(StringComparer.Ordinal);
		public readonly List<(string Plugin, string Level, string Text)> Logs = new();
		public bool Running = true;

		public PluginDirs Dirs { get; set; }

		public PluginManifest RequireManifest(string plugin)
		{
			if (plugin == null || !Manifests.TryGetValue(plugin, out PluginManifest m))
			{
				throw new PluginRpcException("unknown_plugin", "未知插件：" + plugin);
			}
			return m;
		}

		public void RequirePermission(PluginManifest m, string permission)
		{
			if (!m.Permissions.Contains(permission))
			{
				throw PluginRpcException.Denied(m.Id, permission);
			}
		}

		public bool IsRunning(string plugin) => Running;

		public string StateOf(string plugin) => Running ? "running" : "stopped";

		public void SubscribeTopic(string plugin, string topic)
		{
			if (!Subs.TryGetValue(plugin, out HashSet<string> set))
			{
				Subs[plugin] = set = new HashSet<string>(StringComparer.Ordinal);
			}
			set.Add(topic);
		}

		public void UnsubscribeTopic(string plugin, string topic)
		{
			if (Subs.TryGetValue(plugin, out HashSet<string> set))
			{
				set.Remove(topic);
			}
		}

		public void EmitToPlugins(string topic, object data, IList<string> plugins)
		{
			Emitted.Add((topic, data, plugins.ToList()));
		}

		public void PublishEvent(string topic, object data)
		{
			Emitted.Add((topic, data, new List<string>()));
		}

		public PyDict ReloadPlugin(string plugin) => PyDict.Of("ok", true);

		public void LogPlugin(string plugin, string level, string text)
		{
			Logs.Add((plugin, level, text));
		}

		public Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin) => (p, ct) => null;

		public Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook) => (p, ct) => null;
	}

	private sealed class FakeTasks : IPluginTaskBackend
	{
		public readonly List<string> Calls = new();
		public readonly List<(string Plugin, string Id, string Title, string Detail, bool Indeterminate, long Total)> Starts = new();
		public readonly List<(string Id, double? Progress, long? Done, long? Total, string Detail)> Progresses = new();
		public readonly List<(string Id, bool Success, string Message)> Finishes = new();
		public readonly List<string> CancelledIds = new();
		public readonly List<string> PendingIds = new();

		public void Start(string plugin, string taskId, string title, string detail, bool indeterminate, long total)
		{
			Calls.Add("start");
			Starts.Add((plugin, taskId, title, detail, indeterminate, total));
		}

		public void Progress(string plugin, string taskId, double? progress, long? done, long? total, string detail)
		{
			Calls.Add("progress");
			Progresses.Add((taskId, progress, done, total, detail));
		}

		public void Finish(string plugin, string taskId, bool success, string message)
		{
			Calls.Add("finish");
			Finishes.Add((taskId, success, message));
		}

		public void Cancelled(string plugin, string taskId)
		{
			Calls.Add("cancelled");
			CancelledIds.Add(taskId);
		}

		public void CancelPending(string plugin, string taskId)
		{
			Calls.Add("cancelPending");
			PendingIds.Add(taskId);
		}
	}

	private sealed class Rig : IDisposable
	{
		public readonly Env Env = new();
		public readonly FakeHost Host = new();
		public readonly FakeTasks Backend = new();
		public readonly PluginHostApi Api;
		public string Plugin = "test-plugin";

		public Rig(params string[] permissions)
		{
			Host.Dirs = Env.Dirs;
			Host.Manifests[Plugin] = Env.Install(Plugin, permissions);
			Api = new PluginHostApi(Host);
			Api.Tasks.Backend = Backend;
		}

		public void AddPlugin(string id, params string[] permissions)
		{
			Host.Manifests[id] = Env.Install(id, permissions);
		}

		public void Dispose()
		{
			Env.Dispose();
		}
	}

	private static string CodeOf(Action a)
	{
		try
		{
			a();
			return "";
		}
		catch (PluginRpcException ex)
		{
			return Py.S(ex.Code);
		}
	}

	private static string CodeOf(Func<object> f)
	{
		try
		{
			f();
			return "";
		}
		catch (PluginRpcException ex)
		{
			return Py.S(ex.Code);
		}
	}

	// ───────────────────────────── tasks.* ─────────────────────────────

	[Fact]
	public void TasksStartProgressFinishReachBackend()
	{
		using Rig rig = new(PluginPermissions.Tasks);
		PyDict started = (PyDict)rig.Api.Handle(rig.Plugin, "tasks.start",
			PyDict.Of("title", "快照", "detail", "准备中", "total", 10L));
		string taskId = Py.S(started.Get("taskId"));
		Assert.Equal("plugin:test-plugin:1", taskId);
		Assert.Single(rig.Backend.Starts);
		var start = rig.Backend.Starts[0];
		Assert.Equal("test-plugin", start.Plugin);
		Assert.Equal(taskId, start.Id);
		// 标题要带插件名前缀，和下载/安装任务区分开
		Assert.Equal("test-plugin · 快照", start.Title);
		Assert.Equal("准备中", start.Detail);
		Assert.False(start.Indeterminate);   // 给了 total，默认走确定进度
		Assert.Equal(10L, start.Total);

		rig.Api.Handle(rig.Plugin, "tasks.progress",
			PyDict.Of("taskId", taskId, "done", 5L, "total", 10L, "detail", "一半"));
		rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", taskId, "progress", 0.25));
		Assert.Equal(2, rig.Backend.Progresses.Count);
		Assert.Equal((5L, 10L, "一半"), (rig.Backend.Progresses[0].Done!.Value, rig.Backend.Progresses[0].Total!.Value, rig.Backend.Progresses[0].Detail));
		Assert.Equal(0.25, rig.Backend.Progresses[1].Progress);

		rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", taskId, "success", true, "message", "好了"));
		var finish = Assert.Single(rig.Backend.Finishes);
		Assert.Equal((taskId, true, "好了"), (finish.Id, finish.Success, finish.Message));
		Assert.Equal(0, rig.Api.Tasks.ActiveCount);

		// 结束后的任务不再是活动任务：再报进度 / 再结束都是 invalid_args
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", taskId, "progress", 0.5))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", taskId, "success", true))));

		// 序号按插件递增，不会重复用同一个 id
		PyDict again = (PyDict)rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "第二个"));
		Assert.Equal("plugin:test-plugin:2", Py.S(again.Get("taskId")));
	}

	[Fact]
	public void TasksRequirePermission()
	{
		using Rig rig = new();
		string id = "plugin:test-plugin:1";
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "x"))));
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id, "progress", 0.1))));
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", id, "success", true))));
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.cancel", PyDict.Of("taskId", id))));
		Assert.Empty(rig.Backend.Calls);
	}

	[Fact]
	public void TasksRejectBadArgs()
	{
		using Rig rig = new(PluginPermissions.Tasks);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.start", new PyDict())));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "x", "total", -1L))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "x", "total", "10"))));

		PyDict started = (PyDict)rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "x"));
		string id = Py.S(started.Get("taskId"));

		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id, "progress", 1.5))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id, "progress", 0.5, "done", 1L, "total", 2L))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id, "done", 1L))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", id, "done", 3L, "total", 2L))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", "plugin:nope:1", "progress", 0.5))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", id))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", id, "success", "yes"))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.cancel", PyDict.Of("taskId", "plugin:nope:1"))));

		// 别的插件不能碰这个任务
		rig.AddPlugin("other-plugin", PluginPermissions.Tasks);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle("other-plugin", "tasks.progress", PyDict.Of("taskId", id, "progress", 0.5))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle("other-plugin", "tasks.finish", PyDict.Of("taskId", id, "success", true))));
		// 原插件的任务还在
		Assert.Single(rig.Api.Tasks.ActiveIds(rig.Plugin));
	}

	[Fact]
	public void TasksAfterBackendMissingAreUnsupported()
	{
		using Rig rig = new(PluginPermissions.Tasks);
		rig.Api.Tasks.Backend = null;
		Assert.Equal("unsupported", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "x"))));
	}

	[Fact]
	public void UserCancelNotifiesPluginAndKeepsTaskUntilFinish()
	{
		using Rig rig = new(PluginPermissions.Tasks);
		PyDict started = (PyDict)rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "快照"));
		string taskId = Py.S(started.Get("taskId"));

		Assert.True(rig.Api.Tasks.CancelFromHost(rig.Plugin, taskId));
		var emitted = Assert.Single(rig.Host.Emitted);
		Assert.Equal("tasks.cancel", emitted.Topic);
		Assert.Equal(taskId, Py.S(((PyDict)emitted.Data).Get("taskId")));
		Assert.Equal(new[] { rig.Plugin }, emitted.Plugins);
		Assert.Equal(new[] { taskId }, rig.Backend.PendingIds);
		// 用户取消只是通知，任务还在等插件自己 finish
		Assert.Single(rig.Api.Tasks.ActiveIds(rig.Plugin));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", "plugin:test-plugin:99", "progress", 0.1))));

		// 插件收尾后活动任务清掉
		rig.Api.Handle(rig.Plugin, "tasks.finish", PyDict.Of("taskId", taskId, "success", false, "message", "已取消"));
		Assert.Equal(0, rig.Api.Tasks.ActiveCount);
		Assert.False(rig.Api.Tasks.CancelFromHost(rig.Plugin, taskId));
	}

	[Fact]
	public void PluginCancelMarksTaskCancelled()
	{
		using Rig rig = new(PluginPermissions.Tasks);
		PyDict started = (PyDict)rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "快照"));
		string taskId = Py.S(started.Get("taskId"));

		rig.Api.Handle(rig.Plugin, "tasks.cancel", PyDict.Of("taskId", taskId));
		Assert.Equal(new[] { taskId }, rig.Backend.CancelledIds);
		Assert.Equal(0, rig.Api.Tasks.ActiveCount);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tasks.progress", PyDict.Of("taskId", taskId, "progress", 0.1))));
	}

	[Fact]
	public void PluginExitFailsUnfinishedTasks()
	{
		using Rig rig = new(PluginPermissions.Tasks);
		rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "一"));
		string second = Py.S(((PyDict)rig.Api.Handle(rig.Plugin, "tasks.start", PyDict.Of("title", "二"))).Get("taskId"));

		rig.Api.Tasks.FailPlugin(rig.Plugin, I18nCore.Tr("插件已退出"));
		Assert.Equal(2, rig.Backend.Finishes.Count);
		Assert.All(rig.Backend.Finishes, f => Assert.False(f.Success));
		Assert.All(rig.Backend.Finishes, f => Assert.Equal(I18nCore.Tr("插件已退出"), f.Message));
		Assert.Contains(rig.Backend.Finishes, f => f.Id == second);
		Assert.Equal(0, rig.Api.Tasks.ActiveCount);

		// 只有这个插件的任务被收尾
		rig.AddPlugin("other-plugin", PluginPermissions.Tasks);
		PyDict other = (PyDict)rig.Api.Handle("other-plugin", "tasks.start", PyDict.Of("title", "别人的"));
		rig.Api.Tasks.FailPlugin(rig.Plugin, "插件已退出");
		Assert.Single(rig.Api.Tasks.ActiveIds("other-plugin"));
		Assert.Equal(Py.S(other.Get("taskId")), rig.Api.Tasks.ActiveIds("other-plugin")[0]);
	}

	[Fact]
	public void RuntimeStopFailsUnfinishedTasks()
	{
		using Env env = new();
		string id = "unload-plugin";
		env.Install(id, PluginPermissions.Tasks);
		FakeTasks backend = new FakeTasks();
		using PluginRuntime rt = new PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "1.3.0");
		rt.Api.Tasks.Backend = backend;
		PyDict started = (PyDict)rt.Api.Handle(id, "tasks.start", PyDict.Of("title", "回滚"));
		string taskId = Py.S(started.Get("taskId"));
		Assert.Single(rt.Api.Tasks.ActiveIds(id));

		// 卸载路径（不需要宿主机真的在跑：Stop 里先清任务再收宿主）
		rt.Stop(id);

		var finish = Assert.Single(backend.Finishes);
		Assert.Equal((taskId, false), (finish.Id, finish.Success));
		Assert.Equal(I18nCore.Tr("插件已退出"), finish.Message);
		Assert.Empty(rt.Api.Tasks.ActiveIds(id));
	}

	// ───────────────────────────── app.ready ─────────────────────────────

	[Fact]
	public void AppReadyIsPublicButTasksCancelNeedsTasksPermission()
	{
		using Rig rig = new();
		// app.ready 不要权限（契约 §1.4）
		rig.Api.Handle(rig.Plugin, "events.subscribe", PyDict.Of("topics", Py.L("app.ready")));
		Assert.Contains("app.ready", rig.Host.Subs[rig.Plugin]);
		Assert.Null(PluginTopics.PermissionFor("app.ready"));

		// tasks.cancel 是 tasks 权限的定向通知；没声明 tasks 的插件订阅要被拒
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "events.subscribe", PyDict.Of("topics", Py.L("tasks.cancel")))));
		rig.AddPlugin("tasks-plugin", PluginPermissions.Tasks);
		rig.Api.Handle("tasks-plugin", "events.subscribe", PyDict.Of("topics", Py.L("tasks.cancel")));
		Assert.Contains("tasks.cancel", rig.Host.Subs["tasks-plugin"]);
		Assert.Equal(PluginPermissions.Tasks, PluginTopics.PermissionFor("tasks.cancel"));
	}

	// ───────────────────────────── worlds.* ─────────────────────────────

	private sealed class FakeProc : ITrackedGameProcess
	{
		public long Pid => 4242L;
		public bool HasExited => false;
		public void Kill() { }
	}

	private sealed class WorldFixture : IDisposable
	{
		public readonly string InstanceName;
		public readonly string Version = "fabric-1.20.1";
		public readonly string IsolatedGameDir;
		public readonly string IsolatedWorldDir;
		public readonly string SharedGameDir;
		public readonly string SharedWorldDir;

		public WorldFixture()
		{
			InstanceName = "pw-" + Guid.NewGuid().ToString("N").Substring(0, 8);
			TipCL.Core.Launcher.Instance inst = new TipCL.Core.Launcher.Instance(InstanceName);
			inst.Create();
			SharedGameDir = inst.path;
			SharedWorldDir = Path.Combine(SharedGameDir, "saves", "共享世界");
			WriteWorld(SharedWorldDir, "共享世界", 3465);

			// 版本隔离 = all：游戏目录挪到 versions/<id>，saves 也跟着走
			VersionSettings.Save(inst, Version, PyDict.Of("isolation", VersionSettings.ISOLATION_ALL));
			IsolatedGameDir = VersionSettings.GameDir(inst, Version);
			IsolatedWorldDir = Path.Combine(IsolatedGameDir, "saves", "新的世界");
			WriteWorld(IsolatedWorldDir, "新的世界", 3955);
		}

		private static void WriteWorld(string dir, string levelName, int dataVersion)
		{
			Directory.CreateDirectory(Path.Combine(dir, "region"));
			Directory.CreateDirectory(Path.Combine(dir, "DIM1", "region"));
			NbtCompound data = new NbtCompound();
			data.Set("LevelName", new NbtString(levelName));
			data.Set("DataVersion", new NbtInt(dataVersion));
			data.Set("LastPlayed", new NbtLong(1730000000000L));
			NbtCompound root = new NbtCompound();
			root.Set("Data", data);
			File.WriteAllBytes(Path.Combine(dir, "level.dat"), NbtIo.WriteGzip(root));
			File.WriteAllBytes(Path.Combine(dir, "region", "r.0.0.mca"), new byte[8192]);
			File.WriteAllBytes(Path.Combine(dir, "DIM1", "region", "r.0.0.mca"), new byte[4096]);
		}

		public void Dispose()
		{
			try
			{
				Directory.Delete(new TipCL.Core.Launcher.Instance(InstanceName).path, recursive: true);
			}
			catch (Exception)
			{
			}
		}
	}

	[Fact]
	public void WorldsListInfoStateUseVersionIsolationAndFixtureLevelDat()
	{
		using Rig rig = new(PluginPermissions.Worlds);
		using WorldFixture fx = new();
		try
		{
			List<PyDict> list = Py.ListOr(rig.Api.Handle(rig.Plugin, "worlds.list",
				PyDict.Of("instance", fx.InstanceName, "version", fx.Version))).Cast<PyDict>().ToList();
			PyDict world = Assert.Single(list);
			Assert.Equal("新的世界", Py.S(world.Get("name")));
			Assert.Equal(fx.IsolatedWorldDir, Py.S(world.Get("worldDir")));
			Assert.Equal(fx.IsolatedGameDir, Py.S(world.Get("gameDir")));
			Assert.Equal("新的世界", Py.S(world.Get("levelName")));
			Assert.Equal(3955L, Py.Int(world.Get("dataVersion")));
			Assert.True(Py.Int(world.Get("sizeBytes")) >= 8192L + 4096L, "sizeBytes 要把 region 文件算进去");
			Assert.True(Py.Int(world.Get("lastWriteMs")) > 0L);
			Assert.False(Py.Truthy(world.Get("locked")));
			Assert.False(Py.Truthy(world.Get("running")));

			// 不给版本 = 实例根目录（大锅饭），看不到隔离版本里的存档
			List<PyDict> shared = Py.ListOr(rig.Api.Handle(rig.Plugin, "worlds.list", PyDict.Of("instance", fx.InstanceName))).Cast<PyDict>().ToList();
			Assert.Equal("共享世界", Py.S(Assert.Single(shared).Get("name")));
			Assert.Equal(fx.SharedWorldDir, Py.S(shared[0].Get("worldDir")));

			PyDict info = (PyDict)rig.Api.Handle(rig.Plugin, "worlds.info",
				PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "新的世界"));
			Assert.Equal(3955L, Py.Int(info.Get("dataVersion")));
			Assert.Equal(fx.IsolatedWorldDir, Py.S(info.Get("worldDir")));

			PyDict state = (PyDict)rig.Api.Handle(rig.Plugin, "worlds.state",
				PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "新的世界"));
			Assert.False(Py.Truthy(state.Get("locked")));
			Assert.False(Py.Truthy(state.Get("running")));

			// session.lock 被独占 → locked=true（探测不能把不存在变成存在，后面单独验）
			string lockPath = Path.Combine(fx.IsolatedWorldDir, "session.lock");
			using (new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
			{
				state = (PyDict)rig.Api.Handle(rig.Plugin, "worlds.state",
					PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "新的世界"));
				Assert.True(Py.Truthy(state.Get("locked")), "session.lock 被占用时 locked 必须是 true");
			}

			// 启动器登记的游戏进程还活着 → running=true（只看实例；版本隔离由 gameDir 区分）
			LaunchedGames.Register("test-launch-" + Guid.NewGuid().ToString("N"), new FakeProc(), fx.InstanceName, fx.Version);
			try
			{
				state = (PyDict)rig.Api.Handle(rig.Plugin, "worlds.state",
					PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "新的世界"));
				Assert.True(Py.Truthy(state.Get("running")), "登记表里的游戏进程还活着时 running 必须是 true");
			}
			finally
			{
				LaunchedGames.ResetForTests();
			}
		}
		finally
		{
			LaunchedGames.ResetForTests();
		}
	}

	[Fact]
	public void CaseDistinctWorldsAreNotGuessedOrUndercounted()
	{
		using Rig rig = new(PluginPermissions.Worlds);
		using WorldFixture fx = new();
		string saves = Path.Combine(fx.SharedGameDir, "saves");
		string upper = Directory.CreateDirectory(Path.Combine(saves, "Birch")).FullName;
		if (Directory.Exists(Path.Combine(saves, "birch"))) return; // case-insensitive test volume
		string lower = Directory.CreateDirectory(Path.Combine(saves, "birch")).FullName;
		File.WriteAllBytes(Path.Combine(upper, "level.dat"), new byte[1]);
		File.WriteAllBytes(Path.Combine(lower, "level.dat"), new byte[2]);
		File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(upper, "data")).FullName, "a"), new byte[32]);
		File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(upper, "DATA")).FullName, "b"), new byte[64]);
		PyDict Info(string world) => (PyDict)rig.Api.Handle(rig.Plugin, "worlds.info", PyDict.Of("instance", fx.InstanceName, "world", world));
		Assert.Equal(97L, Py.Int(Info("Birch").Get("sizeBytes")));
		Assert.Equal(2L, Py.Int(Info("birch").Get("sizeBytes")));
		Assert.Equal("invalid_args", CodeOf(() => Info("BIRCH")));
	}

	[Fact]
	public void CaseDistinctInstancesDoNotShareRunningState()
	{
		using Rig rig = new(PluginPermissions.Worlds);
		using WorldFixture fx = new();
		var other = new TipCL.Core.Launcher.Instance(fx.InstanceName.ToUpperInvariant());
		if (Directory.Exists(other.path)) return; // case-insensitive test volume
		other.Create();
		var proc = new FakeProc();
		try
		{
			string world = Directory.CreateDirectory(Path.Combine(other.path, "saves", "Town")).FullName;
			File.WriteAllBytes(Path.Combine(world, "level.dat"), new byte[1]);
			LaunchedGames.Register("case-only-test", proc, fx.InstanceName, fx.Version);
			PyDict state = (PyDict)rig.Api.Handle(rig.Plugin, "worlds.state", PyDict.Of("instance", other.name, "world", "Town"));
			Assert.False(Py.Truthy(state.Get("running")));
		}
		finally
		{
			LaunchedGames.Unregister("case-only-test", proc);
			Directory.Delete(other.path, true);
		}
	}

	[Fact]
	public void WorldsInfoDoesNotCreateSessionLock()
	{
		using Rig rig = new(PluginPermissions.Worlds);
		using WorldFixture fx = new();
		try
		{
			rig.Api.Handle(rig.Plugin, "worlds.info", PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "新的世界"));
			Assert.False(File.Exists(Path.Combine(fx.IsolatedWorldDir, "session.lock")), "只读探测不该创建 session.lock");
		}
		finally
		{
			LaunchedGames.ResetForTests();
		}
	}

	[Fact]
	public void WorldsUnreadableLevelDatGivesEmptyNameAndZeroVersion()
	{
		using Rig rig = new(PluginPermissions.Worlds);
		using WorldFixture fx = new();
		try
		{
			File.WriteAllBytes(Path.Combine(fx.IsolatedWorldDir, "level.dat"), Encoding.UTF8.GetBytes("not nbt"));
			PyDict info = (PyDict)rig.Api.Handle(rig.Plugin, "worlds.info",
				PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "新的世界"));
			Assert.Equal("", Py.S(info.Get("levelName")));
			Assert.Equal(0L, Py.Int(info.Get("dataVersion")));
			// 读不出来不报错，世界还在列表里
			Assert.Single(Py.ListOr(rig.Api.Handle(rig.Plugin, "worlds.list", PyDict.Of("instance", fx.InstanceName, "version", fx.Version))));
		}
		finally
		{
			LaunchedGames.ResetForTests();
		}
	}

	[Fact]
	public void WorldsRequirePermissionAndRejectBadArgs()
	{
		using Rig rig = new();
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "worlds.list", PyDict.Of("instance", "x"))));
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "worlds.info", PyDict.Of("instance", "x", "world", "y"))));
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "worlds.state", PyDict.Of("instance", "x", "world", "y"))));

		using Rig allowed = new(PluginPermissions.Worlds);
		using WorldFixture fx = new();
		try
		{
			Assert.Equal("invalid_args", CodeOf(() => allowed.Api.Handle(allowed.Plugin, "worlds.list", new PyDict())));
			Assert.Equal("invalid_args", CodeOf(() => allowed.Api.Handle(allowed.Plugin, "worlds.list", PyDict.Of("instance", "不存在的实例"))));
			Assert.Equal("invalid_args", CodeOf(() => allowed.Api.Handle(allowed.Plugin, "worlds.list", PyDict.Of("instance", fx.InstanceName, "version", "../逃逸"))));
			Assert.Equal("invalid_args", CodeOf(() => allowed.Api.Handle(allowed.Plugin, "worlds.info", PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "../逃逸"))));
			Assert.Equal("invalid_args", CodeOf(() => allowed.Api.Handle(allowed.Plugin, "worlds.info", PyDict.Of("instance", fx.InstanceName, "version", fx.Version, "world", "没有这个世界"))));
			Assert.Equal("invalid_args", CodeOf(() => allowed.Api.Handle(allowed.Plugin, "worlds.state", PyDict.Of("instance", fx.InstanceName, "version", fx.Version))));
		}
		finally
		{
			LaunchedGames.ResetForTests();
		}
	}

	// ───────────────────────────── 真 Node 端到端 ─────────────────────────────

	[Fact]
	public void NodePluginReceivesAppReadyAndDrivesTasksAndWorlds()
	{
		using Env env = new();
		NodeRuntime.NodeInfo node = NodeRuntime.Locate(env.Dirs);
		if (node == null)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+，真 Node 用例跳过（CI 允许）");
			return;
		}
		using WorldFixture fx = new();
		string id = "e2e-tasks-worlds";
		env.Install(id, PluginPermissions.Tasks, PluginPermissions.Worlds);
		string appReady = Path.Combine(env.Dirs.DataDir(id), "app-ready.json");
		string worldsOut = Path.Combine(env.Dirs.DataDir(id), "worlds.json");
		string cancelOut = Path.Combine(env.Dirs.DataDir(id), "cancel.txt");
		string js = """
			const { writeFileSync } = require('node:fs');
			const { join } = require('node:path');
			module.exports = {
			  async apply(ctx) {
			    ctx.events.on('app.ready', (data) => writeFileSync(join(ctx.paths.data, 'app-ready.json'), JSON.stringify(data)));
			    const started = await ctx.tasks.start({ title: '快照', detail: '准备', total: 10 });
			    await ctx.tasks.progress(started.taskId, { done: 5, total: 10, detail: '一半' });
			    ctx.tasks.onCancel((taskId) => writeFileSync(join(ctx.paths.data, 'cancel.txt'), taskId));
			    const list = await ctx.worlds.list({ instance: '__INSTANCE__', version: '__VERSION__' });
			    writeFileSync(join(ctx.paths.data, 'worlds.json'), JSON.stringify(list));
			  }
			};
			""";
		File.WriteAllText(Path.Combine(env.Dirs.PluginDir(id), "main.js"),
			js.Replace("__INSTANCE__", fx.InstanceName).Replace("__VERSION__", fx.Version));

		FakeTasks backend = new FakeTasks();
		using PluginRuntime rt = new PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "1.3.0");
		rt.Api.Tasks.Backend = backend;
		try
		{
			PyDict started = rt.Start(id);
			Assert.True(Py.Truthy(started.Get("ok")), Py.S(started.Get("error")));
			Assert.True(WaitUntil(() => rt.SubscriptionsOf(id).Contains("app.ready"), 8000),
				"插件没有订阅 app.ready；收到：" + string.Join(",", rt.SubscriptionsOf(id)));
			Assert.True(WaitUntil(() => File.Exists(worldsOut) && new FileInfo(worldsOut).Length > 0, 8000),
				"插件没有拿到 worlds.list 结果；日志：\n" + ReadLog(env.Dirs.LogFile(id)));
			Assert.True(WaitUntil(() => backend.Calls.Contains("progress"), 8000), "ctx.tasks.progress 没有到宿主");

			Assert.Equal("e2e-tasks-worlds · 快照", backend.Starts[0].Title);
			var progress = Assert.Single(backend.Progresses);
			Assert.Equal((5L, 10L, "一半"), (progress.Done!.Value, progress.Total!.Value, progress.Detail));

			List<object> worlds = Py.ListOr(PyJson.Loads(File.ReadAllText(worldsOut)));
			PyDict world = (PyDict)Assert.Single(worlds);
			Assert.Equal("新的世界", Py.S(world.Get("name")));
			Assert.Equal(3955L, Py.Int(world.Get("dataVersion")));
			Assert.Equal(fx.IsolatedWorldDir, Py.S(world.Get("worldDir")));

			// 宿主 → 插件：app.ready 与 tasks.cancel 都能收到
			Assert.Equal(1, rt.Publish("app.ready", PyDict.Of("version", "1.3.0", "home", env.Home)));
			Assert.True(WaitUntil(() => File.Exists(appReady) && new FileInfo(appReady).Length > 0, 8000), "插件没有收到 app.ready");
			PyDict ready = (PyDict)PyJson.Loads(File.ReadAllText(appReady));
			Assert.Equal("1.3.0", Py.S(ready.Get("version")));
			Assert.Equal(env.Home, Py.S(ready.Get("home")));

			Assert.True(WaitUntil(() => rt.SubscriptionsOf(id).Contains("tasks.cancel"), 8000),
				"插件没有订阅 tasks.cancel；收到：" + string.Join(",", rt.SubscriptionsOf(id)));
			string taskId = backend.Starts[0].Id;
			Assert.True(rt.Api.Tasks.CancelFromHost(id, taskId));
			Assert.True(WaitUntil(() => File.Exists(cancelOut) && File.ReadAllText(cancelOut) == taskId, 8000), "插件没有收到 tasks.cancel");
			Assert.Equal(new[] { taskId }, backend.PendingIds);
		}
		finally
		{
			try { rt.Stop(id); } catch (Exception) { }
			LaunchedGames.ResetForTests();
		}
	}


	private static string ReadLog(string path)
	{
		try
		{
			return File.Exists(path) ? File.ReadAllText(path) : "";
		}
		catch (Exception)
		{
			return "";
		}
	}

	private static bool WaitUntil(Func<bool> cond, int timeoutMs = 8000)
	{
		DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		while (DateTime.UtcNow < deadline)
		{
			try
			{
				if (cond())
				{
					return true;
				}
			}
			catch (Exception)
			{
			}
			Thread.Sleep(40);
		}
		return cond();
	}
}
