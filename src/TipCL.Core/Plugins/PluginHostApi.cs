// i18n:ignore-file（宿主↔扩展协议用的错误文案/日志，不是界面文案；界面文案一律走 Tr）
// 扩展宿主 API（DESIGN §4）：Node 宿主发来的请求在这里分发，按 manifest 权限逐项检查。
//
// 这一层只做「协议 → 能力」的翻译与校验，具体能力由三方面提供：
//   · <see cref="IPluginHostApiHost"/>：运行时（PluginRuntime）—— 清单/权限/订阅/重载/日志/宿主执行体；
//   · <see cref="IPluginLauncherBackend"/>：启动器能力（App 用 InProcessApi 实现；Core 不引用 App）；
//   · <see cref="IPluginUiBackend"/>：Toast / 确认框 / 输入框 / 打开链接 / 打开页面（App 实现在真 UI 上跑）。
//
// 错误码口径（与 Windows 版 PluginHostApi.cs 一致，除 launcher.call 的白名单）：
//   · -32601（method_not_found）：本层不认识的方法；
//   · unsupported：认识但 Linux 侧没有承载（ui.overlayUpdate、未接上的 launcher 方法、secret 配置）；
//   · permission_denied：manifest 没声明对应权限；
//   · invalid_args：参数缺失 / 形状不对 / 超限；
//   · unsupported_method：launcher.call 的方法不在白名单里（只这一处，不和 -32601 混用）；
//   · llm_error：llm.* 的供应商/端点/模型列表错误（不含密钥明文）。
//
// 这一支新增：llm.*（providers/models/stream/abort）、credentials.*（resolve/set/status）、
// ai.chats.*（create/list/events/send/cancel/open/state）、presets.*（register/unregister/list）。
// 另外接上 v2 契约的 tasks.*（任务列表）与 worlds.*（存档发现）；app.ready 由 App 启动桥广播。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Core.Plugins;

/// <summary>launcher.call 的后端：白名单方法 → Linux 的 IApi（App 层实现）。</summary>
public interface IPluginLauncherBackend
{
	/// <summary>这个名字在白名单里且真的接上了。</summary>
	bool Supports(string method);

	/// <summary>调用一个白名单方法（args 已是关键字参数）。</summary>
	object Call(string method, PyDict args);
}

/// <summary>ui.* 的后端：Toast / 确认框 / 输入框 / 打开链接 / 打开页面。</summary>
public interface IPluginUiBackend
{
	void Toast(string plugin, string text, string kind);

	/// <summary>确认框；宿主不在（无窗口）时返回 false（与 Windows 版「无人可问 = 否」同一口径）。</summary>
	bool Confirm(string plugin, PyDict payload);

	/// <summary>输入框；取消 / 无窗口返回 null。</summary>
	string Prompt(string plugin, PyDict payload);

	void OpenExternal(string plugin, string url);

	/// <summary>打开本扩展的页面贡献（找不到时抛 <see cref="PluginRpcException"/> invalid_args）。</summary>
	void OpenPage(string plugin, string page);

	/// <summary>
	/// ai.chats.open：在 AI 页聚焦某个对话。默认实现回 unsupported（测试/无头宿主可以只实现前面的方法）。
	/// </summary>
	void OpenChat(string plugin, string chatId, string view)
		=> throw new PluginRpcException("unsupported", "Linux 版没有接上 AI 页承载，ai.chats.open 暂不可用");
}

/// <summary>宿主 API 需要运行时提供的能力（PluginRuntime 实现；测试可以给假宿主）。</summary>
public interface IPluginHostApiHost
{
	PluginDirs Dirs { get; }

	PluginManifest RequireManifest(string plugin);

	void RequirePermission(PluginManifest m, string permission);

	bool IsRunning(string plugin);

	string StateOf(string plugin);

	void SubscribeTopic(string plugin, string topic);

	void UnsubscribeTopic(string plugin, string topic);

	/// <summary>把一条事件发给指定扩展（宿主合成一条 event 通知）。</summary>
	void EmitToPlugins(string topic, object data, IList<string> plugins);

	/// <summary>按订阅表/权限广播一条事件（AI 会话事件走这条）。</summary>
	void PublishEvent(string topic, object data);

	/// <summary>真实重载（unload + load）。</summary>
	PyDict ReloadPlugin(string plugin);

	void LogPlugin(string plugin, string level, string text);

