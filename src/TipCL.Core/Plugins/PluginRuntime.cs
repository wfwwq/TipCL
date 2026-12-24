// Node 扩展运行时（Linux 第一阶段）：懒启动一个 node 宿主进程，按需 load/unload 扩展。
//
// 分工与 Windows 版 PluginManager 的宿主那一半对齐：
//   · 宿主进程生命周期(启动/hello/退出/崩溃重启策略)在这里；
//   · 扩展状态、日志落盘、UI 贡献登记在 PluginHost —— 通过 OnState/OnPluginLog/OnUiRegister 回调，
//     不让运行时反过来依赖宿主，测试可以只挂一个假宿主脚本跑。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Node 扩展运行时：共享宿主和可选的单扩展进程。
/// 线程安全；回调都在别的线程上触发，订阅方自行调度。
/// </summary>
public sealed partial class PluginRuntime : IDisposable, IPluginHostApiHost
{
	/// <summary>宿主进程没有在 30 秒内完成 host.hello 就判死（Node 冷启动 + 杀软扫描的真实上界）。</summary>
	public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(30.0);

	private readonly PluginDirs _dirs;

	private readonly PluginStateStore _store;

	private readonly string _tipclVersion;

	private readonly object _lock = new object();

	private readonly object _ensureLock = new object();

	private NodeHostProcess _host;
    private readonly PluginIsolatedHosts _isolated;
    internal readonly PluginProviderBindings Providers = new PluginProviderBindings();

	private NodeRuntime.NodeInfo _node;

	private string _hostState = "stopped";

	private string _hostError = "";

	private ManualResetEventSlim _hello;

	private bool _disposed;

	/// <summary>重启策略已放弃：只挡住「自动重启」，手动 Start 会把它清掉（对齐 Windows RestartHost 的 Reset）。</summary>
	private bool _restartBlocked;

	/// <summary>宿主上正在跑的扩展。</summary>
	private readonly HashSet<string> _loaded = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>应该跑着的扩展（宿主崩了以后按这个表重载；Stop 会把它删掉）。</summary>
	private readonly HashSet<string> _wanted = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>每个扩展的主题订阅（events.subscribe 是累加的，unsubscribe 删）。</summary>
	private readonly Dictionary<string, HashSet<string>> _subs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

	/// <summary>每个已加载扩展实际可用的权限（manifest 声明 + plugins.json 显式授予）。</summary>
	private readonly Dictionary<string, HashSet<string>> _perms = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

	/// <summary>宿主 API 分发器：launcher / events / ui / tools / hooks / plugin / attachments。</summary>
	private readonly PluginHostApi _api;

	private readonly RestartPolicy _restart = new RestartPolicy();

	// ── 注入点：生产走 NodeRuntime，测试可以换成假宿主脚本 ──
	public Func<PluginDirs, NodeRuntime.NodeInfo> Locate = NodeRuntime.Locate;

	public Func<string, string, string, NodeHostProcess> HostFactory = (string node, string script, string token) => new NodeHostProcess(node, script, token);

	// ── 回调 ──
	/// <summary>宿主自身的一行日志（stderr 无前缀 / [host]，以及运行时的状态说明）。</summary>
	public Action<string> OnHostLog = _ => { };

	/// <summary>扩展 stderr / log 请求：(id, level, text)。</summary>
	public Action<string, string, string> OnPluginLog = (string id, string level, string text) => { };

	/// <summary>扩展状态变化：(id, running|error|stopped, error)。</summary>
	public Action<string, string, string> OnState = (string id, string state, string error) => { };

	/// <summary>扩展 ui.register：(id, kind, spec)。</summary>
	public Action<string, string, PyDict> OnUiRegister = (string id, string kind, PyDict spec) => { };

	/// <summary>扩展 ui.unregister：(id, kind, id)。</summary>
	public Action<string, string, string> OnUiUnregister = (string id, string kind, string uiId) => { };

	/// <summary>
	/// PLUGIN-UI-EXT：扩展的 settings.register / settings.unregister / settings.get / settings.set：(id, method, params) → 返回值。
	/// 设置 spec 与值都归 PluginHost 管（它持有 ui 贡献表），所以这里只转发；没接上时回 unsupported。
	/// </summary>
	public Func<string, string, PyDict, object> OnSettingsRequest = (string id, string method, PyDict prm) => throw new PluginRpcException("unsupported", "扩展设置不可用"); // i18n:ignore 回给扩展的 RPC 错误

	/// <summary>PLUGIN-UI-EXT：扩展自己的密钥存储（settings 的 password 字段存这里，名字 settings:&lt;key&gt;）。</summary>
	public SecretStore SecretsFor(string plugin) => _api.StoreFor(plugin);

	/// <summary>宿主发来的 event 通知：(plugin id 或空, topic, data)。</summary>
	public Action<string, string, object> OnEvent = (string id, string topic, object data) => { };

	/// <summary>
	/// host.hello 里回给宿主的主题（{mode, colors:{accent}}）；App 注入当前界面主题。
	/// 没注入时省略 theme（不假装知道），宿主用自己的 DEFAULT_THEME。
	/// </summary>
	public Func<PyDict>? HelloTheme;

