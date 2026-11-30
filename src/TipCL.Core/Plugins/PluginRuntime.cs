// Node 插件运行时（Linux 第一阶段）：懒启动一个 node 宿主进程，按需 load/unload 插件。
//
// 分工与 Windows 版 PluginManager 的宿主那一半对齐：
//   · 宿主进程生命周期(启动/hello/退出/崩溃重启策略)在这里；
//   · 插件状态、日志落盘、UI 贡献登记在 PluginHost —— 通过 OnState/OnPluginLog/OnUiRegister 回调，
//     不让运行时反过来依赖宿主，测试可以只挂一个假宿主脚本跑。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Node 插件运行时：一个 <c>node host.mjs</c> 子进程装下所有 <c>runtime:"node"</c> 插件。
/// 线程安全；回调都在别的线程上触发，订阅方自行调度。
/// </summary>
public sealed class PluginRuntime : IDisposable
{
	/// <summary>宿主进程没有在 30 秒内完成 host.hello 就判死（Node 冷启动 + 杀软扫描的真实上界）。</summary>
	public static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(30.0);

	private readonly PluginDirs _dirs;

	private readonly PluginStateStore _store;

	private readonly string _tipclVersion;

	private readonly object _lock = new object();

	private readonly object _ensureLock = new object();

	private NodeHostProcess _host;

	private NodeRuntime.NodeInfo _node;

	private string _hostState = "stopped";

	private string _hostError = "";

	private ManualResetEventSlim _hello;

	private bool _disposed;

	/// <summary>重启策略已放弃：只挡住「自动重启」，手动 Start 会把它清掉（对齐 Windows RestartHost 的 Reset）。</summary>
	private bool _restartBlocked;

	/// <summary>宿主上正在跑的插件。</summary>
	private readonly HashSet<string> _loaded = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>应该跑着的插件（宿主崩了以后按这个表重载；Stop 会把它删掉）。</summary>
	private readonly HashSet<string> _wanted = new HashSet<string>(StringComparer.Ordinal);

	private readonly RestartPolicy _restart = new RestartPolicy();

	// ── 注入点：生产走 NodeRuntime，测试可以换成假宿主脚本 ──
	public Func<PluginDirs, NodeRuntime.NodeInfo> Locate = NodeRuntime.Locate;

	public Func<PluginDirs, DownloadManager, Action<string>, NodeRuntime.NodeInfo> Download = (PluginDirs d, DownloadManager dm, Action<string> log) => NodeRuntime.Download(d, dm, log);

	public Func<string, string, string, NodeHostProcess> HostFactory = (string node, string script, string token) => new NodeHostProcess(node, script, token);

	// ── 回调 ──
	/// <summary>宿主自身的一行日志（stderr 无前缀 / [host]，以及运行时的状态说明）。</summary>
	public Action<string> OnHostLog = _ => { };

	/// <summary>插件 stderr / log 请求：(id, level, text)。</summary>
	public Action<string, string, string> OnPluginLog = (string id, string level, string text) => { };

	/// <summary>插件状态变化：(id, running|error|stopped, error)。</summary>
	public Action<string, string, string> OnState = (string id, string state, string error) => { };

	/// <summary>插件 ui.register：(id, kind, spec)。</summary>
	public Action<string, string, PyDict> OnUiRegister = (string id, string kind, PyDict spec) => { };

	/// <summary>插件 ui.unregister：(id, kind, id)。</summary>
	public Action<string, string, string> OnUiUnregister = (string id, string kind, string uiId) => { };

	/// <summary>宿主发来的 event 通知：(plugin id 或空, topic, data)。</summary>
	public Action<string, string, object> OnEvent = (string id, string topic, object data) => { };

	public PluginRuntime(PluginDirs dirs, PluginStateStore store, string tipclVersion = null)
	{
		_dirs = dirs ?? new PluginDirs();
		_store = store ?? new PluginStateStore(_dirs.StateFile);
		_tipclVersion = tipclVersion ?? AppInfo.APP_VERSION;
	}

	public PluginDirs Dirs => _dirs;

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

	/// <summary>当前宿主上的插件 id 快照。</summary>
	public List<string> LoadedIds()
	{
		lock (_lock)
		{
			return _loaded.ToList();
		}
	}