	/// <summary>工具执行体：把一次调用转成宿主的 tool.execute 请求（取消时发 tool.cancel）。</summary>
	Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin);

	/// <summary>钩子执行体：把一次调用转成宿主的 hook.invoke 请求。</summary>
	Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook);
}

/// <summary>宿主 API 分发器。</summary>
public sealed class PluginHostApi
{
	/// <summary>launcher.call 唯一允许的方法集（其余一律 unsupported_method）。</summary>
    public static readonly string[] LauncherMethods = PluginLauncherCatalog.Parameters.Keys.ToArray();
    private static readonly Dictionary<string, string[]> LauncherParams = PluginLauncherCatalog.Parameters;

    private readonly Dictionary<string, string> _ownedTasks = new(StringComparer.Ordinal);

	private readonly IPluginHostApiHost _host;

	private readonly Dictionary<string, SecretStore> _secrets = new Dictionary<string, SecretStore>(StringComparer.Ordinal);

	public PluginHostApi(IPluginHostApiHost host)
	{
		_host = host ?? throw new ArgumentNullException(nameof(host));
		Llm = new PluginLlm();
		Sessions = new PluginSessions(_host);
		Tasks = new PluginTasks(_host);
		Sessions.Confirm = (plugin, label, reason) =>
		{
			IPluginUiBackend? ui = Ui;
			if (ui == null)
			{
				return false;
			}
			try
			{
				return ui.Confirm(plugin, PyDict.Of("title", I18nCore.Tr("写操作确认"), "text", label + "\n" + reason));
			}
			catch (Exception)
			{
				return false;
			}
		};
		Sessions.Open = (plugin, chatId, view) =>
		{
			IPluginUiBackend? ui = Ui;
			ui?.OpenChat(plugin, chatId, view);
		};
	}

	/// <summary>LLM 服务（llm.*）。</summary>
	public PluginLlm Llm { get; }

	/// <summary>AI 会话服务（ai.chats.*）。App 可设置 Sessions.RunnerFactory 注入真实工具后端。</summary>
	public PluginSessions Sessions { get; }

	/// <summary>任务列表服务（tasks.*）。App 在启动桥里设置 Backend（TaskStore 实现）。</summary>
	public PluginTasks Tasks { get; }

	/// <summary>存档发现服务（worlds.*）。纯 Core，不需要 App 注入。</summary>
	public PluginWorlds Worlds { get; } = new PluginWorlds();

	/// <summary>秘密存储工厂（plugin id → store）；测试可换成 libsecret 假实现。</summary>
	public Func<string, SecretStore> SecretStoreFactory { get; set; }

	/// <summary>启动器后端；没接上时 launcher.call 回 unsupported_method（不假装成功）。</summary>
	public IPluginLauncherBackend Launcher { get; set; }

	/// <summary>UI 后端；没接上时 ui.* 回 unsupported。</summary>
	public IPluginUiBackend Ui { get; set; }

	public static bool IsLauncherMethod(string method)
	{
		return PluginLauncherCatalog.Supports(method);
	}