	public PluginRuntime(PluginDirs dirs, PluginStateStore store, string tipclVersion = null)
	{
		_dirs = dirs ?? new PluginDirs();
		_store = store ?? new PluginStateStore(_dirs.StateFile);
		_tipclVersion = tipclVersion ?? AppInfo.APP_VERSION;
		_api = new PluginHostApi(this);
        _isolated = new PluginIsolatedHosts(_dirs, HandleRequest, HelloPayload);
        _isolated.Provision = d => Locate(d);
        _isolated.HostFactory = (node, script, token) => HostFactory(node, script, token);
        _isolated.ValidateStart = id => ValidateStart(RequireManifest(id));
        _isolated.Log = (id, text) => OnPluginLog(id, "info", text);
        _isolated.Loaded = id => {
            lock (_transition)
            {
                if (_disposed || _isolated.For(id)?.Running != true) throw new ValueError("Provider stopped.");
                var m = RequireManifest(id);
                if (m.HasProviders)
                {
                    ValidateStart(m);
                    Providers.Bind(m, _store.Get(id));
                }
                lock (_lock) { _loaded.Add(id); _perms[id] = GrantedOf(m); }
                RememberReceipt(id);
                RegisterManifestPresets(m);
                OnState(id, "running", "");
            }
        };
        _isolated.Failed = (id, error, blocked) => {
            Providers.Revoke(id);
            lock (_lock) { _loaded.Remove(id); _perms.Remove(id); _subs.Remove(id); }
            PluginTools.UnregisterPlugin(id); PluginHooks.UnregisterPlugin(id); PluginActions.UnregisterPlugin(id);
            TipCL.Core.Launcher.Ai.AiPresets.UnregisterPlugin(id);
            _api.Llm.AbortAll(id); FailTasks(id);
            if (blocked) _store.Update(id, r => r.Enabled = false);
            OnState(id, "error", error);
        };
	}

	public PluginDirs Dirs => _dirs;

	/// <summary>宿主 API（launcher/events/ui/tools/hooks/plugin/attachments）。App 在这里注入后端。</summary>
	public PluginHostApi Api => _api;

	public bool HostRunning
	{
		get
		{
			lock (_lock)
			{
				return _host != null && _host.Running && _hostState == "running";
			}
		}
	}

	/// <summary>当前重启窗口里记下的崩溃次数（诊断/测试用）。</summary>
	public int CrashCount
	{
		get
		{
			return _restart.Crashes;
		}
	}

	/// <summary>宿主没起来的原因（空串 = 正常）。</summary>
	public string HostError
	{
		get
		{
			lock (_lock)
			{
				return _hostError;
			}
		}
	}

	public int WebPort
	{
		get
		{
			lock (_lock)
			{
				return _host?.WebPort ?? 0;
			}
		}
	}

	public string HostVersion
	{
		get
		{
			lock (_lock)
			{
				return _host?.HostVersion ?? "";
			}
		}
	}

	public bool IsLoaded(string id)
	{
		lock (_lock)
		{
			return id != null && _loaded.Contains(id);
		}
	}

	/// <summary>当前宿主上的扩展 id 快照。</summary>
	public List<string> LoadedIds()
	{
		lock (_lock)
		{
			return _loaded.ToList();
		}
	}

	/// <summary>加载并启动一个 Node 扩展；host 没起来就先起（必要时下载便携版 Node）。</summary>
	public PyDict Start(string id)
    {
        lock (_transition) return StartCore(id);
    }

    private PyDict StartCore(string id)
	{
		if (_disposed)
		{
			throw new ObjectDisposedException("PluginRuntime");
		}
		PluginManifest m;
		try
		{
            m = ReadManifest(id);
            ValidateStart(m);
            if (m.IsDeclarative)
            {
                if (!m.EngineOk(_tipclVersion, out string why)) throw new ValueError(why);
                Providers.Bind(m, _store.Get(id));
                OnState(id, "running", "");
                return PyDict.Of("ok", true, "state", "running");
            }
		}
		catch (Exception ex)
		{
			return Fail(id, Py.ExcStr(ex));
		}
		if (!m.IsNode)
		{
			return Fail(id, PluginHost.NoRuntimeReason(m));
		}
		if (!m.EngineOk(_tipclVersion, out string engErr))
		{
			return Fail(id, engErr ?? "");
		}
		lock (_lock)
		{
			if (_restartBlocked)
			{
				// 用户主动重试：清掉「30 秒内崩溃超过 N 次」的封锁（Windows 手动重启同样 Reset）
				_restartBlocked = false;
				_restart.Reset();
				_hostError = "";
			}
		}
		lock (_lock)
		{
			if (_loaded.Contains(id) && CurrentHost(id) != null)
			{
				return PyDict.Of("ok", true, "state", "running");
			}
		}
        if (_store.Get(id)?.HostMode == "isolated")
        {
            if (m.Dependencies.Count > 0 || m.OptionalDependencies.Count > 0)
                return Fail(id, I18nCore.Tr("独立进程扩展不能依赖跨扩展对象服务，请切换共享模式"));
            return _isolated.Start(id, LoadParams(m));
        }
		if (!EnsureHost(true, m.EngineNode))
		{
			string why;
			lock (_lock)
			{
				why = _hostError.Length > 0 ? _hostError : "Node 宿主没有运行";
			}
			return Fail(id, why);
		}
		NodeHostProcess h;
		lock (_lock)
		{
			h = _host;
		}
        if (!NodeRuntime.Satisfies(_node?.Version, m.EngineNode))
            return Fail(id, I18nCore.Tr("Node 版本不满足扩展要求：") + m.EngineNode);
		PyDict prm = LoadParams(m);
		try
		{
			object res = h.Peer.Request("plugin.load", prm, TimeSpan.FromSeconds(120.0));
			if (res is PyDict rd && rd.ContainsKey("ok") && !Py.Truthy(rd.Get("ok")))
			{
				return Fail(id, Py.S(rd.Get("error")));
			}
			lock (_lock)
			{
				_loaded.Add(id);
				_wanted.Add(id);
				_perms[id] = GrantedOf(m);
			}
            RememberReceipt(id);
			RegisterManifestPresets(m);
			OnState(id, "running", "");
			return PyDict.Of("ok", true, "state", "running");
		}
		catch (Exception ex)
		{
			string msg = (ex is PluginRpcException pre) ? pre.Message : ex.Message;
			return Fail(id, "加载失败：" + msg);
		}
	}

