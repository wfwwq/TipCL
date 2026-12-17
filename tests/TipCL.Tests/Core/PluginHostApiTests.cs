// 插件宿主 API（launcher / events / ui / tools / hooks / plugin / attachments）的用例。
//
// 三层：
//   1. PluginHostApi 的每个 handler：正向 + 错误/权限（假宿主 + 假后端，不起进程）；
//   2. /bin/sh 假宿主：events.subscribe → Publish → 宿主真的收到 event 通知；
//   3. 真 Node 端到端：一个 sample 插件在 activate 里调 ctx.ui.toast、注册工具、注册启动钩子，
//      然后跑一次启动流程的假实现（LaunchHooks.Before），断言宿主收到回调、C# 侧真的执行了；
//      另有一条「钩子抛错 → 游戏照常启动 + 广播 hook.failed」。
//
// 真 Node 用例在机器没有 Node 22+ 时 return（xunit 2.x 没有 Skip），CI 不会红。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;
using Xunit.Abstractions;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class PluginHostApiTests
{
	private readonly ITestOutputHelper _out;

	public PluginHostApiTests(ITestOutputHelper output)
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
			Home = Path.Combine(Path.GetTempPath(), "tipcl-hostapi-" + Guid.NewGuid().ToString("N"));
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

	/// <summary>记下一切、按脚本应答的假宿主。</summary>
	private sealed class FakeHost : IPluginHostApiHost
	{
		public readonly Dictionary<string, PluginManifest> Manifests = new(StringComparer.Ordinal);
		public readonly List<(string Topic, object Data, List<string> Plugins)> Emitted = new();
		public readonly Dictionary<string, HashSet<string>> Subs = new(StringComparer.Ordinal);
		public readonly List<(string Plugin, string Level, string Text)> Logs = new();
		public int Reloads;
		public PyDict LastToolCall;
		public PyDict LastHookData;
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

		public PyDict ReloadPlugin(string plugin)
		{
			Reloads++;
			return PyDict.Of("ok", true);
		}

		public void LogPlugin(string plugin, string level, string text)
		{
			Logs.Add((plugin, level, text));
		}

		public Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin)
		{
			return (prm, ct) =>
			{
				LastToolCall = prm;
				return PyDict.Of("content", Py.L(PyDict.Of("type", "text", "text", "pong")));
			};
		}

		public Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook)
		{
			return (data, ct) =>
			{
				LastHookData = data;
				PyDict outData = (PyDict)Py.DeepCopy(data);
				outData["hooked"] = true;
				return outData;
			};
		}
	}

	private sealed class FakeLauncher : IPluginLauncherBackend
	{
		public readonly List<(string Method, PyDict Args)> Calls = new();
		public Func<string, bool> Support = _ => true;
		public Func<string, PyDict, object> Answer = (m, a) => PyDict.Of("method", m);

		public bool Supports(string method) => Support(method);

		public object Call(string method, PyDict args)
		{
			Calls.Add((method, args));
			return Answer(method, args);
		}
	}

	private sealed class RecordingUi : IPluginUiBackend
	{
		public readonly List<(string Plugin, string Text, string Kind)> Toasts = new();
		public readonly List<(string Plugin, PyDict Payload)> Confirms = new();
		public readonly List<(string Plugin, PyDict Payload)> Prompts = new();
		public readonly List<(string Plugin, string Url)> Opened = new();
		public readonly List<(string Plugin, string Page)> Pages = new();
		public bool ConfirmAnswer = true;
		public string PromptAnswer = "typed";
		public Action<string, string> OnOpenPage;

		public void Toast(string plugin, string text, string kind) => Toasts.Add((plugin, text, kind));
		public Action OnConfirm;
        public bool Confirm(string plugin, PyDict payload)
        {
            Confirms.Add((plugin, payload));
            OnConfirm?.Invoke();
            return ConfirmAnswer;
        }
		public string Prompt(string plugin, PyDict payload) { Prompts.Add((plugin, payload)); return PromptAnswer; }
		public void OpenExternal(string plugin, string url) => Opened.Add((plugin, url));
		public void OpenPage(string plugin, string page) { Pages.Add((plugin, page)); OnOpenPage?.Invoke(plugin, page); }
	}

	private sealed class Rig : IDisposable
	{
		public readonly Env Env = new();
		public readonly FakeHost Host = new();
		public readonly FakeLauncher Launcher = new();
		public readonly RecordingUi Ui = new();
		public readonly PluginHostApi Api;
		public string Plugin = "test-plugin";

		public Rig(params string[] permissions)
		{
			Host.Dirs = Env.Dirs;
			Host.Manifests[Plugin] = Env.Install(Plugin, permissions);
			Api = new PluginHostApi(Host) { Launcher = Launcher, Ui = Ui };
		}

		public void Dispose()
		{
			PluginTools.UnregisterPlugin(Plugin);
			PluginHooks.UnregisterPlugin(Plugin);
			Env.Dispose();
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

	// ───────────────────────────── launcher.call ─────────────────────────────

    [Fact]
    public void SdkAdvertisesOnlyWiredCallsWithoutGrantingThem()
    {
        using var rig = new Rig();
        var info = Assert.IsType<PyDict>(rig.Api.Handle(rig.Plugin, "host.capabilities", new PyDict()));
        Assert.Equal("2.0", info.Get("sdkVersion"));
        Assert.False(Py.Truthy(info.Get("migration")));
        var methods = Py.ListOr(info.Get("launcherMethods"));
        Assert.Contains("extension_capabilities", methods);
        Assert.Contains("list_saves", methods);
        Assert.DoesNotContain("get_settings", methods);
        Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", "list_saves"))));
        Assert.Empty(rig.Launcher.Calls);
    }

    [Fact]
    public void SdkRejectsSecretAndCommandFieldsBeforeReachingLauncher()
    {
        using var rig = new Rig(PluginPermissions.Launcher);
        void Reject(string method, PyDict args)
        {
            Assert.Equal("invalid_args", CodeOf(() =>
                rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", method, "kwargs", args))));
        }
        Reject("get_setting", PyDict.Of("key", "ai_api_key"));
        Reject("save_version_settings", PyDict.Of("version", "1.20", "data", PyDict.Of("pre_launch", "unsupported")));
        Reject("install_mod", PyDict.Of("name", "project", "extra", PyDict.Of("path", "unsupported")));
        Reject("delete_mod", PyDict.Of("filename", "../other.jar"));
        Assert.Empty(rig.Launcher.Calls);
        Assert.Empty(rig.Ui.Confirms);
        rig.Launcher.Answer = (_, _) => PyDict.Of("hidden", false, "login_account", "not-public");
        var row = Assert.IsType<PyDict>(rig.Api.Handle(rig.Plugin, "launcher.call",
            PyDict.Of("method", "get_version_settings", "args", Py.L("game", "1.20"))));
        Assert.True(row.ContainsKey("hidden"));
        Assert.False(row.ContainsKey("login_account"));
    }

    [Fact]
    public void SdkAsksForEachWriteAndCanOnlyManageItsOwnTask()
    {
        using var rig = new Rig(PluginPermissions.Launcher);
        PyDict request = PyDict.Of("method", "backup_save", "args", Py.L("game", "world", "1.20"));
        rig.Ui.ConfirmAnswer = false;
        Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call", request)));
        Assert.Empty(rig.Launcher.Calls);
        rig.Ui.ConfirmAnswer = true;
        rig.Launcher.Answer = (_, _) => "own-task";
        Assert.Equal("own-task", rig.Api.Handle(rig.Plugin, "launcher.call", request));
        var other = PyDict.Of("method", "cancel_task", "args", Py.L("unrelated"));
        Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call", other)));
        rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", "cancel_task", "args", Py.L("own-task")));
        Assert.Equal(2, rig.Launcher.Calls.Count);
        Assert.Equal(3, rig.Ui.Confirms.Count);
    }

    [Fact]
    public void LoaderInstallRequiresAnExplicitTargetAndFreezesConfirmedArguments()
    {
        using var rig = new Rig(PluginPermissions.Launcher);
        var config = TipCL.Core.Launcher.Config.CONFIG;
        var previous = config.data.Copy();
        try
        {
            config.Set("instances_dir", rig.Env.Home);
            string target = TipCL.Core.Launcher.Instances.RootName();
            var args = PyDict.Of("version", "1.20.1", "instance", target, "loader", "Fabric");
            object Install() => rig.Api.Handle(rig.Plugin, "launcher.call",
                PyDict.Of("method", "install_game", "kwargs", args));
            Assert.Throws<PluginRpcException>(() => Install());
            args["loader_version"] = "0.15.11";
            args["instance"] = "missing";
            Assert.Throws<PluginRpcException>(() => Install());
            Assert.Empty(rig.Ui.Confirms);
            args["instance"] = target;
            rig.Ui.ConfirmAnswer = false;
            Assert.Throws<PluginRpcException>(() => Install());
            rig.Ui.ConfirmAnswer = true;
            rig.Ui.OnConfirm = () => rig.Host.Running = false;
            Assert.Throws<PluginRpcException>(() => Install());
            Assert.Empty(rig.Launcher.Calls);
            rig.Host.Running = true;
            rig.Ui.OnConfirm = () => args["loader_version"] = "0.17.0";
            Install();
            Assert.Contains("0.15.11", Py.S(rig.Ui.Confirms[^1].Payload["text"]));
            var dispatched = Assert.Single(rig.Launcher.Calls).Args;
            Assert.Equal(target, dispatched["instance"]);
            Assert.Equal("fabric", dispatched["loader"]);
            Assert.Equal("0.15.11", dispatched["loader_version"]);
        }
        finally { config.Update(previous); }
    }

	[Fact]
	public void LauncherCallRoutesWhitelistedMethods()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", "list_instances", "kwargs", new PyDict()));
		Assert.Single(rig.Launcher.Calls);
		Assert.Equal("list_instances", rig.Launcher.Calls[0].Method);
		Assert.Equal(0, rig.Launcher.Calls[0].Args.Count);

		rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", "mods_list",
			"kwargs", PyDict.Of("instance", "游戏", "version", "1.20.1")));
		Assert.Equal("mods_list", rig.Launcher.Calls[1].Method);
		Assert.Equal("游戏", Py.S(rig.Launcher.Calls[1].Args.Get("instance")));
		Assert.Equal("1.20.1", Py.S(rig.Launcher.Calls[1].Args.Get("version")));
	}

	[Fact]
	public void LauncherCallMergesPositionalAndKeywordArgs()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of(
			"method", "launch_game",
			"args", Py.L("实例A", "1.20.1"),
			"kwargs", PyDict.Of("version", "1.21")));
		PyDict args = rig.Launcher.Calls[0].Args;
		Assert.Equal("实例A", Py.S(args.Get("instance")));
		Assert.Equal("1.21", Py.S(args.Get("version"))); // kwargs 优先
	}

	[Fact]
	public void LauncherCallRejectsUnknownMethodWithUnsupportedMethod()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		string code = CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", "plugins_list")));
		Assert.Equal("unsupported_method", code);
		Assert.Empty(rig.Launcher.Calls);
	}

	[Fact]
	public void LauncherCallWithoutBackendIsUnsupported()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		rig.Api.Launcher = null;
		string code = CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", "list_instances")));
		Assert.Equal("unsupported_method", code);
	}

	[Fact]
	public void LauncherCallRequiresLauncherPermission()
	{
		using Rig rig = new(PluginPermissions.Ui);
		string code = CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call", PyDict.Of("method", "list_instances")));
		Assert.Equal("permission_denied", code);
	}

	[Fact]
	public void LauncherCallRequiresMethod()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call", new PyDict())));
	}

	[Fact]
	public void LauncherCallRejectsTooManyPositionalArgs()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		string code = CodeOf(() => rig.Api.Handle(rig.Plugin, "launcher.call",
			PyDict.Of("method", "list_instances", "args", Py.L(1, 2))));
		Assert.Equal("invalid_args", code);
	}

	// ───────────────────────────── events.* ─────────────────────────────

	[Fact]
	public void SubscribeAcceptsPublicTopicWithoutPermission()
	{
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Handle(rig.Plugin, "events.subscribe", PyDict.Of("topics", Py.L("theme.changed")));
		Assert.Contains("theme.changed", rig.Host.Subs[rig.Plugin]);
	}

	[Fact]
	public void SubscribeRequiresLauncherForLauncherTopics()
	{
		using Rig rig = new(PluginPermissions.Ui);
		string code = CodeOf(() => rig.Api.Handle(rig.Plugin, "events.subscribe", PyDict.Of("topics", Py.L("game.started"))));
		Assert.Equal("permission_denied", code);
	}

	[Fact]
	public void SubscribeAllowsWildcardWithoutPermissionButDeliveryFilters()
	{
		// 通配主题不查权限（Windows 版同口径），投递时按 topic 权限过滤 —— 这条用例只锁定「订阅被接受」。
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Handle(rig.Plugin, "events.subscribe", PyDict.Of("topic", "game.*"));
		Assert.Contains("game.*", rig.Host.Subs[rig.Plugin]);
		rig.Api.Handle(rig.Plugin, "events.unsubscribe", PyDict.Of("topics", Py.L("game.*")));
		Assert.Empty(rig.Host.Subs[rig.Plugin]);
	}

	[Fact]
	public void SubscribeRequiresTopics()
	{
		using Rig rig = new(PluginPermissions.Ui);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "events.subscribe", new PyDict())));
	}

	// ───────────────────────────── ui.* ─────────────────────────────

	[Fact]
	public void UiToastReachesBackend()
	{
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Handle(rig.Plugin, "ui.toast", PyDict.Of("text", "你好", "kind", "success"));
		Assert.Single(rig.Ui.Toasts);
		Assert.Equal(("你好", "success"), (rig.Ui.Toasts[0].Text, rig.Ui.Toasts[0].Kind));
	}

	[Fact]
	public void UiToastValidatesKindAndText()
	{
		using Rig rig = new(PluginPermissions.Ui);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.toast", PyDict.Of("text", "x", "kind", "loud"))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.toast", PyDict.Of("text", "  "))));
	}

	[Fact]
	public void UiCallsNeedUiPermission()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.toast", PyDict.Of("text", "x"))));
	}

	[Fact]
	public void UiCallsWithoutBackendAreUnsupported()
	{
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Ui = null;
		Assert.Equal("unsupported", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.toast", PyDict.Of("text", "x"))));
	}

	[Fact]
	public void UiConfirmAndPromptReturnBackendAnswers()
	{
		using Rig rig = new(PluginPermissions.Ui);
		object confirmed = rig.Api.Handle(rig.Plugin, "ui.confirm", PyDict.Of("title", "确定吗", "text", "真的", "ok", "删除"));
		Assert.Equal(true, confirmed);
		Assert.Equal("删除", Py.S(rig.Ui.Confirms[0].Payload.Get("ok")));

		rig.Ui.PromptAnswer = "填的内容";
		object typed = rig.Api.Handle(rig.Plugin, "ui.prompt", PyDict.Of("title", "输入", "placeholder", "写点什么"));
		Assert.Equal("填的内容", typed);
		Assert.Equal("写点什么", Py.S(rig.Ui.Prompts[0].Payload.Get("placeholder")));
	}

	[Fact]
	public void UiConfirmRequiresTitleOrText()
	{
		using Rig rig = new(PluginPermissions.Ui);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.confirm", new PyDict())));
	}

	[Fact]
	public void UiOpenExternalOnlyHttpAndHttps()
	{
		using Rig rig = new(PluginPermissions.Ui);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.openExternal", PyDict.Of("url", "file:///etc/passwd"))));
		rig.Api.Handle(rig.Plugin, "ui.openExternal", PyDict.Of("url", "https://example.com/a?b=1"));
		Assert.Equal("https://example.com/a?b=1", rig.Ui.Opened[0].Url);
	}

	[Fact]
	public void UiOpenPageGoesToBackend()
	{
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Handle(rig.Plugin, "ui.openPage", PyDict.Of("page", "dashboard"));
		Assert.Equal(("test-plugin", "dashboard"), (rig.Ui.Pages[0].Plugin, rig.Ui.Pages[0].Page));
	}

	[Fact]
	public void UiOverlayUpdateIsUnsupportedNotMethodNotFound()
	{
		using Rig rig = new(PluginPermissions.Ui, PluginPermissions.UiOverlay);
		Assert.Equal("unsupported", CodeOf(() => rig.Api.Handle(rig.Plugin, "ui.overlayUpdate", PyDict.Of("id", "x"))));
	}

	// ───────────────────────────── tools.* ─────────────────────────────

	[Fact]
	public void ToolsRegisterAppearsInSchemaSelectionAndExecutes()
	{
		using Rig rig = new(PluginPermissions.AiTools);
		rig.Api.Handle(rig.Plugin, "tools.register", PyDict.Of("tool", PyDict.Of(
			"name", "sample_ping",
			"description", "ping 一下",
			"parameters", PyDict.Of("type", "object", "properties", new PyDict()))));

		PluginToolEntry entry = PluginTools.Get("sample_ping");
		Assert.NotNull(entry);
		Assert.Equal("test-plugin", entry.Plugin);
		// 内置工具表不含插件工具（否则冲突检查会把插件自己的工具当成内置的，永远注册不上）
		Assert.DoesNotContain(Tools.Names(), n => n == "sample_ping");

		// 工具选择：插件工具常驻（不受关键词影响）
		List<object> schemas = Tools.SelectToolSchemas(new List<object> { PyDict.Of("role", "user", "content", "你好") });
		Assert.Contains(schemas, s => Tools.SchemaName(s) == "sample_ping");

		// 执行：走宿主执行体（假宿主回 pong）
		ToolRunner runner = new ToolRunner(new NoopBackend()) { PermissionMode = "yolo" };
		ToolCall call = new ToolCall("call-1", "sample_ping", new PyDict());
		string result = runner.RunAsync(call).GetAwaiter().GetResult();
		Assert.Equal("pong", result);
		Assert.Equal("sample_ping", Py.S(rig.Host.LastToolCall.Get("name")));
		Assert.Equal("test-plugin", Py.S(rig.Host.LastToolCall.Get("plugin")));
		Assert.Equal(ToolCallStatus.COMPLETED, call.status);

		rig.Api.Handle(rig.Plugin, "tools.unregister", PyDict.Of("name", "sample_ping"));
		Assert.Null(PluginTools.Get("sample_ping"));
	}

	[Fact]
	public void ToolsRegisterRejectsBuiltinNameAndForeignOwner()
	{
		using Rig rig = new(PluginPermissions.AiTools);
		Assert.Equal("conflict", CodeOf(() => rig.Api.Handle(rig.Plugin, "tools.register",
			PyDict.Of("tool", PyDict.Of("name", "launch_game", "description", "x")))));

		PluginTools.Register(new PluginToolEntry { Plugin = "other-plugin", Name = "taken_tool" });
		try
		{
			string code = CodeOf(() => rig.Api.Handle(rig.Plugin, "tools.register",
				PyDict.Of("tool", PyDict.Of("name", "taken_tool", "description", "x"))));
			Assert.Equal("conflict", code);
		}
		finally
		{
			PluginTools.Unregister("other-plugin", "taken_tool");
		}
	}

	[Fact]
	public void ToolsRegisterNeedsAiToolsPermissionAndValidName()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, "tools.register",
			PyDict.Of("tool", PyDict.Of("name", "x", "description", "x")))));

		using Rig ok = new(PluginPermissions.AiTools);
		Assert.Equal("invalid_args", CodeOf(() => ok.Api.Handle(ok.Plugin, "tools.register",
			PyDict.Of("tool", PyDict.Of("name", "有空格 的名字", "description", "x")))));
		Assert.Equal("invalid_args", CodeOf(() => ok.Api.Handle(ok.Plugin, "tools.register", new PyDict())));
	}

	[Fact]
	public void PluginToolDefaultsToWriteWhenSideEffectIsUndeclared()
	{
		using Rig rig = new(PluginPermissions.AiTools);
		rig.Api.Handle(rig.Plugin, "tools.register", PyDict.Of("tool", PyDict.Of("name", "undeclared_tool")));
		ToolMetaInfo meta = ToolMeta.Get("undeclared_tool");
		Assert.NotNull(meta);
		Assert.False(meta!.@readonly);
		Assert.Equal("write_local", meta.side_effect);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "tools.register",
			PyDict.Of("tool", PyDict.Of("name", "bad_effect", "sideEffect", "sideways")))));
	}

	private sealed class NoopBackend : ToolRunner.IBackend
	{
		public System.Threading.Tasks.Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
			=> System.Threading.Tasks.Task.FromResult<T?>(default);
	}

	// ───────────────────────────── hooks.* ─────────────────────────────

	[Fact]
	public void HooksRegisterAndInvoke()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		rig.Api.Handle(rig.Plugin, "hooks.register", PyDict.Of("hook", "launch.before", "priority", 5));
		Assert.True(PluginHooks.Any("launch.before"));
		Assert.Contains("launch.before", PluginHooks.HooksOf(rig.Plugin));

		PyDict data = PyDict.Of("instance", "A", "gameArgs", Py.L("--x"));
		PyDict outData = PluginHooks.Invoke("launch.before", data);
		Assert.True(Py.Truthy(outData.Get("hooked")));
		Assert.Equal("A", Py.S(rig.Host.LastHookData.Get("instance")));

		rig.Api.Handle(rig.Plugin, "hooks.unregister", PyDict.Of("hook", "launch.before"));
		Assert.False(PluginHooks.Any("launch.before"));
	}

	[Fact]
	public void HooksRegisterValidatesHookAndPermission()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "hooks.register", PyDict.Of("hook", "nope.before"))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "hooks.register", new PyDict())));

		using Rig uiOnly = new(PluginPermissions.Ui);
		Assert.Equal("permission_denied", CodeOf(() => uiOnly.Api.Handle(uiOnly.Plugin, "hooks.register", PyDict.Of("hook", "game.exit"))));

		// AI 执行链上的钩子：Linux 侧还没有调用点，一律 unsupported（不假装注册成功）
		using Rig aiOnly = new(PluginPermissions.AiTools, PluginPermissions.AiSessions);
		Assert.Equal("unsupported", CodeOf(() => aiOnly.Api.Handle(aiOnly.Plugin, "hooks.register", PyDict.Of("hook", "ai.tool.before"))));
		Assert.Equal("unsupported", CodeOf(() => aiOnly.Api.Handle(aiOnly.Plugin, "hooks.register", PyDict.Of("hook", "ai.turn.before"))));
	}

	[Fact]
	public void FailingHookReportsFailureAndKeepsData()
	{
		using Rig rig = new(PluginPermissions.Launcher);
		string failedHook = "";
		string failedError = "";
		PluginHooks.OnFailure = (plugin, hook, message, data) =>
		{
			failedHook = hook;
			failedError = message;
		};
		try
		{
			PyDict data = PyDict.Of("instance", "A");
			PluginHooks.Register(rig.Plugin, "launch.before", 0, (d, ct) => throw new InvalidOperationException("boom"));
			PyDict outData = PluginHooks.Invoke("launch.before", data);
			Assert.Equal("launch.before", failedHook);
			Assert.Contains("boom", failedError);
			Assert.Equal("A", Py.S(outData.Get("instance")));   // 钩子炸了 = 不改，数据仍在
		}
		finally
		{
			PluginHooks.UnregisterPlugin(rig.Plugin);
			PluginHooks.OnFailure = null;
		}
	}

	// ───────────────────────────── plugin.* / attachments.* ─────────────────────────────

	[Fact]
	public void PluginInfoReportsManifestAndRuntimeState()
	{
		using Rig rig = new(PluginPermissions.Ui);
		PyDict info = (PyDict)rig.Api.Handle(rig.Plugin, "plugin.info", new PyDict());
		Assert.Equal("test-plugin", Py.S(info.Get("id")));
		Assert.Equal("1.2.3", Py.S(info.Get("version")));
		Assert.Equal("running", Py.S(info.Get("state")));
		Assert.Equal(true, info.Get("running"));
		Assert.Contains("ui", Py.ListOr(info.Get("permissions")).Select(Py.S));
		Assert.Equal(rig.Env.Dirs.PluginDir("test-plugin"), Py.S(info.Get("dir")));
	}

	[Fact]
	public void PluginReloadRunsRealReloadInBackground()
	{
		using Rig rig = new(PluginPermissions.Ui);
		rig.Api.Handle(rig.Plugin, "plugin.reload", new PyDict());
		DateTime deadline = DateTime.UtcNow.AddSeconds(5);
		while (rig.Host.Reloads == 0 && DateTime.UtcNow < deadline)
		{
			Thread.Sleep(20);
		}
		Assert.Equal(1, rig.Host.Reloads);
	}

	[Fact]
	public void AttachmentsSaveWritesIntoPluginDataDir()
	{
		using Rig rig = new(PluginPermissions.AiTools);
		byte[] png = { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
		List<object> saved = (List<object>)rig.Api.Handle(rig.Plugin, "attachments.save", PyDict.Of("images",
			Py.L(PyDict.Of("data", Convert.ToBase64String(png), "mediaType", "image/png", "name", "a.png"))));
		Assert.Single(saved);
		PyDict row = (PyDict)saved[0];
		string path = Py.S(row.Get("path"));
		Assert.True(File.Exists(path));
		Assert.Equal(png, File.ReadAllBytes(path));
		Assert.StartsWith(rig.Env.Dirs.DataDir("test-plugin"), path);
		Assert.Equal("a.png", Py.S(row.Get("name")));
		Assert.NotNull(PluginAttachments.Resolve(rig.Env.Dirs, "test-plugin", Py.S(row.Get("id"))));
	}

	[Fact]
	public void AttachmentsSaveRejectsEmptyOversizeAndBadBase64()
	{
		using Rig rig = new(PluginPermissions.AiTools);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "attachments.save", PyDict.Of("images",
			Py.L(PyDict.Of("data", ""))))));
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "attachments.save", PyDict.Of("images",
			Py.L(PyDict.Of("data", "不是 base64！"))))));
		byte[] big = new byte[PluginAttachments.MaxBytes + 1];
		string huge = Convert.ToBase64String(big);
		Assert.Equal("invalid_args", CodeOf(() => rig.Api.Handle(rig.Plugin, "attachments.save", PyDict.Of("images",
			Py.L(PyDict.Of("data", huge))))));
	}

	// ───────────────────────────── 未知方法 / 权限口径 ─────────────────────────────

	[Fact]
	public void UnknownMethodsStayMethodNotFound()
	{
		using Rig rig = new(PluginPermissions.Launcher, PluginPermissions.AiTools);
		Assert.Equal("-32601", CodeOf(() => rig.Api.Handle(rig.Plugin, "not.a.method", new PyDict())));
		// AI / 凭据 / 预设这一支已经接上：没权限时应是 permission_denied，不再是「方法不存在」
		foreach (string method in new[] { "llm.providers", "credentials.resolve", "ai.chats.list", "ai.chats.create" })
		{
			Assert.Equal("permission_denied", CodeOf(() => rig.Api.Handle(rig.Plugin, method, new PyDict())));
		}
	}

	// ───────────────────────────── Topic 规则 ─────────────────────────────

	[Fact]
	public void TopicRulesMatchNodeHost()
	{
		Assert.Null(PluginTopics.PermissionFor("theme.changed"));
		Assert.Null(PluginTopics.PermissionFor("plugins.changed"));
		Assert.Equal(PluginPermissions.AiSessions, PluginTopics.PermissionFor("ai.event"));
		Assert.Equal(PluginPermissions.Launcher, PluginTopics.PermissionFor("game.started"));
		Assert.True(PluginTopics.Matches("game.*", "game.started"));
		Assert.False(PluginTopics.Matches("game.*", "game"));
		Assert.True(PluginTopics.Matches("*", "anything"));
		Assert.True(PluginTopics.Matches("task.progress", "task.progress"));
		Assert.False(PluginTopics.Matches("task", "task.progress"));
	}

	// ───────────────────────────── /bin/sh 假宿主：event 通知 ─────────────────────────────

	[Fact]
	public void FakeHostReceivesEventForSubscribedTopic()
	{
		if (OperatingSystem.IsWindows())
		{
			return; // /bin/sh 假宿主只在类 Unix 上有意义
		}
		using Env env = new();
		string seen = Path.Combine(env.Home, "events.ndjson");
		env.Install("sh-sub", PluginPermissions.Launcher);
		string script = WriteEventHost(env.Home, seen);
		using PluginRuntime rt = new PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "1.3.0");
		rt.Locate = _ => new NodeRuntime.NodeInfo { Path = "/bin/sh", Version = "22.0.0", Source = "fake" };
		rt.HostFactory = (node, hostScript, token) => new NodeHostProcess(node, script, token, enableSourceMaps: false);
		try
		{
			PyDict load = rt.Start("sh-sub");
			Assert.True(Py.Truthy(load.Get("ok")), Py.S(load.Get("error")));
			Assert.True(WaitUntil(() => rt.SubscriptionsOf("sh-sub").Contains("game.started")),
				"宿主没有送来 events.subscribe；收到：" + string.Join(",", rt.SubscriptionsOf("sh-sub")));

			int delivered = rt.Publish("game.started", PyDict.Of("instance", "A", "version", "1.20.1", "pid", 42));
			Assert.Equal(1, delivered);

			DateTime deadline = DateTime.UtcNow.AddSeconds(8);
			string line = "";
			while (DateTime.UtcNow < deadline)
			{
				if (File.Exists(seen))
				{
					line = File.ReadAllLines(seen).FirstOrDefault(l => l.Contains("\"topic\":\"game.started\"")) ?? "";
					if (line.Length > 0)
					{
						break;
					}
				}
				Thread.Sleep(40);
			}
			Assert.Contains("\"method\":\"event\"", line);
			Assert.Contains("\"plugins\":[\"sh-sub\"]", line);
			Assert.Contains("\"instance\":\"A\"", line);
			_out.WriteLine("event line: " + line);
		}
		finally
		{
			try { rt.Stop("sh-sub"); } catch (Exception) { }
		}
	}

	// ───────────────────────────── 真 Node 端到端 ─────────────────────────────

	/// <summary>
	/// sample 插件在 apply 里：toast + 注册 AI 工具 + 注册启动钩子。
	/// 然后跑一次「启动流程」的假实现（LaunchHooks.Before），断言钩子真的从宿主执行、参数被改回来了。
	/// </summary>
	[Fact]
	public void NodePluginDrivesUiToolsAndLaunchHooks()
	{
		using Env env = new();
		NodeRuntime.NodeInfo node = NodeRuntime.Locate(env.Dirs);
		if (node == null)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+，真 Node 用例跳过（CI 允许）");
			return;
		}
		_out.WriteLine("node = " + node.Path + " v" + node.Version);
		string id = "e2e-host";
		env.Install(id, PluginPermissions.Ui, PluginPermissions.AiTools, PluginPermissions.Launcher);
		File.WriteAllText(Path.Combine(env.Dirs.PluginDir(id), "main.js"), SamplePluginJs);

		using PluginHost host = new PluginHost(env.Dirs, "1.3.0");
		RecordingUi ui = new RecordingUi();
		host.Runtime.Api.Ui = ui;
		PluginHooks.OnFailure = null;
		PluginRuntime rt = host.Runtime;
		try
		{
            // The self-reload test exercises the same reviewed install and grants as production.
            var maintenance = host.Management();
            maintenance.Entries = () => new List<PyDict>();
            using var plan = maintenance.PrepareLocal(env.Dirs.PluginDir(id));
            maintenance.Execute(plan);
            var activation = host.ApproveAndEnable(id, host.Info(id).Manifest.Permissions);
            PyDict started = PyDict.Of("ok", host.IsRunning(id), "error", activation.Get("error"));
			_out.WriteLine("start = " + PyJson.Dumps(started));
			Assert.True(Py.Truthy(started.Get("ok")), Py.S(started.Get("error")));

			Assert.True(WaitUntil(() => ui.Toasts.Count > 0, 8000), "插件没有调 ui.toast");
			Assert.Equal("来自插件的提示", ui.Toasts[0].Text);
			Assert.Equal("success", ui.Toasts[0].Kind);

			Assert.True(WaitUntil(() => PluginTools.Get("e2e_ping") != null, 8000), "插件没有注册工具");
			PluginToolEntry entry = PluginTools.Get("e2e_ping");
			Assert.Equal(id, entry.Plugin);
			Assert.Contains("e2e_ping", PluginTools.Schemas().Select(Tools.SchemaName));

			ToolRunner runner = new ToolRunner(new NoopBackend()) { PermissionMode = "yolo" };
			ToolCall call = new ToolCall("call-e2e", "e2e_ping", PyDict.Of("text", "你好"));
			string result = runner.RunAsync(call).GetAwaiter().GetResult();
			_out.WriteLine("tool result = " + result);
			Assert.Equal("pong:你好", result);
			Assert.Equal(ToolCallStatus.COMPLETED, call.status);

			Assert.True(WaitUntil(() => PluginHooks.Any("launch.before"), 8000), "插件没有注册启动钩子");

			// 「启动流程」的假实现：真实调用点就是 LaunchCore 里这一句（这里不拉进程，只验钩子链）
			List<string> cmd = new List<string> { "/usr/bin/java", "-Xmx2G", "-cp", "a.jar:b.jar", "net.minecraft.client.main.Main", "--version", "1.20.1" };
			List<string> log = new List<string>();
			var (hooked, pluginEnv) = LaunchHooks.Before(cmd, "net.minecraft.client.main.Main", "实例A", "1.20.1", PyDict.Of("name", "Steve"), t => log.Add(t));
			_out.WriteLine("hooked cmd = " + string.Join(" ", hooked));
			Assert.Equal("--from-plugin", hooked[hooked.Count - 1]);
			Assert.Equal(cmd.Take(cmd.Count).ToArray(), hooked.Take(cmd.Count).ToArray());
			Assert.Equal(new[] { "--version", "1.20.1" }, hooked.Skip(hooked.Count - 3).Take(2).ToArray());
			Assert.Null(pluginEnv);

			// plugin.reload = unload + load：插件 apply 再跑一遍（toast 计数 +1）
			int before = ui.Toasts.Count;
			rt.Api.Handle(id, "plugin.reload", new PyDict());
			Assert.True(WaitUntil(() => ui.Toasts.Count > before, 15000),
				"plugin.reload 没有真的重载插件；toast=" + ui.Toasts.Count + " log=" + host.ReadLog(id));
			Assert.True(WaitUntil(() => PluginTools.Get("e2e_ping") != null, 8000), "重载后工具没有重新注册");
			Assert.True(PluginHooks.Any("launch.before"));

			// Stop 之后注册要清掉：死掉的插件不能继续占着工具名/钩子
			host.Stop(id);
			Assert.True(WaitUntil(() => PluginTools.Get("e2e_ping") == null, 5000), "Stop 后工具还在");
			Assert.False(PluginHooks.Any("launch.before"));
		}
		finally
		{
			PluginHooks.OnFailure = null;
			try { host.Stop(id); } catch (Exception) { }
			PluginTools.UnregisterPlugin(id);
			PluginHooks.UnregisterPlugin(id);
		}
	}

	/// <summary>工具取消透传：C# 侧取消 → tool.cancel → 宿主 abort → 插件看到 signal.aborted。</summary>
	[Fact]
	public void NodePluginToolCancelReachesHost()
	{
		using Env env = new();
		NodeRuntime.NodeInfo node = NodeRuntime.Locate(env.Dirs);
		if (node == null)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+，真 Node 用例跳过（CI 允许）");
			return;
		}
		string id = "e2e-cancel";
		env.Install(id, PluginPermissions.Ui, PluginPermissions.AiTools, PluginPermissions.Launcher);
		File.WriteAllText(Path.Combine(env.Dirs.PluginDir(id), "main.js"), SamplePluginJs);
		string marker = Path.Combine(env.Dirs.DataDir(id), "slow-aborted.txt");
		PluginHooks.OnFailure = null;
		using PluginRuntime rt = new PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "1.3.0");
		rt.Api.Ui = new RecordingUi();
		try
		{
			PyDict st = rt.Start(id);
			Assert.True(Py.Truthy(st.Get("ok")), Py.S(st.Get("error")));
			Assert.True(WaitUntil(() => PluginTools.Get("e2e_slow") != null, 8000), "慢工具没有注册：" + PyJson.Dumps(PluginTools.All().Select(t => t.Name).ToList()));

			ToolRunner runner = new ToolRunner(new NoopBackend()) { PermissionMode = "yolo" };
			ToolCall call = new ToolCall("call-slow", "e2e_slow", new PyDict());
			string started = Path.Combine(env.Dirs.DataDir(id), "slow-started.txt");
			using CancellationTokenSource cts = new CancellationTokenSource();
			Task<string> running = Task.Run(() => runner.RunAsync(call, cts.Token));
			Assert.True(WaitUntil(() => File.Exists(started), 15000), "慢工具没有真的开始跑");
			cts.CancelAfter(250); // 起跑之后再取消：保证取消打在进行中的调用上
			string result = running.GetAwaiter().GetResult();
			_out.WriteLine("cancel result = " + result);
			Assert.Contains("cancelled", result);
			Assert.Equal(ToolCallStatus.DENIED, call.status);

			// 文件先被创建、内容后写进去:只看 Exists 会读到空串(CI 上就这样抖了一次),等内容落定
			Assert.True(WaitUntil(() =>
			{
				try
				{
					return File.Exists(marker) && File.ReadAllText(marker) == "aborted";
				}
				catch (IOException)
				{
					return false;
				}
			}, 8000), "宿主没有把 tool.cancel 转给插件(marker 内容不是 aborted)");
		}
		finally
		{
			PluginHooks.OnFailure = null;
			try { rt.Stop(id); } catch (Exception) { }
			PluginTools.UnregisterPlugin(id);
			PluginHooks.UnregisterPlugin(id);
		}
	}

	/// <summary>钩子抛错：游戏照常启动（命令不变），插件日志里有一行，且订阅了 hook.failed 的插件收到广播。</summary>
	[Fact]
	public void NodePluginHookFailureIsLoggedAndBroadcast()
	{
		using Env env = new();
		NodeRuntime.NodeInfo node = NodeRuntime.Locate(env.Dirs);
		if (node == null)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+，真 Node 用例跳过（CI 允许）");
			return;
		}
		string id = "e2e-hookfail";
		env.Install(id, PluginPermissions.Launcher);
		File.WriteAllText(Path.Combine(env.Dirs.PluginDir(id), "main.js"), FailHookPluginJs);
		string seen = Path.Combine(env.Dirs.DataDir(id), "failed.json");

		using PluginHost host = new PluginHost(env.Dirs, "1.3.0");
		try
		{
			PyDict started = host.Start(id);
			Assert.True(Py.Truthy(started.Get("ok")), Py.S(started.Get("error")));
			Assert.True(WaitUntil(() => PluginHooks.Any("launch.before"), 8000), "插件没有注册钩子");
			Assert.True(WaitUntil(() => host.Runtime.SubscriptionsOf(id).Contains("hook.failed"), 8000),
				"插件没有订阅 hook.failed；收到：" + string.Join(",", host.Runtime.SubscriptionsOf(id)));

			List<string> cmd = new List<string> { "/usr/bin/java", "-cp", "a.jar", "net.minecraft.client.main.Main", "--version", "1.20.1" };
			var (hooked, _) = LaunchHooks.Before(cmd, "net.minecraft.client.main.Main", "实例A", "1.20.1", new PyDict(), _ => { });
			Assert.Equal(cmd, hooked);   // 钩子炸了 → 启动命令原样，游戏照样能起

			Assert.True(WaitUntil(() => File.Exists(seen) && new FileInfo(seen).Length > 0, 8000),
				"hook.failed 没有广播到插件；日志：\n" + host.ReadLog(id));
			string payload = File.ReadAllText(seen);
			_out.WriteLine("hook.failed payload = " + payload);
			Assert.Contains("launch.before", payload);
			Assert.Contains("boom", payload);
			Assert.Contains("hook", host.ReadLog(id));
		}
		finally
		{
			PluginHooks.OnFailure = null;
			try { host.Stop(id); } catch (Exception) { }
			PluginTools.UnregisterPlugin(id);
			PluginHooks.UnregisterPlugin(id);
		}
	}

	private const string SamplePluginJs = """
		const { writeFileSync } = require('node:fs');
		const { join } = require('node:path');
		module.exports = {
		  async apply(ctx) {
		    ctx.logger.info('activate ' + ctx.id);
		    await ctx.ui.toast('来自插件的提示', 'success');
		    ctx.tools.register({
		      name: 'e2e_ping',
		      description: 'ping 一下',
		      parameters: { type: 'object', properties: { text: { type: 'string' } } },
		      execute: async (args) => ({ content: [{ type: 'text', text: 'pong:' + (args.text ?? '') }] })
		    });
		    ctx.hooks.register('launch.before', (data) => {
		      const out = Object.assign({}, data);
		      out.gameArgs = (data.gameArgs ?? []).concat(['--from-plugin']);
		      return out;
		    });
		    ctx.tools.register({
		      name: 'e2e_slow',
		      description: '等取消的慢工具',
		      parameters: { type: 'object', properties: {} },
		      execute: async (args, exec) => new Promise((resolve) => {
		        // 先落一个「工具真的开始跑了」的标记:取消要打在进行中的调用上
		        writeFileSync(join(ctx.paths.data, 'slow-started.txt'), 'started');
		        const done = () => {
		          writeFileSync(join(ctx.paths.data, 'slow-aborted.txt'), 'aborted');
		          resolve({ content: [{ type: 'text', text: 'aborted' }] });
		        };
		        if (exec && exec.signal && exec.signal.aborted) { done(); return; }
		        if (exec && exec.signal) {
		          exec.signal.addEventListener('abort', done, { once: true });
		          // 挂监听之前那一刻可能已经 abort 了(AbortSignal 不会重放)，补一次检查
		          if (exec.signal.aborted) done();
		        }
		      })
		    });
		  }
		};
		""";

	private const string FailHookPluginJs = """
		const { writeFileSync } = require('node:fs');
		const { join } = require('node:path');
		module.exports = {
		  async apply(ctx) {
		    ctx.events.on('hook.failed', (data) => {
		      writeFileSync(join(ctx.paths.data, 'failed.json'), JSON.stringify(data));
		    });
		    ctx.hooks.register('launch.before', () => { throw new Error('boom'); });
		  }
		};
		""";

	private static string WriteEventHost(string dir, string seenPath)
	{
		string path = Path.Combine(dir, "event-host.sh");
		string body = """
			#!/bin/sh
			printf '%s\n' '{"id":1,"method":"host.hello","params":{"hostVersion":"fake-1.0.0","webPort":0,"pid":42}}'
			while IFS= read -r line; do
			  case "$line" in
			    *'"method":"plugin.load"'*)
			      id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
			      printf '%s\n' "{\"id\":$id,\"result\":{\"ok\":true}}"
			      printf '%s\n' '{"id":2,"method":"events.subscribe","params":{"topics":["game.started"],"plugin":"sh-sub"}}'
			      ;;
			    *'"method":"events.subscribe"'*)
			      id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
			      printf '%s\n' "{\"id\":$id,\"result\":null}"
			      ;;
			    *'"method":"event"'*)
			      printf '%s\n' "$line" >> 'SEEN'
			      ;;
			    *)
			      id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
			      if [ -n "$id" ]; then printf '%s\n' "{\"id\":$id,\"result\":null}"; fi
			      ;;
			  esac
			done
			""";
		File.WriteAllText(path, body.Replace("\r\n", "\n").Replace("SEEN", seenPath), new UTF8Encoding(false));
		if (!OperatingSystem.IsWindows())
		{
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
		return path;
	}
}