	/// <summary>
	/// 分发一个宿主 API 调用。<paramref name="plugin"/> 是发起方（空表示宿主自身，只有 log 走这条路）。
	/// 抛 <see cref="PluginRpcException"/> 时宿主把 code / message 原样回给扩展。
	/// </summary>
	public object Handle(string plugin, string method, PyDict prm, Action<string, PyDict>? notify = null)
	{
		prm ??= new PyDict();
		switch (method)
		{
			case "host.capabilities":
                _host.RequireManifest(plugin);
                return PluginLauncherCatalog.Capabilities();
            case "launcher.call":
				return LauncherCall(plugin, prm);

			case "events.subscribe":
				Subscribe(plugin, prm);
				return null;
			case "events.unsubscribe":
				Unsubscribe(plugin, prm);
				return null;

			case "ui.toast":
				return UiToast(plugin, prm);
			case "ui.confirm":
				return UiConfirm(plugin, prm);
			case "ui.prompt":
				return UiPrompt(plugin, prm);
			case "ui.openPage":
				return UiOpenPage(plugin, prm);
			case "ui.openExternal":
				return UiOpenExternal(plugin, prm);
			// v2 §1.1 动作槽：世界行按钮的运行时注册（manifest contributes.actions 走清单合并）。
			case "ui.actions.register":
				return ActionsRegister(plugin, prm);
			case "ui.actions.unregister":
				return ActionsUnregister(plugin, prm);
			case "ui.actions.update":
				return ActionsUpdate(plugin, prm);
			case "ui.overlayUpdate":
			{
				RequirePlugin(plugin, PluginPermissions.UiOverlay);
				throw new PluginRpcException("unsupported", "Linux 版没有浮层宿主，ui.overlayUpdate 不可用");
			}

			case "tools.register":
				return ToolsRegister(plugin, prm);
			case "tools.unregister":
			{
				PluginManifest m = RequirePlugin(plugin, PluginPermissions.AiTools);
				string name = Py.S(prm.Get("name"));
				if (name.Length == 0)
				{
					throw new PluginRpcException("invalid_args", "缺少 name");
				}
				PluginTools.Unregister(m.Id, name);
				return null;
			}

			case "hooks.register":
				return HooksRegister(plugin, prm);
			case "hooks.unregister":
			{
				PluginManifest m = _host.RequireManifest(plugin);
				string hook = Py.S(prm.Get("hook"));
				if (hook.Length == 0)
				{
					throw new PluginRpcException("invalid_args", "缺少 hook");
				}
				PluginHooks.Unregister(m.Id, hook);
				return null;
			}

			case "plugin.reload":
				return PluginReload(plugin);
			case "plugin.info":
				return PluginInfo(plugin);

			// ───────────────────────── tasks.* ─────────────────────────
			case "tasks.start":
			{
				PluginManifest m = RequirePlugin(plugin, PluginPermissions.Tasks);
				return Tasks.Start(m, prm);
			}
			case "tasks.progress":
			{
				RequirePlugin(plugin, PluginPermissions.Tasks);
				Tasks.Progress(plugin, prm);
				return null;
			}
			case "tasks.finish":
			{
				RequirePlugin(plugin, PluginPermissions.Tasks);
				Tasks.Finish(plugin, prm);
				return null;
			}
			case "tasks.cancel":
			{
				RequirePlugin(plugin, PluginPermissions.Tasks);
				Tasks.Cancel(plugin, prm);
				return null;
			}

			// ───────────────────────── worlds.* ─────────────────────────
			case "worlds.list":
			{
				RequirePlugin(plugin, PluginPermissions.Worlds);
				return Worlds.List(prm);
			}
			case "worlds.info":
			{
				RequirePlugin(plugin, PluginPermissions.Worlds);
				return Worlds.Info(prm);
			}
			case "worlds.state":
			{
				RequirePlugin(plugin, PluginPermissions.Worlds);
				return Worlds.State(prm);
			}

			case "attachments.save":
			{
				PluginManifest m = RequirePlugin(plugin, PluginPermissions.AiTools);
				return PluginAttachments.SaveAll(_host.Dirs, m.Id, prm.Get("images"));
			}

			// ───────────────────────── presets.* ─────────────────────────
			case "presets.register":
				return PresetsRegister(plugin, prm);
			case "presets.unregister":
				return PresetsUnregister(plugin, prm);
			case "presets.list":
				return AiPresets.All().Select((AiPreset x) => (object)x.ToInfo()).ToList();

			// ───────────────────────── llm.* ─────────────────────────
			case "llm.providers":
			{
				RequirePlugin(plugin, PluginPermissions.AiLlm);
				return Llm.Providers();
			}
			case "llm.models":
			{
				RequirePlugin(plugin, PluginPermissions.AiLlm);
				return Llm.Models(Py.S(prm.Get("provider")));
			}
			case "llm.stream":
			{
				RequirePlugin(plugin, PluginPermissions.AiLlm);
				string rid = Py.S(prm.Get("requestId"));
				if (rid.Length == 0)
				{
					rid = Guid.NewGuid().ToString("N");
					prm["requestId"] = rid;
				}
				return Llm.Stream(plugin, prm, delegate(PyDict chunk)
				{
					notify?.Invoke("llm.chunk", PyDict.Of("requestId", rid, "plugin", plugin, "chunk", chunk));
				}, delegate(string id)
				{
					return PluginAttachments.Resolve(_host.Dirs, plugin, id);
				});
			}
			case "llm.abort":
			{
				RequirePlugin(plugin, PluginPermissions.AiLlm);
				Llm.Abort(plugin, Py.S(prm.Get("requestId")));
				return null;
			}

			// ───────────────────────── credentials.* ─────────────────────────
			case "credentials.resolve":
				return CredentialsResolve(plugin, prm);
			case "credentials.set":
				return CredentialsSet(plugin, prm);
			case "credentials.status":
				return CredentialsStatus(plugin, prm);

			// ───────────────────────── ai.chats.* ─────────────────────────
			case "ai.chats.create":
				return ChatsCreate(plugin, prm);
			case "ai.chats.list":
			{
				RequirePlugin(plugin, PluginPermissions.AiSessions);
				return Sessions.List();
			}
			case "ai.chats.events":
			{
				RequirePlugin(plugin, PluginPermissions.AiSessions);
				return Sessions.Events(Py.S(prm.Get("chatId")), Py.IntOr(prm.Get("from"), 0L));
			}
			case "ai.chats.send":
			{
				RequirePlugin(plugin, PluginPermissions.AiSessions);
				string chatId = Py.Strip(Py.S(prm.Get("chatId")));
				if (chatId.Length == 0)
				{
					throw new PluginRpcException("invalid_args", "缺少 chatId");
				}
				return Sessions.Send(plugin, chatId, Py.S(prm.Get("text")), Py.Strip(Py.S(prm.Get("mode"))), prm.Get("images"));
			}
			case "ai.chats.cancel":
			{
				RequirePlugin(plugin, PluginPermissions.AiSessions);
				return Sessions.Cancel(Py.S(prm.Get("chatId")));
			}
			case "ai.chats.open":
			{
				PluginManifest m = RequirePlugin(plugin, PluginPermissions.AiSessions);
				_host.RequirePermission(m, PluginPermissions.Ui);
				string chatId = Py.Strip(Py.S(prm.Get("chatId")));
				if (chatId.Length == 0)
				{
					throw new PluginRpcException("invalid_args", "缺少 chatId");
				}
				if (!Sessions.Exists(chatId))
				{
					throw new PluginRpcException("invalid_args", "对话不存在：" + chatId);
				}
				IPluginUiBackend? ui = Ui ?? throw new PluginRpcException("unsupported", "Linux 版没有接上 AI 页承载，ai.chats.open 暂不可用");
				ui.OpenChat(plugin, chatId, Py.S(prm.Get("view")));
				return null;
			}
			case "ai.chats.state":
			{
				RequirePlugin(plugin, PluginPermissions.AiSessions);
				return Sessions.StateOf(Py.S(prm.Get("chatId")));
			}
		}
		throw PluginRpcException.MethodNotFound(method);
	}