	/// <summary>加载并启动一个 Node 插件；host 没起来就先起（必要时下载便携版 Node）。</summary>
	public PyDict Start(string id)
	{
		if (_disposed)
		{
			throw new ObjectDisposedException("PluginRuntime");
		}
		PluginManifest m;
		try
		{
			m = PluginManifest.LoadDir(_dirs.PluginDir(id));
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
			if (_loaded.Contains(id) && _host != null && _host.Running)
			{
				return PyDict.Of("ok", true, "state", "running");
			}
		}
		if (!EnsureHost(true))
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
			}
			OnState(id, "running", "");
			return PyDict.Of("ok", true, "state", "running");
		}
		catch (Exception ex)
		{
			string msg = (ex is PluginRpcException pre) ? pre.Message : ex.Message;
			return Fail(id, "加载失败：" + msg);
		}
	}

	/// <summary>卸载一个插件（宿主不在跑就直接当已停）。</summary>
	public PyDict Stop(string id)
	{
		NodeHostProcess h;
		bool wasLoaded;
		lock (_lock)
		{
			_wanted.Remove(id);
			wasLoaded = _loaded.Remove(id);
			h = _host;
		}
		if (wasLoaded && h != null && h.Running)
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
		OnState(id, "stopped", "");
		return PyDict.Of("ok", true, "state", "stopped");
	}

	/// <summary>停掉宿主（卸载全部插件后退出），再启动时重新握手。</summary>
	public void ShutdownHost()
	{
		NodeHostProcess h;
		lock (_lock)
		{
			h = _host;
			_host = null;
			_hostState = "stopped";
			_loaded.Clear();
			_wanted.Clear();
			_restartBlocked = false;
			_restart.Reset();
		}
		if (h != null)
		{
			h.OnExit = null;
			h.Shutdown(TimeSpan.FromSeconds(5.0));
		}
	}

	// ───────────────────────────── 宿主启动 / 退出 ─────────────────────────────

	private bool EnsureHost(bool explicitCall = false)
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
			return EnsureHostLocked(explicitCall);
		}
	}

	private bool EnsureHostLocked(bool explicitCall)
	{
		lock (_lock)
		{
			_hostState = "starting";
			_hostError = "";
		}
		NodeRuntime.NodeInfo node;
		try
		{
			node = _node ?? Locate(_dirs);
			if (node == null)
			{
				OnHostLog("找不到 Node " + NodeRuntime.MinMajor + "+，尝试下载便携版…");
				node = Download(_dirs, new DownloadManager(), OnHostLog);
			}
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
		return PyDict.Of("tipclVersion", _tipclVersion, "lang", I18nCore.CurrentLang, "home", _dirs.Home);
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
			lost = _loaded.ToList();
			_loaded.Clear();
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
		}
		if (!_restart.RecordCrash())
		{
			lock (_lock)
			{
				_wanted.Clear();
				_restartBlocked = true;
			}
			SetHostError("Node 宿主 30 秒内崩溃超过 " + _restart.MaxCrashes + " 次，已停止。请查看插件日志。");
			return;
		}
		List<string> reload;
		lock (_lock)
		{
			reload = _wanted.ToList();
		}
		// 和 Windows 一样延迟 1 秒重启：给崩溃的插件/端口一点冷却时间，也避免立即再次撞死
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
		case "events.subscribe":
		case "events.unsubscribe":
			// 第一阶段没有事件源（launcher/AI 事件留给后续），先接受请求：宿主 load 时会发，
			// 回 -32601 只会让每个插件在日志里多一条「订阅失败」。
			return null;
		case "event":
			OnEvent(plugin, Py.S(prm.Get("topic")), prm.Get("data"));
			return null;
		default:
			throw PluginRpcException.MethodNotFound(method);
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

	private PluginManifest RequireManifest(string plugin)
	{
		if (string.IsNullOrEmpty(plugin) || !PluginManifest.IsValidId(plugin))
		{
			throw new PluginRpcException("unknown_plugin", "未知插件：" + plugin);
		}
		string dir = _dirs.PluginDir(plugin);
		if (!File.Exists(Path.Combine(dir, PluginManifest.FileName)))
		{
			throw new PluginRpcException("unknown_plugin", "未知插件：" + plugin);
		}
		return PluginManifest.LoadDir(dir);
	}

	/// <summary>
	/// 第一阶段没有「启用前逐项确认权限」的界面流程，所以 manifest 里声明过的权限直接视为已授予
	/// （plugins.json 里显式授予的也算）。等权限确认页做出来，这里改成只看 GrantedPermissions。
	/// </summary>
	private void RequirePermission(PluginManifest m, string permission)
	{
		PluginRecord r = _store.Get(m.Id);
		bool granted = m.Permissions.Contains(permission) || (r?.GrantedPermissions?.Contains(permission) ?? false);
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
	}

	private PyDict Fail(string id, string error)
	{
		error = error ?? "";
		OnState(id, "error", error);
		return PyDict.Of("ok", false, "error", error);
	}

	private PyDict LoadParams(PluginManifest m)
	{
		PluginRecord r = _store.Get(m.Id);
		Directory.CreateDirectory(_dirs.DataDir(m.Id));
		return PyDict.Of("id", m.Id, "dir", _dirs.PluginDir(m.Id), "dataDir", _dirs.DataDir(m.Id), "main", m.Main.Cast<object>().ToList(), "client", m.Client, "manifest", m.Raw, "config", EffectiveConfig(m), "granted", (r?.GrantedPermissions ?? new List<string>()).Cast<object>().ToList(), "dev", r?.Source == "dev", "cacheDir", _dirs.CacheDir(m.Id), "logFile", _dirs.LogFile(m.Id));
	}

	public void Dispose()
	{
		lock (_lock)
		{
			_disposed = true;
		}
		ShutdownHost();
	}
}