	/// <summary>卸载一个扩展（宿主不在跑就直接当已停）。</summary>
	public PyDict Stop(string id)
    {
        lock (_transition) return StopCore(id);
    }

    private PyDict StopCore(string id)
	{
        bool isolated = _isolated.Contains(id);
        _isolated.Stop(id);
        Providers.Revoke(id);
		NodeHostProcess h;
		bool wasLoaded;
		lock (_lock)
		{
			_wanted.Remove(id);
			wasLoaded = _loaded.Remove(id);
            _receipts.Remove(id);
			_subs.Remove(id);
			_perms.Remove(id);
			h = _host;
		}
		try
		{
			_api.Llm.AbortAll(id);
		}
		catch (Exception)
		{
		}
		if (wasLoaded && !isolated && h != null && h.Running)
		{
			try
			{
				h.Peer.Request("plugin.unload", PyDict.Of("id", id), TimeSpan.FromSeconds(15.0));
			}
			catch (Exception ex)
			{
				OnPluginLog(id, "warn", "卸载时出错：" + ex.Message);
			}
		}
		try
		{
			TipCL.Core.Launcher.Ai.AiPresets.UnregisterPlugin(id);
		}
		catch (Exception)
		{
		}
		// 扩展卸载后不会再有人报进度：它没结束的任务不能留在任务列表里永远转圈。
		FailTasks(id);
		OnState(id, "stopped", "");
		return PyDict.Of("ok", true, "state", "stopped");
	}

	/// <summary>停掉宿主（卸载全部扩展后退出），再启动时重新握手。</summary>
	public void ShutdownHost()
	{
        _isolated.StopAll();
        var retired = Providers.Clear();
		NodeHostProcess h;
		List<string> wasLoaded;
		lock (_lock)
		{
			h = _host;
			_host = null;
			_hostState = "stopped";
			wasLoaded = _loaded.ToList();
			_loaded.Clear();
			_wanted.Clear();
			_subs.Clear();
			_perms.Clear();
			_restartBlocked = false;
			_restart.Reset();
		}
		// 宿主没了：运行时注册的动作不能留在世界行上（重启后扩展会重新注册），
		// 没结束的任务也要标失败，否则任务列表里会留下永远转圈的条目。
		foreach (string id in wasLoaded)
		{
			PluginActions.UnregisterPlugin(id);
			TipCL.Core.Launcher.Ai.AiPresets.UnregisterPlugin(id);
			FailTasks(id);
		}
		if (h != null)
		{
			h.OnExit = null;
			h.Shutdown(TimeSpan.FromSeconds(5.0));
		}
		foreach (string id in wasLoaded.Union(retired, StringComparer.Ordinal))
			OnState(id, "stopped", "");
	}

	/// <summary>扩展已经不在了：它没结束的任务标失败，避免任务列表里留下永远转圈的条目。</summary>
	private void FailTasks(string plugin)
	{
		try
		{
			_api.Tasks.FailPlugin(plugin, I18nCore.Tr("扩展已退出"));
		}
		catch (Exception)
		{
			// 收尾失败不该把卸载/崩溃路径本身再炸一次。
		}
	}

	// ───────────────────────────── 宿主启动 / 退出 ─────────────────────────────

	private bool EnsureHost(bool explicitCall = false, string requiredRange = "")
	{
		lock (_ensureLock)
		{
			NodeHostProcess dead = null;
			lock (_lock)
			{
				if (_host != null)
				{
					bool alive = _host.Running && _host.Peer != null && !_host.Peer.IsClosed && _hostState == "running";
					if (alive)
					{
						return true;
					}
					// 进程没了、或者协议流已断但退出回调还没落地：先结算这次退出，
					// 否则下一次 plugin.load 会发到死连接上，崩溃计数就漏了（重启策略永远触发不了）。
					dead = _host;
				}
			}
			if (dead != null)
			{
				OnHostExit(dead, -1);
				try
				{
					dead.Dispose();
				}
				catch (Exception)
				{
				}
				lock (_lock)
				{
					if (_restartBlocked && !explicitCall)
					{
						return false;
					}
				}
			}
			return EnsureHostLocked(explicitCall, requiredRange);
		}
	}