	// ───────────────────────────── presets.* ─────────────────────────────

	private object PresetsRegister(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.AiPresets);
		if (prm.Get("preset") is not PyDict preset)
		{
			throw new PluginRpcException("invalid_args", "缺少 preset");
		}
		AiPreset ap = AiPreset.FromDict(m.Id, preset, _host.Dirs.PluginDir(m.Id));
		AiPresets.Register(ap);
		_host.LogPlugin(m.Id, "info", "已注册 AI 预设：" + ap.FullId);
		return PyDict.Of("id", ap.FullId);
	}

	private object PresetsUnregister(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.AiPresets);
		string id = Py.Strip(Py.S(prm.Get("id")));
		if (id.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 id");
		}
		AiPresets.Unregister(m.Id, id);
		return null;
	}

	// ───────────────────────────── credentials.* ─────────────────────────────

	/// <remarks>PLUGIN-UI-EXT：扩展设置的 password 字段也存这里（名字 settings:&lt;key&gt;），所以对 PluginRuntime 开放。</remarks>
	internal SecretStore StoreFor(string plugin)
	{
		lock (_secrets)
		{
			if (_secrets.TryGetValue(plugin, out SecretStore? store))
			{
				return store;
			}
			store = SecretStoreFactory != null
				? SecretStoreFactory(plugin)
				: new SecretStore(_host.Dirs.PluginSecretsFile(plugin), plugin);
			_secrets[plugin] = store;
			return store;
		}
	}

	private object CredentialsResolve(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.Credentials);
		string name = Py.S(prm.Get("name"));
		if (name.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 name");
		}
		if (name.StartsWith("config:", StringComparison.Ordinal))
		{
			return null;
		}
		string? value = StoreFor(m.Id).Get(name);
		return string.IsNullOrEmpty(value) ? null : PyDict.Of("value", value);
	}

	private object CredentialsSet(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.Credentials);
		string name = Py.S(prm.Get("name"));
		if (name.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 name");
		}
		object raw = prm.Get("value");
		if (raw != null && raw is not string)
		{
			throw new PluginRpcException("invalid_args", "value 必须是字符串或 null");
		}
		string? value = raw as string;
		try
		{
			StoreFor(m.Id).Set(name, value);
		}
		catch (PluginRpcException)
		{
			throw;
		}
		catch (Exception ex)
		{
			throw new PluginRpcException("error", "保存凭据失败：" + Py.ExcStr(ex));
		}
		_host.EmitToPlugins("credentials.updated", PyDict.Of("name", name, "configured", !string.IsNullOrEmpty(value)), new List<string> { m.Id });
		return null;
	}

	private object CredentialsStatus(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.Credentials);
		SecretStore store = StoreFor(m.Id);
		List<string> names = store.Names();
		PyDict result = new PyDict();
		foreach (PyDict row in m.Credentials)
		{
			string name = Py.S(row.Get("name"));
			if (name.Length == 0 || result.ContainsKey(name))
			{
				continue;
			}
			result[name] = PyDict.Of("configured", store.Configured(name));
		}
		foreach (string name in names)
		{
			if (!result.ContainsKey(name))
			{
				result[name] = PyDict.Of("configured", store.Configured(name));
			}
		}
		return result;
	}

	// ───────────────────────────── ai.chats.* ─────────────────────────────

	private object ChatsCreate(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.AiSessions);
		bool wantsOpen = !prm.ContainsKey("open") || Py.Truthy(prm.Get("open"));
		bool canOpen = wantsOpen && m.Permissions.Contains(PluginPermissions.Ui) && Ui != null;
		return Sessions.Create(
			plugin,
			Py.S(prm.Get("preset")),
			Py.S(prm.Get("title")),
			Py.S(prm.Get("view")),
			Py.S(prm.Get("prompt")),
			canOpen,
			prm.Get("images"));
	}

	// ───────────────────────────── launcher.call ─────────────────────────────

	private object LauncherCall(string plugin, PyDict prm)
	{
		PluginManifest caller = RequirePlugin(plugin, PluginPermissions.Launcher);
		string method = Py.Strip(Py.S(prm.Get("method")));
		if (method.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 method");
		}
		if (!IsLauncherMethod(method))
		{
			throw new PluginRpcException("unsupported_method", "扩展不能调用启动器方法：" + method);
		}
		IPluginLauncherBackend backend = Launcher;
		if (backend == null || !backend.Supports(method))
		{
			throw new PluginRpcException("unsupported_method", "Linux 版还没有接上启动器方法：" + method);
		}
		PyDict args = MergeArgs(method, prm);
		PluginLauncherCatalog.Validate(method, args);
        PluginGameInstall install = method == "install_game" ? new PluginGameInstall(caller, args) : null;
        if (install != null) args = install.Args;
        if (method is "cancel_task" or "wait_task")
        {
            lock (_ownedTasks)
                if (!_ownedTasks.TryGetValue(Py.S(args.Get("task_id")), out var owner) || owner != plugin)
                    throw PluginRpcException.Denied(plugin, "task_owner");
        }
        if (PluginLauncherCatalog.Writes(method) && Ui?.Confirm(plugin,
            PyDict.Of("title", I18nCore.Tr("写操作确认"), "text", plugin + " · " + method + "\n" + PyJson.Dumps(args))) != true)
            throw PluginRpcException.Denied(plugin, "user_confirmation");
        if (install != null)
        {
            if (!_host.IsRunning(plugin)) throw PluginRpcException.Denied(plugin, "stopped");
            install.Check(RequirePlugin(plugin, PluginPermissions.Launcher));
        }
        object result = backend.Call(method, args);
        if (PluginLauncherCatalog.IsTaskSource(method) && result is string taskId && taskId.Length > 0)
        {
            lock (_ownedTasks)
            {
                if (_ownedTasks.Count >= 1024) _ownedTasks.Remove(_ownedTasks.Keys.First());
                _ownedTasks[taskId] = plugin;
            }
        }
        return PluginLauncherCatalog.PublicResult(method, result);
	}

	/// <summary>
	/// 位置参数（args）按形参名转成关键字参数，再与 kwargs 合并（kwargs 优先）；
	/// 位置参数比形参多 → invalid_args。与 Windows 版 MergeArgs 同一套语义。
	/// </summary>
	public static PyDict MergeArgs(string method, PyDict prm)
	{
		PyDict merged = new PyDict();
		List<object> positional = Py.ListOr(prm.Get("args"));
		if (positional.Count > 0)
		{
			string[] names = LauncherParams.TryGetValue(method, out string[] n) ? n : Array.Empty<string>();
			if (positional.Count > names.Length)
			{
				throw new PluginRpcException("invalid_args", method + " 位置参数太多（最多 " + names.Length + " 个）");
			}
			for (int i = 0; i < positional.Count; i++)
			{
				merged[names[i]] = positional[i];
			}
		}
		if (prm.Get("kwargs") is PyDict kwargs)
		{
			foreach (KeyValuePair<string, object> kv in kwargs)
			{
				merged[kv.Key] = kv.Value;
			}
		}
		else
		{
			// 有些调用方直接把参数摊在 params 上（不带 kwargs 包一层）：照收，但保留 method/args 之外的全部键。
			foreach (KeyValuePair<string, object> kv in prm)
			{
				if (kv.Key != "method" && kv.Key != "args" && kv.Key != "kwargs" && kv.Key != "plugin")
				{
					merged[kv.Key] = kv.Value;
				}
			}
		}
		return merged;
	}

	// ───────────────────────────── events.* ─────────────────────────────

	private void Subscribe(string plugin, PyDict prm)
	{
		PluginManifest m = _host.RequireManifest(plugin);
		List<string> topics = Topics(prm);
		if (topics.Count == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 topics");
		}
		// 明确的主题先查权限（通配主题在投递时按同一套规则过滤，与 host.mjs 一致）
		foreach (string topic in topics)
		{
			if (topic.IndexOf('*') >= 0 || PluginTopics.IsTargetedOnly(topic))
			{
				continue;
			}
			string perm = PluginTopics.PermissionFor(topic);
			if (perm != null)
			{
				_host.RequirePermission(m, perm);
			}
		}
		foreach (string topic in topics)
		{
			_host.SubscribeTopic(m.Id, topic);
		}
	}

	private void Unsubscribe(string plugin, PyDict prm)
	{
		PluginManifest m = _host.RequireManifest(plugin);
		foreach (string topic in Topics(prm))
		{
			_host.UnsubscribeTopic(m.Id, topic);
		}
	}

	private static List<string> Topics(PyDict prm)
	{
		object t = prm.Get("topics") ?? prm.Get("topic");
		if (t is string s)
		{
			return s.Length > 0 ? new List<string> { s } : new List<string>();
		}
		return Py.ListOr(t).Select(Py.S).Where(x => x.Length > 0).ToList();
	}

	// ───────────────────────────── ui.* ─────────────────────────────

	private IPluginUiBackend RequireUi(string plugin, string permission = PluginPermissions.Ui)
	{
		RequirePlugin(plugin, permission);
		IPluginUiBackend ui = Ui;
		if (ui == null)
		{
			throw new PluginRpcException("unsupported", "Linux 版没有接上界面承载，ui.* 暂不可用");
		}
		return ui;
	}

	private object UiToast(string plugin, PyDict prm)
	{
		IPluginUiBackend ui = RequireUi(plugin);
		string text = Py.S(prm.Get("text"));
		if (Py.Strip(text).Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 text");
		}
		string kind = Py.Strip(Py.S(Py.Or(prm.Get("kind"), "info")));
		if (kind != "info" && kind != "success" && kind != "warning" && kind != "error")
		{
			throw new PluginRpcException("invalid_args", "kind 只能是 info | success | warning | error");
		}
		ui.Toast(plugin, text, kind);
		return null;
	}

	private object UiConfirm(string plugin, PyDict prm)
	{
		IPluginUiBackend ui = RequireUi(plugin);
		PyDict payload = UiPayload(prm);
		return ui.Confirm(plugin, payload);
	}

	private object UiPrompt(string plugin, PyDict prm)
	{
		IPluginUiBackend ui = RequireUi(plugin);
		PyDict payload = UiPayload(prm);
		return ui.Prompt(plugin, payload);
	}

	private PyDict UiPayload(PyDict prm)
	{
		PyDict payload = new PyDict();
		foreach (string key in new[] { "title", "text", "ok", "cancel", "placeholder", "default" })
		{
			object v = prm.Get(key);
			if (v != null)
			{
				payload[key] = Py.S(v);
			}
		}
		if (Py.S(payload.Get("title")).Length == 0 && Py.S(payload.Get("text")).Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 title / text");
		}
		return payload;
	}

	private object UiOpenPage(string plugin, PyDict prm)
	{
		IPluginUiBackend ui = RequireUi(plugin);
		string page = Py.Strip(Py.S(prm.Get("page")));
		if (page.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 page");
		}
		ui.OpenPage(plugin, page);
		return null;
	}

	private object UiOpenExternal(string plugin, PyDict prm)
	{
		IPluginUiBackend ui = RequireUi(plugin);
		string url = Py.Strip(Py.S(prm.Get("url")));
		if (url.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 url");
		}
		if (!Uri.TryCreate(url, UriKind.Absolute, out Uri u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
		{
			throw new PluginRpcException("invalid_args", "只允许打开 http/https 地址");
		}
		ui.OpenExternal(plugin, u.AbsoluteUri);
		return null;
	}

	// ───────────────────────────── ui.actions.* ─────────────────────────────

	/// <summary>
	/// ui.actions.register：{action:{id, slot, label?, icon?, order?}}。
	/// manifest 已经声明过的 id 也算重复（同一个扩展内动作 id 唯一，界面按 id 去重/打点）。
	/// </summary>
	private object ActionsRegister(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.Ui);
		if (prm.Get("action") is not PyDict spec)
		{
			throw new PluginRpcException("invalid_args", "缺少 action");
		}
		string id = Py.Strip(Py.S(spec.Get("id")));
		if (id.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 action.id");
		}
		string slot = PluginSlots.Of(spec);
		if (slot.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 action.slot");
		}
		if (!PluginActions.IsKnownSlot(slot))
		{
			throw new PluginRpcException("invalid_args", "未知动作槽：" + slot + "（可用：" + string.Join(" / ", PluginActions.KnownSlots) + "）");
		}
		if (PluginActions.Has(m.Id, id) || ManifestHasAction(m, id))
		{
			throw new PluginRpcException("conflict", "动作 id 在本扩展里已存在：" + id);
		}
		PyDict normalized;
		try
		{
			// PLUGIN-UI-EXT：与 WPF 同一套规整（label 缺省回落 id、order/enabled/visible 缺省、slot+where 双写）
			normalized = PluginSlots.NormalizeButton(spec);
		}
		catch (PluginSchemaException ex)
		{
			throw new PluginRpcException("invalid_args", ex.Message);
		}
		PluginActions.Register(PluginActions.FromSpec(m.Id, normalized));
		_host.LogPlugin(m.Id, "info", "已注册动作：" + slot + "/" + id);
		return null;
	}

	/// <summary>PLUGIN-UI-EXT ui.actions.update：{id, patch}。只改 label / icon / tooltip / order / enabled / visible / badge。</summary>
	private object ActionsUpdate(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.Ui);
		string id = Py.Strip(Py.S(prm.Get("id")));
		if (id.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 id");
		}
		bool ok;
		try
		{
			ok = PluginActions.Update(m.Id, id, (prm.Get("patch") as PyDict) ?? new PyDict());
		}
		catch (PluginSchemaException ex)
		{
			throw new PluginRpcException("invalid_args", ex.Message);
		}
		if (!ok)
		{
			throw new PluginRpcException("not_found", ManifestHasAction(m, id) ? "manifest 声明的按钮不能在运行时修改：" + id : "没有这个按钮：" + id);
		}
		return null;
	}

	/// <summary>ui.actions.unregister：{id}。只撤回运行时注册；manifest 静态声明随扩展启停。</summary>
	private object ActionsUnregister(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.Ui);
		string id = Py.Strip(Py.S(prm.Get("id")));
		if (id.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 id");
		}
		PluginActions.Unregister(m.Id, id);
		return null;
	}

	private static bool ManifestHasAction(PluginManifest m, string id)
	{
		foreach ((string kind, PyDict spec) one in m.UiContributions)
		{
			if (one.kind == "action" && Py.Strip(Py.S(one.spec.Get("id"))) == id)
			{
				return true;
			}
		}
		return false;
	}

	// ───────────────────────────── tools.* ─────────────────────────────

	private object ToolsRegister(string plugin, PyDict prm)
	{
		PluginManifest m = RequirePlugin(plugin, PluginPermissions.AiTools);
		if (prm.Get("tool") is not PyDict tool)
		{
			throw new PluginRpcException("invalid_args", "缺少 tool");
		}
		string name = Py.Strip(Py.S(tool.Get("name")));
		if (name.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 tool.name");
		}
		PluginToolEntry entry = new PluginToolEntry
		{
			Plugin = m.Id,
			Name = name,
			Description = Py.S(tool.Get("description")),
			Parameters = PluginTools.NormalizeParameters(tool.Get("parameters") ?? tool.Get("inputSchema") ?? tool.Get("input")),
			TimeoutMs = PluginTools.NormalizeTimeout(tool.Get("timeoutMs")),
			Label = Py.S(tool.Get("label")),
			SideEffect = PluginTools.NormalizeSideEffect(tool.Get("sideEffect")),
			AffectedPaths = PluginTools.NormalizeAffectedPaths(tool.Get("affectedPaths")),
		};
		entry.Executor = _host.CreateToolExecutor(m.Id);
		PluginTools.Register(entry);
		_host.LogPlugin(m.Id, "info", "已注册 AI 工具：" + name);
		return null;
	}

	// ───────────────────────────── hooks.* ─────────────────────────────

	private object HooksRegister(string plugin, PyDict prm)
	{
		string hook = Py.Strip(Py.S(prm.Get("hook")));
		if (hook.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 hook");
		}
		if (!PluginHooks.IsKnown(hook))
		{
			throw new PluginRpcException("invalid_args", "未知钩子：" + hook + "（可用：" + string.Join(" / ", PluginHooks.Known) + "）");
		}
		if (PluginHooks.IsAiHook(hook))
		{
			// AI 执行链（ai.tool.* / ai.turn.before）在 Linux 侧还没有扩展钩子的调用点。
			// 接受注册却永远不触发就是假装成功，所以这里如实回 unsupported。
			throw new PluginRpcException("unsupported", "Linux 版的 AI 执行链还没有接入扩展钩子：" + hook);
		}
		PluginManifest m = RequirePlugin(plugin, PluginHooks.PermissionFor(hook));
		long priority = Py.IntOr(prm.Get("priority"), 0L);
		PluginHooks.Register(m.Id, hook, priority, _host.CreateHookHandler(m.Id, hook));
		_host.LogPlugin(m.Id, "info", "已注册钩子：" + hook);
		return null;
	}

	// ───────────────────────────── plugin.* ─────────────────────────────

	private object PluginReload(string plugin)
	{
		PluginManifest m = _host.RequireManifest(plugin);
		// 重载要发 plugin.unload / plugin.load 两个请求：不能在「扩展正等这条回复」的栈上做，
		// 否则扩展自己的 dispose 会卡住这次 RPC。返回 null 表示「请求已接受」，真实结果看 plugin.info。
		ThreadPool.QueueUserWorkItem(delegate
		{
			try
			{
				_host.ReloadPlugin(m.Id);
			}
			catch (Exception ex)
			{
				_host.LogPlugin(m.Id, "error", "重载失败：" + Py.ExcStr(ex));
			}
		});
		return null;
	}

	private object PluginInfo(string plugin)
	{
		PluginManifest m = _host.RequireManifest(plugin);
		List<string> tools = PluginTools.All().Where(t => t.Plugin == m.Id).Select(t => t.Name).ToList();
		return PyDict.Of(
			"id", m.Id,
			"name", m.Name ?? m.Id,
			"version", m.Version ?? "",
			"author", m.Author ?? "",
			"description", m.Description ?? "",
			"runtime", m.Runtime ?? "",
			"dir", _host.Dirs.PluginDir(m.Id),
			"dataDir", _host.Dirs.DataDir(m.Id),
			"state", _host.StateOf(m.Id),
			"running", _host.IsRunning(m.Id),
			"permissions", m.Permissions.Cast<object>().ToList(),
			"tools", tools.Cast<object>().ToList(),
			"hooks", PluginHooks.HooksOf(m.Id).Cast<object>().ToList());
	}

	// ───────────────────────────── 公共 ─────────────────────────────

	/// <summary>清单 + 权限的一条龙检查（权限文案由 PluginRuntime.RequirePermission 给）。</summary>
	private PluginManifest RequirePlugin(string plugin, string permission)
	{
		PluginManifest m = _host.RequireManifest(plugin);
		_host.RequirePermission(m, permission);
		return m;
	}
}
