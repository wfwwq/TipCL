// 插件 API v2 §1.1「ui.action 动作槽」的 Core 用例：
//   1. ui.actions.register / unregister 的语义（假宿主，不起进程）——正向、重复 id、未知槽、
//      缺字段、权限、幂等卸载；
//   2. manifest contributes.actions 与运行时注册的合并 / 排序 / 停用后消失；
//   3. 真 Node 端到端：插件 apply 里 ctx.ui.actions.register + ctx.ui.onAction，
//      宿主 DispatchAction → 插件真的收到 ui.action（插件写标记文件），Stop 后动作表清空。
//
// 动作注册表是进程级静态状态，本类挂 GlobalStateCollection 串行跑；宿主/插件目录都用临时 home。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;
using Xunit.Abstractions;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class PluginActionTests
{
	private readonly ITestOutputHelper _out;

	public PluginActionTests(ITestOutputHelper output)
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
			Home = Path.Combine(Path.GetTempPath(), "tipcl-action-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Home);
			Dirs = new PluginDirs(Home);
		}

		public void Install(string id, string permissions, string contributes, string mainJs = "module.exports = { apply() {} };")
		{
			string dir = Dirs.PluginDir(id);
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
				"{\"id\":\"" + id + "\",\"name\":\"" + id + "\",\"version\":\"1.0.0\",\"runtime\":\"node\"," +
				"\"main\":\"main.js\",\"permissions\":[" + permissions + "]" +
				(string.IsNullOrEmpty(contributes) ? "" : ",\"contributes\":" + contributes) + "}");
			File.WriteAllText(Path.Combine(dir, "package.json"), "{\"name\":\"" + id + "\",\"version\":\"1.0.0\"}");
			File.WriteAllText(Path.Combine(dir, "main.js"), mainJs);
            new PluginStateStore(Dirs.StateFile).Update(id, r => r.Enabled = true);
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

	/// <summary>只回答清单/权限、记日志的假宿主（不够的成员回空实现）。</summary>
	private sealed class FakeHost : IPluginHostApiHost
	{
		public readonly Dictionary<string, PluginManifest> Manifests = new(StringComparer.Ordinal);
		public readonly List<(string Plugin, string Level, string Text)> Logs = new();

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

		public bool IsRunning(string plugin) => true;

		public string StateOf(string plugin) => "running";

		public void SubscribeTopic(string plugin, string topic) { }

		public void UnsubscribeTopic(string plugin, string topic) { }

		public void EmitToPlugins(string topic, object data, IList<string> plugins) { }

		public void PublishEvent(string topic, object data) { }

		public PyDict ReloadPlugin(string plugin) => PyDict.Of("ok", true);

		public void LogPlugin(string plugin, string level, string text) => Logs.Add((plugin, level, text));

		public Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin) => (p, ct) => null;

		public Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook) => (p, ct) => null;
	}

	private sealed class Rig : IDisposable
	{
		public readonly Env Env = new();
		public readonly FakeHost Host = new();
		public readonly PluginHostApi Api;
		public string Plugin = "test-action";

		public Rig(params string[] permissions)
		{
			Host.Dirs = Env.Dirs;
			Env.Install(Plugin, string.Join(",", permissions.Select(p => "\"" + p + "\"")), "");
			Host.Manifests[Plugin] = PluginManifest.LoadDir(Env.Dirs.PluginDir(Plugin));
			Api = new PluginHostApi(Host);
		}

		public void Dispose()
		{
			PluginActions.UnregisterPlugin(Plugin);
			Env.Dispose();
		}
	}

	private static bool WaitUntil(Func<bool> cond, int timeoutMs = 10000)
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

	private static PyDict ActionSpec(string id, string slot, string label = "", long? order = null)
	{
		PyDict spec = PyDict.Of("id", id, "slot", slot);
		if (label.Length > 0)
		{
			spec["label"] = label;
		}
		if (order.HasValue)
		{
			spec["order"] = order.Value;
		}
		return spec;
	}

	// ───────────────────────────── ui.actions.*（假宿主） ─────────────────────────────

	[Fact]
	public void ActionsRegisterAndUnregister()
	{
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Handle(rig.Plugin, "ui.actions.register", PyDict.Of("action", ActionSpec("open", PluginActions.SavesWorldRow, "时光机（插件）", 7)));

		PluginActionEntry entry = Assert.Single(PluginActions.ForSlot(PluginActions.SavesWorldRow), e => e.Plugin == rig.Plugin);
		Assert.Equal("open", entry.Id);
		Assert.Equal("saves.world.row", entry.Slot);
		Assert.Equal("时光机（插件）", entry.Label);
		Assert.Equal(7L, entry.Order);
		Assert.Contains(rig.Host.Logs, l => l.Plugin == rig.Plugin && l.Text.Contains("已注册动作"));
		Assert.Equal(100L, PluginActions.FromSpec(rig.Plugin, ActionSpec("no-order", PluginActions.SavesWorldRow)).Order);

		// 卸载幂等：第一次真删掉，第二次照样算成功
		Assert.Null(rig.Api.Handle(rig.Plugin, "ui.actions.unregister", PyDict.Of("id", "open")));
		Assert.DoesNotContain(PluginActions.ForSlot(PluginActions.SavesWorldRow), e => e.Plugin == rig.Plugin);
		Assert.Null(rig.Api.Handle(rig.Plugin, "ui.actions.unregister", PyDict.Of("id", "open")));
	}

	[Fact]
	public void ActionsRegisterRejectsDuplicateUnknownSlotAndMissingFields()
	{
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Handle(rig.Plugin, "ui.actions.register", PyDict.Of("action", ActionSpec("dup", PluginActions.SavesWorldRow)));

		Assert.Equal("conflict", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.register",
			PyDict.Of("action", ActionSpec("dup", PluginActions.SavesWorldRow)))));

		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.register",
			PyDict.Of("action", ActionSpec("x", "saves.world.unknown")))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.register", new PyDict())));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.register",
			PyDict.Of("action", ActionSpec("", PluginActions.SavesWorldRow)))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.register",
			PyDict.Of("action", PyDict.Of("id", "no-slot")))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.unregister", new PyDict())));
	}

	[Fact]
	public void ActionsRegisterNeedsUiPermission()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.register",
			PyDict.Of("action", ActionSpec("open", PluginActions.SavesWorldRow)))));
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.actions.unregister",
			PyDict.Of("id", "open"))));
	}

	[Fact]
	public void ActionsRegisterRejectsManifestDuplicate()
	{
		using Env env = new();
		string id = "manifest-dup";
		env.Install(id, "\"ui\"", "{\"actions\":[{\"id\":\"open\",\"slot\":\"saves.world.row\",\"label\":\"入口\"}]}");
		FakeHost host = new() { Dirs = env.Dirs };
		host.Manifests[id] = PluginManifest.LoadDir(env.Dirs.PluginDir(id));
		PluginHostApi api = new PluginHostApi(host);
		try
		{
			Assert.Equal("conflict", CodeOf(() => api.Handle(id, "ui.actions.register",
				PyDict.Of("action", ActionSpec("open", PluginActions.SavesWorldRow)))));
		}
		finally
		{
			PluginActions.UnregisterPlugin(id);
		}
	}

	// ───────────────────────────── manifest + 运行时合并（真 PluginHost） ─────────────────────────────

	[Fact]
	public void ManifestActionRendersOnlyWithUiPermissionAndVanishesWhenDisabled()
	{
		using Env env = new();
		string withUi = "manifest-ok";
		string noUi = "manifest-noui";
		env.Install(withUi, "\"ui\"", "{\"actions\":[{\"id\":\"open\",\"slot\":\"saves.world.row\",\"label\":\"时光机（插件）\",\"order\":5}]}");
		env.Install(noUi, "", "{\"actions\":[{\"id\":\"open\",\"slot\":\"saves.world.row\",\"label\":\"没有权限\"}]}");
		using PluginHost host = new PluginHost(env.Dirs, "1.3.0");

		List<PyDict> rows = host.ActionsForSlot(PluginActions.SavesWorldRow);
		Assert.Contains(rows, r => Py.S(r.Get("plugin")) == withUi && Py.S(r.Get("id")) == "open"
			&& Py.S(((PyDict)r.Get("spec")).Get("label")) == "时光机（插件）");
		Assert.DoesNotContain(rows, r => Py.S(r.Get("plugin")) == noUi);
		Assert.Empty(host.ActionsForSlot("saves.world.unknown"));

		// 停用（plugins.json Enabled=false）→ 世界行不再有它的按钮
		host.Stop(withUi);
		Assert.DoesNotContain(host.ActionsForSlot(PluginActions.SavesWorldRow), r => Py.S(r.Get("plugin")) == withUi);
	}

	[Fact]
	public void RuntimeActionRegistersSortsAndClearsOnStop()
	{
		using Env env = new();
		string id = "runtime-sort";
		env.Install(id, "\"ui\"", "");
		using PluginHost host = new PluginHost(env.Dirs, "1.3.0");

		foreach (PyDict spec in new[]
		{
			ActionSpec("late", PluginActions.SavesWorldRow, "后", 50),
			ActionSpec("early", PluginActions.SavesWorldRow, "先", 10),
			ActionSpec("default", PluginActions.SavesWorldRow, "中"),
		})
		{
			host.Runtime.Api.Handle(id, "ui.actions.register", PyDict.Of("action", spec));
		}

		List<PyDict> rows = host.ActionsForSlot(PluginActions.SavesWorldRow).Where(r => Py.S(r.Get("plugin")) == id).ToList();
		Assert.Equal(new[] { "early", "late", "default" }, rows.Select(r => Py.S(r.Get("id"))).ToArray());
		Assert.True(PluginActions.Has(id, "early"));

		host.Stop(id);
		Assert.False(PluginActions.Has(id, "early"));
		Assert.Empty(PluginActions.ForSlot(PluginActions.SavesWorldRow).Where(e => e.Plugin == id));
	}

	// ───────────────────────────── 真 Node：点击 → 插件收到 ui.action ─────────────────────────────

	private const string ActionPluginJs = """
		const fs = require('node:fs');
		module.exports = {
		  apply(ctx) {
		    ctx.ui.actions.register({ id: 'runtime-open', slot: 'saves.world.row', label: '时光机（插件）', order: 9 });
		    ctx.ui.onAction((e) => {
		      fs.writeFileSync(ctx.paths.data + '/action.json', JSON.stringify(e));
		    });
		  }
		};
		""";

	[Fact]
	public void RealNodeActionSlotReachesPlugin()
	{
		using Env env = new();
		NodeRuntime.NodeInfo node = NodeRuntime.Locate(env.Dirs);
		if (node == null)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+，真 Node 用例跳过（CI 允许）");
			return;
		}
		_out.WriteLine("node = " + node.Path + " v" + node.Version + " (" + node.Source + ")");
		string id = "action-e2e";
		env.Install(id, "\"ui\"", "{\"actions\":[{\"id\":\"manifest-open\",\"slot\":\"saves.world.row\",\"label\":\"清单入口\",\"order\":3}]}", ActionPluginJs);

		using PluginHost host = new PluginHost(env.Dirs, "1.3.0");
		try
		{
			PyDict started = host.Start(id);
			_out.WriteLine("start = " + PyJson.Dumps(started));
			Assert.True(Py.Truthy(started.Get("ok")), Py.S(started.Get("error")));
			Assert.True(WaitUntil(() => host.ActionsForSlot(PluginActions.SavesWorldRow).Any(r => Py.S(r.Get("plugin")) == id && Py.S(r.Get("id")) == "runtime-open")), "运行时动作没进动作表；log=" + host.ReadLog(id));

			List<PyDict> rows = host.ActionsForSlot(PluginActions.SavesWorldRow).Where(r => Py.S(r.Get("plugin")) == id).ToList();
			Assert.Equal(new[] { "manifest-open", "runtime-open" }, rows.Select(r => Py.S(r.Get("id"))).ToArray()); // order 3 / 9
			_out.WriteLine("world row actions = " + PyJson.Dumps(rows));

			string marker = Path.Combine(env.Dirs.DataDir(id), "action.json");
			PyDict context = PyDict.Of(
				"instance", "实例A", "version", "fabric-1.21",
				"gameDir", "C:\\game", "world", "新的世界", "worldDir", "C:\\game\\saves\\新的世界");
			host.DispatchAction(id, "runtime-open", PluginActions.SavesWorldRow, context);
			Assert.True(WaitUntil(() => File.Exists(marker)), "插件没收到 ui.action；log=" + host.ReadLog(id));
			PyDict got = (PyDict)PyJson.Loads(File.ReadAllText(marker, Encoding.UTF8));
			_out.WriteLine("plugin received = " + PyJson.Dumps(got));
			Assert.Equal("ui.action", Py.S(got.Get("type")));
			Assert.Equal("runtime-open", Py.S(got.Get("action")));
			Assert.Equal("saves.world.row", Py.S(got.Get("slot")));
			PyDict gotContext = (PyDict)got.Get("context");
			Assert.Equal("实例A", Py.S(gotContext.Get("instance")));
			Assert.Equal("fabric-1.21", Py.S(gotContext.Get("version")));
			Assert.Equal("C:\\game", Py.S(gotContext.Get("gameDir")));
			Assert.Equal("新的世界", Py.S(gotContext.Get("world")));
			Assert.Equal("C:\\game\\saves\\新的世界", Py.S(gotContext.Get("worldDir")));

			// 停用/卸载后动作表清空（与界面「按钮消失」同一个数据源）
			host.Stop(id);
			Assert.True(WaitUntil(() => !PluginActions.Has(id, "runtime-open")), "Stop 后运行时动作没清掉");
			Assert.DoesNotContain(host.ActionsForSlot(PluginActions.SavesWorldRow), r => Py.S(r.Get("plugin")) == id);
		}
		finally
		{
			try
			{
				host.Stop(id);
			}
			catch (Exception)
			{
			}
			PluginActions.UnregisterPlugin(id);
		}
	}
}