	private bool EnsureHostLocked(bool explicitCall, string requiredRange)
	{
		lock (_lock)
		{
			_hostState = "starting";
			_hostError = "";
		}
		NodeRuntime.NodeInfo node;
		try
		{
			node = Locate(_dirs);
            if (!NodeRuntime.Satisfies(node?.Version, requiredRange))
                node = NodeRuntime.Ensure(_dirs, requiredRange);
			_node = node;
		}
		catch (Exception ex)
		{
			SetHostError("找不到 Node " + NodeRuntime.MinMajor + " 或更高版本：" + Py.ExcStr(ex));
			return false;
		}
		string script;
		try
		{
			script = NodeRuntime.ExtractHost(_dirs);
		}
		catch (Exception ex2)
		{
			SetHostError("释放 Node 宿主脚本失败：" + Py.ExcStr(ex2));
			return false;
		}
		string token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
		NodeHostProcess host = HostFactory(node.Path, script, token);
		Dictionary<string, string> env = new Dictionary<string, string>
		{
			["TIPCL_HOST_TOKEN"] = token,
			["TIPCL_HOME"] = _dirs.Home,
			["TIPCL_VERSION"] = _tipclVersion,
			["TIPCL_LANG"] = I18nCore.CurrentLang,
			["TIPCL_PLUGIN_DATA_ROOT"] = _dirs.DataRoot,
			["DSH_HOME"] = _dirs.DataRoot,
			["NODE_NO_WARNINGS"] = "1"
		};
		string nodeDir = Path.GetDirectoryName(node.Path);
		env["PATH"] = nodeDir + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? "");
		ManualResetEventSlim hello = new ManualResetEventSlim(false);
		host.OnStderr = OnHostStderr;
		host.OnExit = delegate(int code)
		{
			OnHostExit(host, code);
		};
		lock (_lock)
		{
			_hello = hello;
		}
		try
		{
			host.Start(env, (string m, PyDict prm) => HandleRequest(host, m, prm), delegate(string m, PyDict prm)
			{
				HandleNotification(host, m, prm);
			});
		}
		catch (Exception ex3)
		{
			host.Dispose();
			SetHostError("启动 Node 宿主失败：" + Py.ExcStr(ex3));
			return false;
		}
		lock (_lock)
		{
			_host = host;
			_hostState = "starting";
		}
		bool ok = hello.Wait(HelloTimeout) && host.Running;
        if (ok) host.EnableHeartbeat();
		if (!ok)
		{
			host.OnExit = null;
			host.Dispose();
			lock (_lock)
			{
				if (_host == host)
				{
					_host = null;
				}
				_hostState = "stopped";
			}
			SetHostError("Node 宿主没有响应（" + (int)HelloTimeout.TotalSeconds + " 秒内没收到 host.hello）");
			return false;
		}
		lock (_lock)
		{
			if (_restartBlocked && !explicitCall)
			{
				// 等在 hello 的这段时间里策略已经放弃：别把这个刚起来的宿主留下
				host.OnExit = null;
				host.Dispose();
				if (_host == host)
				{
					_host = null;
				}
				_hostState = "stopped";
				return false;
			}
			_hostState = "running";
			_hostError = "";
		}
		OnHostLog("Node 宿主已启动：pid " + host.Pid + "，端口 " + host.WebPort + "，Node " + node.Version);
		return true;
	}

	/// <summary>Node 宿主发来 host.hello：记下版本/端口，放行启动等待。</summary>
	private PyDict OnHostHello(NodeHostProcess host, PyDict prm)
	{
		host.WebPort = (int)Py.IntOr(prm.Get("webPort"), 0L);
		host.HostVersion = Py.S(prm.Get("hostVersion"));
		ManualResetEventSlim hello;
		lock (_lock)
		{
			hello = _hello;
		}
		hello?.Set();
		return HelloPayload();
	}

	/// <summary>host.hello 的回复（主题字段由 App 注入；测试可以直接调它）。</summary>
	internal PyDict HelloPayload()
	{
		PyDict hello = PyDict.Of("tipclVersion", _tipclVersion, "lang", I18nCore.CurrentLang, "home", _dirs.Home);
		try
		{
			PyDict? theme = HelloTheme?.Invoke();
			if (theme != null && theme.Count > 0)
			{
				hello["theme"] = theme;
			}
		}
		catch (Exception)
		{
		}
		return hello;
	}

	private void OnHostExit(NodeHostProcess host, int code)
	{
		List<string> lost;
		lock (_lock)
		{
			if (_host != host)
			{
				return;
			}
			_host = null;
			_hostState = "stopped";
			lost = _loaded.Where(id => !_isolated.Contains(id)).ToList();
            foreach (string id in lost) _loaded.Remove(id);
			foreach (string id in lost)
			{
				_subs.Remove(id);
				_perms.Remove(id);
				PluginActions.UnregisterPlugin(id);
				try
				{
					_api.Llm.AbortAll(id);
				}
				catch (Exception)
				{
				}
				try
				{
					TipCL.Core.Launcher.Ai.AiPresets.UnregisterPlugin(id);
				}
				catch (Exception)
				{
				}
			}
			_hello?.Set(); // 打断还在等 hello 的启动路径
		}
		if (_disposed)
		{
			return;
		}
		OnHostLog("Node 宿主退出（退出码 " + code + "）");
		foreach (string id in lost)
		{
			OnState(id, "error", "Node 宿主已退出（退出码 " + code + "）");
			// 宿主进程没了，扩展的任务也报不了进度：按「扩展已退出」收尾。
			FailTasks(id);
		}
		if (!_restart.RecordCrash())
		{
			lock (_lock)
			{
				_wanted.Clear();
				_restartBlocked = true;
			}
            foreach (string id in lost) _store.Update(id, r => r.Enabled = false);
			SetHostError("Node 宿主 30 秒内崩溃超过 " + _restart.MaxCrashes + " 次，已停止。请查看扩展日志。");
			return;
		}
		List<string> reload;
		lock (_lock)
		{
			reload = _wanted.ToList();
		}
		// 和 Windows 一样延迟 1 秒重启：给崩溃的扩展/端口一点冷却时间，也避免立即再次撞死
		ThreadPool.QueueUserWorkItem(delegate
		{
			Thread.Sleep(1000);
			if (_disposed)
			{
				return;
			}
			lock (_lock)
			{
				// 排队期间策略已经放弃（或另有启动失败）：别再自动拉起宿主
				if (_restartBlocked || _hostError.Length > 0)
				{
					return;
				}
			}
			if (!EnsureHost(false))
			{
				return;
			}
			foreach (string id in reload)
			{
				try
				{
					Start(id);
				}
				catch (Exception ex)
				{
					OnHostLog("重启后加载 " + id + " 失败：" + Py.ExcStr(ex));
				}
			}
		});
	}

	private void OnHostStderr(string plugin, string text)
	{
		if (string.IsNullOrEmpty(plugin) || plugin == "host")
		{
			OnHostLog(text);
			return;
		}
		OnPluginLog(plugin, "info", text);
	}

	private void SetHostError(string msg)
	{
		lock (_lock)
		{
			_hostState = "error";
			_hostError = msg;
		}
		OnHostLog(msg);
	}

	// ───────────────────────────── 宿主 API（Node → TipCL） ─────────────────────────────

	private object HandleRequest(NodeHostProcess host, string method, PyDict prm)
	{
		if (method == "host.hello")
		{
			return OnHostHello(host, prm);
		}
		string plugin = Py.S(prm.Get("plugin"));
        using var call = plugin.Length == 0 ? null : new Use(this, plugin, host, method != "log" && method != "host.ping");
        if (plugin.Length != 0 && (_isolated.Contains(plugin) || (!IsLoaded(plugin) && _store.Get(plugin)?.HostMode == "isolated"))
            && !ReferenceEquals(host, _isolated.For(plugin)))
            throw new PluginRpcException("permission_denied", "Wrong extension host.");
        switch (method)
		{
		case "host.ping":
			return PyDict.Of("ok", true, "hostVersion", HostVersion, "webPort", WebPort, "plugins", LoadedIds().Cast<object>().ToList());
		case "log":
		{
			string level = Py.Or(prm.Get("level"), "info") as string ?? "info";
			string text = Py.S(prm.Get("text"));
			if (plugin.Length == 0)
			{
				OnHostLog(text);
			}
			else
			{
				OnPluginLog(plugin, level, text);
			}
			return null;
		}
        case "composition.describe":
            if (plugin.Length == 0 || !ReferenceEquals(host, _isolated.For(plugin)) ||
                prm.Count != 2 || !(prm.Get("capability") is string key) || !ProviderManifest.IsCapability(key))
                throw new PluginRpcException("permission_denied", "Expected an isolated, approved provider.");
            var declared = RequireManifest(plugin);
            if (!declared.HasProviders || !declared.Permissions.Contains(key))
                throw PluginRpcException.Denied(plugin, key);
            ValidateStart(declared);
            string provider = ProviderManifest.ProviderId(plugin);
            return PyDict.Of("capability", key, "provider", provider, "version", declared.Version,
                "hostVersion", Providers.Host.Version(key), "selected", Providers.Host.Provider(key) == provider);
		case "config.get":
			return EffectiveConfig(RequireManifest(plugin));
		case "config.set":
		{
			PluginManifest m = RequireManifest(plugin);
			SetConfig(m, Py.S(prm.Get("key")), prm.Get("value"));
			return null;
		}
		case "ui.register":
		{
			PluginManifest m = RequireManifest(plugin);
			string kind = Py.S(prm.Get("kind"));
			if (!PluginManifest.IsUiKind(kind))
			{
				throw new PluginRpcException("invalid_params", "未知 UI 类型：" + kind);
			}
			RequirePermission(m, kind == "overlay" ? PluginPermissions.UiOverlay : PluginPermissions.Ui);
			OnUiRegister(plugin, kind, (prm.Get("spec") as PyDict) ?? new PyDict());
			return null;
		}
		case "ui.unregister":
		{
			PluginManifest m = RequireManifest(plugin);
			RequirePermission(m, PluginPermissions.Ui);
			OnUiUnregister(plugin, Py.S(prm.Get("kind")), Py.S(prm.Get("id")));
			return null;
		}
		// PLUGIN-UI-EXT：扩展设置（ctx.settings.*）。不需要额外权限：只读写扩展自己的值
		case "settings.register":
		case "settings.unregister":
		case "settings.get":
		case "settings.set":
			RequireManifest(plugin);
			return OnSettingsRequest(plugin, method, prm);
		case "events.subscribe":
		case "events.unsubscribe":
			return _api.Handle(plugin, method, prm);
		case "event":
			OnEvent(plugin, Py.S(prm.Get("topic")), prm.Get("data"));
			return null;
		case "hook.failed":
			// Node 宿主自己吞掉了扩展钩子的异常，只在上面的 error 日志里留一行；这里把它变成
			// 宿主侧统一的失败路径（落日志 + 广播 hook.failed 主题），与 C# 侧超时/异常的路径合流。
			PluginHooks.ReportFailure(plugin, Py.S(prm.Get("hook")), Py.S(prm.Get("error")), new PyDict());
			return null;
		default:
			// launcher / ui.* / tools.* / hooks.* / plugin.* / attachments.* / llm.* / credentials.* /
			// ai.chats.* / presets.* 都在 PluginHostApi；它不认识的方法回 -32601。
			return _api.Handle(plugin, method, prm, delegate(string m, PyDict p)
			{
				try
				{
					host.Peer.Notify(m, p);
				}
				catch (Exception)
				{
				}
			});
		}
	}

	private void HandleNotification(NodeHostProcess host, string method, PyDict prm)
	{
		ThreadPool.QueueUserWorkItem(delegate
		{
			try
			{
				HandleRequest(host, method, prm);
			}
			catch (Exception)
			{
			}
		});
	}

	/// <summary>扩展清单（不存在/非法 id 都回 unknown_plugin）。</summary>
	public PluginManifest RequireManifest(string plugin)
    {
        var manifest = ReadManifest(plugin);
        PluginLifecycle.RejectForeign(_store.Get(plugin));
        if (manifest.IsDeclarative) throw new PluginRpcException("permission_denied", "Declarative views do not use RPC.");
        return manifest;
    }

    private PluginManifest ReadManifest(string plugin)
	{
		if (string.IsNullOrEmpty(plugin) || PluginManifest.IsValidId(plugin) == false)
		{
			throw new PluginRpcException("unknown_plugin", "未知扩展：" + plugin);
		}
		var record = _store.Get(plugin);
        if (record?.Source == "dev") AdvancedExtensions.RequireDevTools();
        string dir = record?.Source == "dev" ? record.DevPath : _dirs.PluginDir(plugin);
		if (!File.Exists(Path.Combine(dir, PluginManifest.FileName)))
		{
			throw new PluginRpcException("unknown_plugin", "未知扩展：" + plugin);
		}
		var manifest = PluginManifest.LoadDir(dir);
        if (manifest.Id != plugin) throw new PluginRpcException("permission_denied", "Wrong extension identity.");
        return manifest;
	}

	private void ValidateStart(PluginManifest m)
    {
        var record = _store.Get(m.Id);
        PluginLifecycle.RejectForeign(record);
        if (record?.Managed != true && !m.HasProviders) return;
        if (record?.Enabled != true) throw new ValueError(I18nCore.Tr("扩展或权限已变化，请重新检查安装包。"));
        PluginLifecycle.VerifyReviewedFiles(_dirs, record, m);
        if (m.HasProviders) Providers.Preflight(m, record);
        foreach (var dep in m.Dependencies)
            if (_store.Get(dep.Key)?.Enabled != true || !IsLoaded(dep.Key)
                || _store.Get(dep.Key)?.HostMode == "isolated" || !SemVer.Satisfies(_store.Get(dep.Key)?.Version ?? "", dep.Value))
                throw new ValueError(I18nCore.Tr("请先启用依赖：") + dep.Key);
    }

    private HashSet<string> GrantedOf(PluginManifest m)
	{
		HashSet<string> set = new HashSet<string>(m.Permissions, StringComparer.Ordinal);
		PluginRecord r = _store.Get(m.Id);
		if (r?.Managed == true)
        {
            if (!r.Enabled || r.RequiresConsent) set.Clear();
            else set.IntersectWith(r.GrantedPermissions);
            return set;
        }
        if (r?.GrantedPermissions != null)
		{
			foreach (string p in r.GrantedPermissions)
			{
				set.Add(p);
			}
		}
		return set;
	}

	private bool HasPermission(string plugin, string permission)
	{
		lock (_lock)
		{
			return _perms.TryGetValue(plugin, out HashSet<string> set) && set.Contains(permission);
		}
	}

	/// <summary>
	/// 受管理的新安装只使用经过确认且仍在声明中的权限。
	/// 早期版本的用户授权记录保留兼容语义。
	/// </summary>
	public void RequirePermission(PluginManifest m, string permission)
	{
		bool granted = GrantedOf(m).Contains(permission);
		if (!granted)
		{
			throw PluginRpcException.Denied(m.Id, permission);
		}
	}

	/// <summary>manifest 默认值 + plugins.json 里存的值（secret 项没有实现，保持默认）。</summary>
	public PyDict EffectiveConfig(PluginManifest m)
	{
		PyDict cfg = m.ConfigDefaults();
		PluginRecord r = _store.Get(m.Id);
		if (r != null)
		{
			foreach (KeyValuePair<string, object> kv in r.Config)
			{
				if (m.Config.ContainsKey(kv.Key) && !m.IsSecretConfig(kv.Key))
				{
					cfg[kv.Key] = kv.Value;
				}
			}
		}
		return cfg;
	}

    /// <summary>Publish committed configuration edits to this extension's live Node host, without restarting it.</summary>
    public void NotifyCommittedConfig(PluginManifest m, IEnumerable<string> keys)
    {
        if (!IsLoaded(m.Id)) return;
        var host = CurrentHost(m.Id);
        if (host == null) return;
        var values = EffectiveConfig(m);
        foreach (var key in keys)
        {
            if (!m.Config.ContainsKey(key) || m.IsSecretConfig(key)) continue;
            try { host.Peer.Notify("plugin.configChanged", PyDict.Of("id", m.Id, "key", key, "value", values.Get(key))); }
            catch (Exception ex) { OnHostLog(I18nCore.Tr("推送事件失败：") + ex.Message); return; }
        }
    }

	private void SetConfig(PluginManifest m, string key, object value)
	{
		if (m.IsSecretConfig(key))
		{
			// 密钥落盘要 SecretStore（DESIGN §2 credentials）；Linux 第一阶段没有，不能明文写进 plugins.json
			throw new PluginRpcException("unsupported", "Linux 版暂不支持 secret 配置项：" + key);
		}
		object v = m.CoerceConfig(key, value);
		_store.Update(m.Id, delegate(PluginRecord r)
		{
			r.Config[key] = v;
		});
		NotifyCommittedConfig(m, new[] { key });
	}

	/// <summary>manifest 的 contributes.agentPresets → AI 预设注册表（加载时登记，卸载时撤回）。</summary>
	private void RegisterManifestPresets(PluginManifest m)
	{
		foreach (PyDict raw in m.AgentPresets)
		{
			try
			{
				TipCL.Core.Launcher.Ai.AiPresets.Register(TipCL.Core.Launcher.Ai.AiPreset.FromDict(m.Id, raw, m.SourceDirectory(_dirs)));
			}
			catch (Exception ex)
			{
				OnPluginLog(m.Id, "warn", "AI 预设没注册上：" + ex.Message); // i18n:ignore(扩展诊断日志)
			}
		}
	}

	private PyDict Fail(string id, string error)
	{
		error = error ?? "";
		OnState(id, "error", error);
		return PyDict.Of("ok", false, "error", error);
	}

	public PyDict LoadParams(PluginManifest m)
	{
		PluginRecord r = _store.Get(m.Id);
		Directory.CreateDirectory(_dirs.DataDir(m.Id));
		// granted 给的是**生效**权限（manifest 声明 + plugins.json 显式授予）：宿主侧 plugin.can() 用它做
		// permittedTopic / ai.sessions 这类判断，而 Linux 第一阶段没有「启用前逐项确认」流程，
		// manifest 声明即视为已授予（与 RequirePermission 同一口径）。只传 plugins.json 那一份会让
		// 宿主把我们这边放行的事件又按「无权限」丢掉。
		return PyDict.Of("id", m.Id, "dir", r?.Source == "dev" ? r.DevPath : _dirs.PluginDir(m.Id), "dataDir", _dirs.DataDir(m.Id), "main", m.Main.Cast<object>().ToList(), "client", m.Client, "manifest", m.Raw, "config", EffectiveConfig(m), "granted", GrantedOf(m).Cast<object>().ToList(), "dev", r?.Source == "dev", "cacheDir", _dirs.CacheDir(m.Id), "logFile", _dirs.LogFile(m.Id));
	}

	public void Dispose()
	{
		lock (_lock)
		{
			_disposed = true;
		}
		_isolated.Dispose();
        ShutdownHost();
	}

	// ───────────────────── 事件推送（宿主 → 订阅了主题的扩展） ─────────────────────

	/// <summary>
	/// 把一条主题事件推给订阅了的扩展（宿主合成一条 <c>event</c> 通知，params.plugins 列出收件扩展）。
	/// 投递前按 <see cref="PluginTopics.PermissionFor"/> 过滤 —— 与 host.mjs 的 permittedTopic 同一套规则。
	/// 返回收到这条事件的扩展数（0 = 没人要，调用方可以据此省掉构造 data 的开销）。
	/// </summary>
	public int Publish(string topic, object data, IList<string> only = null)
	{
		if (string.IsNullOrEmpty(topic))
		{
			return 0;
		}
		List<string> targets = new List<string>();
		lock (_lock)
		{
			foreach (string id in _loaded)
			{
				if (only != null && only.Count > 0 && !only.Contains(id))
				{
					continue;
				}
				if (!_subs.TryGetValue(id, out HashSet<string> set) || !set.Any(p => PluginTopics.Matches(p, topic)))
				{
					continue;
				}
				if (only == null || only.Count == 0)
				{
					string perm = PluginTopics.PermissionFor(topic);
					if (perm != null && !(_perms.TryGetValue(id, out HashSet<string> granted) && granted.Contains(perm)))
					{
						continue;
					}
				}
				targets.Add(id);
			}
		}
		if (targets.Count == 0)
		{
			return 0;
		}
		EmitToPlugins(topic, data, targets);
		return targets.Count;
	}

	/// <summary>有没有还在运行的扩展订阅了这个主题（高频事件先问一句再构造 data）。</summary>
	public bool AnySubscriber(string topic)
	{
		lock (_lock)
		{
			foreach (string id in _loaded)
			{
				if (_subs.TryGetValue(id, out HashSet<string> set) && set.Any(p => PluginTopics.Matches(p, topic)))
				{
					return true;
				}
			}
		}
		return false;
	}

	/// <summary>某个扩展订阅了哪些主题（诊断 / 用例）。</summary>
	public List<string> SubscriptionsOf(string plugin)
	{
		lock (_lock)
		{
			return _subs.TryGetValue(plugin ?? "", out HashSet<string> set)
				? set.OrderBy(x => x, StringComparer.Ordinal).ToList()
				: new List<string>();
		}
	}

	// ───────────────────── IPluginHostApiHost（宿主 API 用到的能力） ─────────────────────

	void IPluginHostApiHost.RequirePermission(PluginManifest m, string permission)
	{
		RequirePermission(m, permission);
	}

	bool IPluginHostApiHost.IsRunning(string plugin)
	{
		return IsLoaded(plugin);
	}

	string IPluginHostApiHost.StateOf(string plugin)
	{
		return IsLoaded(plugin) ? "running" : "stopped";
	}

	void IPluginHostApiHost.SubscribeTopic(string plugin, string topic)
	{
		lock (_lock)
		{
			if (!_subs.TryGetValue(plugin, out HashSet<string> set))
			{
				_subs[plugin] = set = new HashSet<string>(StringComparer.Ordinal);
			}
			set.Add(topic);
		}
	}

	void IPluginHostApiHost.UnsubscribeTopic(string plugin, string topic)
	{
		lock (_lock)
		{
			if (_subs.TryGetValue(plugin, out HashSet<string> set))
			{
				set.Remove(topic);
			}
		}
	}

	void IPluginHostApiHost.EmitToPlugins(string topic, object data, IList<string> plugins)
	{
		EmitToPlugins(topic, data, plugins);
	}

	void IPluginHostApiHost.PublishEvent(string topic, object data)
	{
		Publish(topic, data);
	}

	/// <summary>把一条事件直接发给指定扩展（不走订阅表；credentials/config 这类定向投递用）。</summary>
	public void EmitToPlugins(string topic, object data, IList<string> plugins)
	{
		if (plugins == null || plugins.Count == 0)
		{
			return;
		}
        foreach (var group in plugins.GroupBy(CurrentHost))
        {
            var h = group.Key;
            if (h?.Running != true) continue;
            try { h.Peer.Notify("event", PyDict.Of("topic", topic, "data", data, "plugins", group.Cast<object>().ToList())); }
            catch (Exception ex) { OnHostLog(I18nCore.Tr("推送事件失败：") + ex.Message); }
        }
	}

	/// <summary>
	/// v2 §1.1：动作槽按钮被点击 → 向扩展发 ui.action 通知。
	/// 走 credentials.updated 同一条定向 event 通道（topic=ui.action，只发给这一个扩展），
	/// 扩展端 ctx.ui.onAction 从 data 里拿 {type, action, slot, context}。
	/// 宿主不等待扩展返回；扩展不在跑就静默丢弃（界面已经按启用状态隐藏了按钮）。
	/// </summary>
	public void NotifyAction(string plugin, string actionId, string slot, PyDict context)
	{
		if (string.IsNullOrEmpty(plugin) || string.IsNullOrEmpty(actionId))
		{
			return;
		}
		EmitToPlugins("ui.action", PyDict.Of(
			"type", "ui.action",
			"action", actionId,
			"slot", slot ?? "",
			"context", context ?? new PyDict()), new List<string> { plugin });
	}

	PyDict IPluginHostApiHost.ReloadPlugin(string plugin)
	{
        if (ReviewedReload == null) throw new ValueError(I18nCore.Tr("当前扩展无法重载。请确认启用状态或重启启动器。"));
        return ReviewedReload(plugin);
	}

	void IPluginHostApiHost.LogPlugin(string plugin, string level, string text)
	{
		OnPluginLog(plugin, level, text);
	}

	Func<PyDict, CancellationToken, object> IPluginHostApiHost.CreateToolExecutor(string plugin)
	{
		return CreateToolExecutor(plugin);
	}

	Func<PyDict, CancellationToken, object> IPluginHostApiHost.CreateHookHandler(string plugin, string hook)
	{
		return CreateHookHandler(plugin, hook);
	}

	/// <summary>
	/// 扩展工具的执行体：发 <c>tool.execute</c> 请求；取消时发 <c>tool.cancel</c> 通知（宿主据此 abort）。
	/// 宿主引用每次现取 —— 宿主崩溃重启后旧引用会永远挂住。
	/// </summary>
	public Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin)
	{
		return delegate(PyDict prm, CancellationToken ct)
		{
            using var operation = new Use(this, plugin);
			NodeHostProcess h = CurrentHost(plugin) ?? throw new PluginRpcException("host_unavailable", "Node 宿主没有运行，扩展工具无法执行"); // i18n:ignore(回给扩展的错误)
			string callId = Py.S(prm.Get("callId"));
			// 先通知宿主 abort、再取消这次 RPC:直接挂在同一个 token 上会撞顺序 ——
			// 请求自身的取消回调先跑(注册得更晚,LIFO),Request 立刻抛出、登记被 dispose,
			// 扩展的 abort 通知就可能整条丢掉(实测约六成概率)。
			using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
			using (ct.Register(delegate
			{
				try
				{
					h.Peer.Notify("tool.cancel", PyDict.Of("callId", callId, "plugin", plugin));
				}
				catch (Exception)
				{
				}
				finally
				{
					try
					{
						linked.Cancel(); // 宿主收到 abort 之后再撤销挂着的请求
					}
					catch (Exception)
					{
					}
				}
			}))
			{
				object result = h.Peer.Request("tool.execute", prm, null, linked.Token);
				// 取消与扩展返回会赛跑:扩展可能在 abort 之后照样 resolve(它自己写了 "aborted")。
				// 用户点了停止就以「取消」为准,不要把扩展迟到的那份结果当成功。
				if (ct.IsCancellationRequested)
				{
					throw new OperationCanceledException(ct);
				}
				return result;
			}
		};
	}

	/// <summary>扩展钩子的执行体：发 <c>hook.invoke</c> 请求（超时用 PluginHooks.Timeout）。</summary>
	public Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook)
	{
		return delegate(PyDict data, CancellationToken ct)
		{
            using var operation = new Use(this, plugin);
			NodeHostProcess h = CurrentHost(plugin) ?? throw new PluginRpcException("host_unavailable", "Node 宿主没有运行，扩展钩子无法执行"); // i18n:ignore(回给扩展的错误)
			return h.Peer.Request("hook.invoke", PyDict.Of("plugin", plugin, "hook", hook, "data", data), PluginHooks.Timeout, ct);
		};
	}

	internal NodeHostProcess CurrentHost(string plugin = null)
	{
		lock (_lock)
		{
            NodeHostProcess h = plugin != null && (_isolated.Contains(plugin) || (!IsLoaded(plugin) && _store.Get(plugin)?.HostMode == "isolated")) ? _isolated.For(plugin) : _host;
			return h != null && h.Running && h.Peer != null && !h.Peer.IsClosed ? h : null;
		}
	}
}
