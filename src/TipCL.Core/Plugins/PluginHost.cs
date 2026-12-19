// M3-C1 扩展宿主最小落地(进程内);M4-H P6 改为「文件级真做 + 运行时不假装」;
// 本阶段(Linux 第一阶段)接上 Node 运行时:runtime:"node" 的扩展由 PluginRuntime 拉起的
// node host.mjs 子进程真的执行,.NET(WPF)扩展仍然如实报错。
// 语义对齐 Windows 版 Core/Plugins/PluginManager.cs 的启停落盘 + 目录/清单/日志约定;
// 宿主进程与 RPC 在 PluginRuntime/NodeHostProcess/JsonRpcPeer,本类只管:
//   状态快照、日志落盘、UI 贡献汇总、安装/卸载门面。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>扩展运行态快照,供页面/门面读取。</summary>
public sealed class PluginInstanceInfo
{
	public string Id = "";
	public string Dir = "";
	public PluginManifest Manifest;
	public bool Enabled;
	/// <summary>running / stopped / disabled / error</summary>
	public string State = "stopped";
	public string Error = "";
}

/// <summary>
/// 进程内扩展宿主:启停走 PluginStateStore 落盘;事件 Changed 通知界面刷新;
/// UI 贡献 = manifest 静态声明 + 运行时 ui.register。Node 扩展跑在 PluginRuntime 的宿主子进程里。
/// </summary>
public sealed partial class PluginHost : IDisposable
{
	/// <summary>扩展状态变化(id,"" 表示全量刷新)。UI 线程无关,订阅方自行调度。</summary>
	public event Action<string> Changed;

	private readonly PluginDirs _dirs;
	private readonly PluginStateStore _store;
	private readonly string _tipclVersion;
	private readonly Lazy<PluginInstaller> _installer;
	private readonly Lazy<PluginRuntime> _runtime;

	/// <summary>当前跑着的扩展 id(与 PluginRuntime 的加载表同步)。</summary>
	private readonly HashSet<string> _running = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>加载失败的原因(id → 文案),让 Discover/Info 能把 error 如实报出来。</summary>
	private readonly Dictionary<string, string> _errors = new Dictionary<string, string>(StringComparer.Ordinal);

	/// <summary>运行时 ui.register 的贡献(id → (kind, spec) 列表)。</summary>
	private readonly Dictionary<string, List<(string kind, PyDict spec)>> _uiRuntime = new Dictionary<string, List<(string kind, PyDict spec)>>(StringComparer.Ordinal);

	private readonly object _uiLock = new object();

	/// <summary>日志写在多个线程上(宿主 stderr 线程 + 每条 log 请求的线程池线程),不串行会丢行。</summary>
	private static readonly object LogLock = new object();

	/// <summary>_running / _errors 会被运行时回调线程和页面线程同时碰。</summary>
	private readonly object _stateLock = new object();

	/// <summary>启动加载与「启用即运行」可能同时发生（启动线程 + 用户点开关），串行化免得同扩展被起两次。</summary>
	private readonly object _loadLock = new object();

	public PluginHost(PluginDirs dirs = null, string tipclVersion = TipCL.Core.Launcher.AppInfo.APP_VERSION)
	{
		_dirs = dirs ?? new PluginDirs();
		_store = new PluginStateStore(_dirs.StateFile);
		_store.Load();
		_tipclVersion = tipclVersion;
		_installer = new Lazy<PluginInstaller>(() => new PluginInstaller(_dirs, _store,
			(string id) => _store.Get(id)?.Version ?? ""));
		_runtime = new Lazy<PluginRuntime>(CreateRuntime);
		// 钩子失败要落日志 + 广播 hook.failed：这里挂一次，全进程共用一份（Windows 版同样用一个静态回调）。
		PluginHooks.OnFailure = OnHookFailure;
	}

	/// <summary>钩子抛错 / 超时：写扩展日志，并广播 <c>hook.failed</c>（需要 launcher 权限的扩展才收得到）。</summary>
	private void OnHookFailure(string plugin, string hook, string message, PyDict data)
	{
		try
		{
			AppendLog(plugin, "[hook] " + message);
		}
		catch (Exception)
		{
		}
		try
		{
			Runtime.Publish("hook.failed", PyDict.Of("plugin", plugin, "hook", hook, "error", message, "data", data ?? new PyDict()));
		}
		catch (Exception)
		{
		}
	}

	/// <summary>把一条事件广播给订阅了的扩展（App 侧的事件桥调用）。</summary>
	public int Publish(string topic, object data, IList<string> only = null)
	{
		try
		{
			return Runtime.Publish(topic, data, only);
		}
		catch (Exception)
		{
			return 0;
		}
	}

	public bool AnySubscriber(string topic) => Runtime.AnySubscriber(topic);

	public PluginDirs Dirs => _dirs;
	public PluginStateStore StateStore => _store;
	public PluginInstaller Installer => _installer.Value;

	/// <summary>Node 扩展运行时(宿主子进程)。测试可直接换注入点(见 PluginRuntime)。</summary>
	public PluginRuntime Runtime => _runtime.Value;

	/// <summary>宿主级日志文件(plugin-logs/_host.log)。</summary>
	public string HostLogFile => Path.Combine(_dirs.LogsRoot, "_host.log");

	private PluginRuntime CreateRuntime()
	{
		PluginRuntime rt = new PluginRuntime(_dirs, _store, _tipclVersion);
		rt.OnHostLog = AppendHostLog;
		rt.OnPluginLog = delegate(string id, string level, string text)
		{
			AppendLog(id, "[" + level + "] " + text);
		};
		rt.OnState = OnRuntimeState;
        rt.ReviewedReload = Reload;
		rt.OnUiRegister = OnRuntimeUiRegister;
		rt.OnUiUnregister = OnRuntimeUiUnregister;
		rt.OnSettingsRequest = OnSettingsRequest;
		rt.OnEvent = delegate(string id, string topic, object data)
		{
			// 第一阶段没有事件总线消费方:落到日志里,后续接 launcher/AI 事件源时再分发
			string line = "[event] " + topic + " " + PyJson.Dumps(data);
			if (string.IsNullOrEmpty(id))
			{
				AppendHostLog(line);
			}
			else
			{
				AppendLog(id, line);
			}
		};
		return rt;
	}

	private void OnRuntimeState(string id, string state, string error)
	{
		lock (_stateLock)
		{
			if (state == "running")
			{
				_running.Add(id);
				_errors.Remove(id);
			}
			else
			{
				_running.Remove(id);
				if (state == "error")
				{
					_errors[id] = error ?? "";
				}
			}
		}
		if (state != "running")
		{
            ClearRuntimeUi(id);
			// 扩展已经不在了：它注册的 AI 工具与钩子不能留着 —— 留着会让模型把调用发到一个死掉的宿主上。
			PluginTools.UnregisterPlugin(id);
			PluginHooks.UnregisterPlugin(id);
			// 动作槽同理：按钮留在世界行上就是个点了没反应的死按钮。
			PluginActions.UnregisterPlugin(id);
		}
		Changed?.Invoke(id);
	}

	private void OnRuntimeUiRegister(string id, string kind, PyDict spec)
	{
		// PLUGIN-UI-EXT：action / settingsSection / settingsPage 先按 schema 规整（与 WPF RegisterUi 同一口径），错误回给扩展
		spec = NormalizeUiSpec(kind, spec ?? new PyDict());
		lock (_uiLock)
		{
			if (!_uiRuntime.TryGetValue(id, out List<(string kind, PyDict spec)> list))
			{
				list = new List<(string kind, PyDict spec)>();
				_uiRuntime[id] = list;
			}
			string uiId = Py.Strip(Py.S(spec.Get("id")));
			list.RemoveAll((x) => x.kind == kind && Py.Strip(Py.S(x.spec.Get("id"))) == uiId);
			list.Add((kind, spec));
		}
		Changed?.Invoke(id);
		Changed?.Invoke("");
	}

	private void OnRuntimeUiUnregister(string id, string kind, string uiId)
	{
		bool changed;
		lock (_uiLock)
		{
			changed = _uiRuntime.TryGetValue(id, out List<(string kind, PyDict spec)> list) && list.RemoveAll((x) => x.kind == kind && Py.Strip(Py.S(x.spec.Get("id"))) == uiId) > 0;
		}
		if (changed)
		{
			Changed?.Invoke(id);
			Changed?.Invoke("");
		}
	}

	private void ClearRuntimeUi(string id)
	{
		lock (_uiLock)
		{
			_uiRuntime.Remove(id);
		}
	}

	public List<PluginInstanceInfo> Discover()
	{
		_store.Load(); // 拉取外部(页面/其他宿主)对 plugins.json 的改动
		List<PluginInstanceInfo> list = new List<PluginInstanceInfo>();
		try
		{
			var links = _store.All().Where(r => r.Source == "dev" && !string.IsNullOrEmpty(r.DevPath)).ToDictionary(r => r.Id);
            foreach (var link in links.Values)
            {
                try { list.Add(InfoOf(link.Id, link.DevPath)); }
                catch (Exception e) { list.Add(new PluginInstanceInfo { Id = link.Id, Dir = link.DevPath, State = "error", Error = Py.ExcStr(e) }); }
            }
            foreach (string dir in Directory.Exists(_dirs.PluginsRoot) ? Directory.EnumerateDirectories(_dirs.PluginsRoot) : Enumerable.Empty<string>())
			{
				string name = Path.GetFileName(dir);
				if (links.ContainsKey(name) || name.StartsWith(".", StringComparison.Ordinal))
				{
					continue;
				}
				PluginInstanceInfo info;
				try
				{
					info = InfoOf(name, dir);
				}
				catch (Exception e)
				{
					info = new PluginInstanceInfo { Id = name, Dir = dir, State = "error", Error = Py.ExcStr(e) };
				}
				list.Add(info);
			}
		}
		catch (Exception)
		{
		}
		return list.OrderBy((PluginInstanceInfo i) => i.Id, StringComparer.Ordinal).ToList();
	}

	private PluginInstanceInfo InfoOf(string id, string dir)
	{
		PluginManifest m = PluginManifest.LoadDir(dir);
        if (m.Id != id) throw new ValueError("Extension identity does not match its folder.");
		PluginRecord r = _store.Get(id);
		string tampered = r?.Managed == true && r.ManifestHash != PluginLifecycle.ManifestHash(m)
			? I18nCore.Tr("清单读取失败：扩展清单与安装时不一致，请重新检查安装包。") : "";
		bool enabled = tampered.Length == 0 && r?.Enabled == true && !r.RequiresConsent && r.Source != "wpf-view";
		bool dev = r?.Source == "dev";
		string state;
		string error = "";
		if (tampered.Length > 0)
        {
            state = "error";
            error = tampered;
        }
		else if (!enabled)
        {
            // The crash circuit-breaker may disable startup while a useful cause is still known.
            state = MemoryState(id, out _, out string failure) && !string.IsNullOrEmpty(failure)
                ? "error" : "disabled";
            if (state == "error") error = failure;
        }
		else if (!m.EngineOk(_tipclVersion, out string engErr))
		{
			state = "error";
			error = engErr ?? "";
		}
		else if (MemoryState(id, out bool running, out string loadError))
		{
			if (running)
			{
				state = "running";
			}
			else
			{
				state = "error";
				error = loadError;
			}
		}
		else
		{
			state = "stopped";
		}
		if (dev && state == "stopped")
		{
			state = "dev";
		}
		return new PluginInstanceInfo { Id = id, Dir = dir, Manifest = m, Enabled = enabled, State = state, Error = error };
	}

	public PluginInstanceInfo Info(string id)
	{
		var record = _store.Get(id);
        string dir = record?.Source == "dev" && !string.IsNullOrEmpty(record.DevPath) ? record.DevPath : _dirs.PluginDir(id);
		if (!Directory.Exists(dir))
		{
			return null;
		}
		return InfoOf(id, dir);
	}

	public bool IsRunning(string id)
	{
		lock (_stateLock)
		{
			if (_running.Contains(id))
			{
				return true;
			}
		}
		return _runtime.IsValueCreated && _runtime.Value.IsLoaded(id);
	}

	/// <summary>进程内的运行/错误快照；返回 false 表示既没在跑也没记错误（就是 stopped）。</summary>
	private bool MemoryState(string id, out bool running, out string error)
	{
		lock (_stateLock)
		{
			running = _running.Contains(id);
			error = _errors.TryGetValue(id, out string e) ? e : "";
			return running || error.Length > 0;
		}
	}

	/// <summary>启用并启动扩展。Node 扩展走 PluginRuntime 的宿主子进程;.NET 扩展如实报错。</summary>
	public PyDict Start(string id)
	{
		PluginInstanceInfo info = Info(id);
		if (info == null)
		{
			throw new PyException("PluginError", "扩展不存在:" + id);
		}
		// 只有「清单读不出来 / engines 不满足 / 运行时本身不支持」才在启动前拦截;
		// 上一次运行失败的 error 不能挡住重试。
		string err;
		if (info.Manifest == null)
		{
			err = info.Error.Length > 0 ? info.Error : "扩展清单读不出来。";
		}
		else if (!info.Manifest.EngineOk(_tipclVersion, out string engineError))
		{
			err = engineError ?? "";
		}
		else
		{
			err = NoRuntimeReason(info.Manifest);
		}
		if (err.Length > 0)
		{
			AppendLog(id, "[host] 启动失败:" + err);
			lock (_stateLock)
			{
				_errors[id] = err;
			}
			Changed?.Invoke(id);
			return PyDict.Of("ok", false, "error", err);
		}
		bool prev = _store.Get(id)?.Enabled != false;
		PyDict r = Runtime.Start(id);
		if (!Py.Truthy(r.Get("ok")))
		{
			string why = Py.S(r.Get("error"));
			AppendLog(id, "[host] 启动失败:" + why);
			lock (_stateLock)
			{
				_errors[id] = why;
			}
			Changed?.Invoke(id);
			return r;
		}
		_store.Update(id, delegate (PluginRecord rec)
		{
			rec.Enabled = true;
		});
		lock (_stateLock)
		{
			_errors.Remove(id);
		}
		AppendLog(id, "[host] 已启动");
		Changed?.Invoke(id);
		if (!prev)
		{
			Changed?.Invoke("");
		}
		return PyDict.Of("ok", true, "state", "running");
	}

	/// <summary>
	/// 启动时把「已启用、能跑」的扩展全部拉起来（对齐参考版 LoadEnabled）。
	/// 依赖先起：manifest 的 dependencies 里已装的那个扩展优先；被依赖的没起来就不硬启，
	/// 记一条错误让界面如实显示。已禁用的、清单坏掉的、.NET 扩展都跳过（后者一直不跑）。
	/// 每个 Node 扩展都要起子进程（几百毫秒），调用方不要放在 UI 线程上。
	/// </summary>
	public List<string> LoadEnabled()
	{
		lock (_loadLock)
		{
			List<PluginInstanceInfo> all = Discover();
			Dictionary<string, PluginInstanceInfo> byId = new Dictionary<string, PluginInstanceInfo>(StringComparer.Ordinal);
			foreach (PluginInstanceInfo i in all)
			{
				byId[i.Id] = i;
			}
			List<string> started = new List<string>();
			HashSet<string> failed = new HashSet<string>(StringComparer.Ordinal);
			foreach (string id in LoadOrder(all, byId))
			{
				PluginInstanceInfo info = byId[id];
				if (!info.Enabled || info.Manifest == null || IsRunning(id))
				{
					continue;
				}
				if (NoRuntimeReason(info.Manifest).Length > 0)
				{
					continue; // .NET(WPF)扩展在 Linux 本来就没有运行时，别在这里制造"启动失败"
				}
				string missing = MissingDependency(info.Manifest, byId, failed);
				if (missing.Length > 0)
				{
					RecordLoadError(id, TipCL.Core.Launcher.I18nCore.Tr("依赖的扩展没有起来：") + missing);
					failed.Add(id);
					continue;
				}
				PyDict r = Start(id);
				if (Py.Truthy(r.Get("ok")))
				{
					started.Add(id);
				}
				else
				{
					failed.Add(id);
				}
			}
			return started;
		}
	}

	/// <summary>拓扑序：被依赖的排前面；成环就按 id 顺序兜底（环里的扩展各自照常启动，不互相拖死）。</summary>
	private List<string> LoadOrder(List<PluginInstanceInfo> all, Dictionary<string, PluginInstanceInfo> byId)
	{
		List<string> order = new List<string>();
		HashSet<string> done = new HashSet<string>(StringComparer.Ordinal);
		HashSet<string> visiting = new HashSet<string>(StringComparer.Ordinal);
		Action<string> visit = null;
		visit = delegate (string id)
		{
			if (done.Contains(id) || visiting.Contains(id))
			{
				return;
			}
			visiting.Add(id);
			PluginInstanceInfo info;
			if (byId.TryGetValue(id, out info) && info.Manifest != null)
			{
				foreach (string dep in info.Manifest.Dependencies.Keys)
				{
					if (byId.ContainsKey(dep))
					{
						visit(dep);
					}
				}
			}
			visiting.Remove(id);
			done.Add(id);
			order.Add(id);
		};
		foreach (PluginInstanceInfo info in all)
		{
			visit(info.Id);
		}
		return order;
	}

	private static string MissingDependency(PluginManifest m, Dictionary<string, PluginInstanceInfo> byId, HashSet<string> failed)
	{
		List<string> bad = new List<string>();
		foreach (string dep in m.Dependencies.Keys)
		{
			PluginInstanceInfo d;
			if (!byId.TryGetValue(dep, out d))
			{
				bad.Add(dep + TipCL.Core.Launcher.I18nCore.Tr("（没装）"));
			}
			else if (failed.Contains(dep) || !d.Enabled)
			{
				bad.Add(dep);
			}
		}
		return string.Join("、", bad);
	}

	private void RecordLoadError(string id, string message)
	{
		AppendLog(id, "[host] 启动时加载失败:" + message);
		lock (_stateLock)
		{
			_errors[id] = message;
		}
		Changed?.Invoke(id);
	}

	/// <summary>
	/// 启用 / 禁用(对齐参考版 plugins_set_enabled):落盘状态照改,启用时真的把它跑起来,禁用时真的卸载。
	/// <paramref name="granted"/> 是启用前逐项确认过的权限(参考版在 plugins.confirm 里收),
	/// 落盘进扩展的授权表;再启用时就不用重复问。
	/// </summary>
	public PyDict SetEnabled(string id, bool enabled, IList<string> granted = null)
	{
        if (!enabled) Management().GuardRemoval(id);
        var record = _store.Get(id);
        if (enabled && record?.Source == "dev") AdvancedExtensions.RequireDevTools();
        if (enabled && record?.RequiresConsent == true) throw new ValueError("Explicit approval required.");
        if (record?.Managed == true) granted = null; // Only ApproveAndEnable may replace managed grants.
        // A damaged/unmounted development directory must not trap a running extension.
        var info = enabled || record == null ? Info(id) : null;
        if (info == null && (enabled || record == null))
            throw new PyException("PluginError", "扩展不存在:" + id);
        if (enabled)
        {
            PluginLifecycle.VerifyReviewedFiles(_dirs, record, info.Manifest);
            if (info.Manifest.HasProviders) Runtime.Providers.Preflight(info.Manifest, record);
        }
		_store.Update(id, delegate (PluginRecord r)
		{
			r.Enabled = enabled;
			if (granted == null)
			{
				return;
			}
			foreach (string g in granted)
			{
				if (g.Length > 0 && !r.GrantedPermissions.Contains(g))
				{
					r.GrantedPermissions.Add(g);
				}
			}
		});
		if (!enabled)
		{
			try
			{
				Runtime.Stop(id);
			}
			catch (Exception)
			{
			}
			lock (_stateLock)
			{
				_running.Remove(id);
				_errors.Remove(id);
			}
			AppendLog(id, "[host] 已禁用");
			Changed?.Invoke(id);
			Changed?.Invoke("");
			return PyDict.Of("ok", true, "enabled", false, "runnable", false, "reason", "", "state", "disabled");
		}
		string reason = NoRuntimeReason(info.Manifest);
		AppendLog(id, "[host] 已启用");
		if (reason.Length > 0)
		{
			// 运行时本身就没有(.NET/WPF 扩展):启用状态照落盘,但如实告诉界面它不会被执行
			Changed?.Invoke(id);
			Changed?.Invoke("");
			return PyDict.Of("ok", true, "enabled", true, "runnable", false, "reason", reason, "state", "stopped");
		}
		PyDict started;
		lock (_loadLock)
		{
			started = IsRunning(id) ? PyDict.Of("ok", true, "state", "running") : Start(id);
		}
		string state = Py.S(started.Get("state"));
		string error = Py.Truthy(started.Get("ok")) ? "" : Py.S(started.Get("error"));
		if (state.Length == 0)
		{
			state = Py.Truthy(started.Get("ok")) ? "running" : "error";
		}
		Changed?.Invoke("");
		return PyDict.Of("ok", true, "enabled", true, "runnable", true, "reason", "", "state", state, "error", error);
	}

	public PyDict Stop(string id)
	{
		Management().GuardRemoval(id);
        if (_store.Get(id) == null && Info(id) == null)
		{
			throw new PyException("PluginError", "扩展不存在:" + id);
		}
		try
		{
			Runtime.Stop(id);
		}
		catch (Exception ex)
		{
			AppendLog(id, "[host] 卸载时出错:" + Py.ExcStr(ex));
		}
		_store.Update(id, delegate (PluginRecord r)
		{
			r.Enabled = false;
		});
		lock (_stateLock)
		{
			_running.Remove(id);
			_errors.Remove(id);
		}
		ClearRuntimeUi(id);
		AppendLog(id, "[host] 已停止");
		Changed?.Invoke(id);
		Changed?.Invoke("");
		return PyDict.Of("ok", true, "state", "disabled");
	}

	/// <summary>
	/// 扩展为什么在 Linux 上跑不起来。返回空串表示「能跑」:Node 扩展已经由宿主进程真正执行;
	/// .NET 扩展仍然不行(契约是 net48 + WPF,本进程加载不了)。
	/// </summary>
	public static string NoRuntimeReason(PluginManifest m)
	{
		if (m == null)
		{
			return "扩展清单读不出来。";
		}
		if (m.IsDotnet)
		{
			return "Linux 版暂不支持 .NET 扩展（WPF）:参考版的扩展契约是 net48 的 TipCL 程序集 + WPF 界面类型,本进程既引用不到也加载不了。扩展文件可以安装、保留、卸载,但不会被执行。";
		}
		return "";
	}

	// ───────────────── 安装 / 卸载(文件级,真实现) ─────────────────

	/// <summary>市场安装 / 更新(进度与日志经 log 回调回传,由页面/任务包装成后台任务)。</summary>
	public PluginManifest InstallFromMarket(PyDict entry, IList<string> granted = null, Action<string> log = null)
	{
		PluginManifest m = Installer.InstallFromMarket(entry, granted, log);
        if (_runtime.IsValueCreated && Runtime.Providers.Bound(m.Id)) Runtime.Stop(m.Id);
		_store.Load();
		Changed?.Invoke(m.Id);
		Changed?.Invoke("");
		return m;
	}

	/// <summary>本地安装(zip 或文件夹)或开发链接(dev=true 只记录路径,不复制)。</summary>
	public PluginManifest InstallLocal(string path, bool dev = false, IList<string> granted = null, Action<string> log = null)
	{
		PluginManifest m = dev
			? Installer.LinkDev(path, granted)
			: Installer.InstallPackage(path, "local", "", null, null, granted, log);
        if (_runtime.IsValueCreated && Runtime.Providers.Bound(m.Id)) Runtime.Stop(m.Id);
		_store.Load();
		AppendLog(m.Id, dev ? "[host] 已链接开发文件夹:" + path : "[host] 已本地安装:" + path);
		Changed?.Invoke(m.Id);
		Changed?.Invoke("");
		return m;
	}

	public PyDict Uninstall(string id, bool deleteData)
	{
        Management().GuardRemoval(id);
		try
		{
			Runtime.Stop(id);
		}
		catch (Exception)
		{
		}
		PluginRecord r = Installer.Uninstall(id, deleteData);
        if (deleteData) Management().DeleteHistory(id);
		lock (_stateLock)
		{
			_running.Remove(id);
			_errors.Remove(id);
		}
		ClearRuntimeUi(id);
		_store.Load();
		Changed?.Invoke(id);
		Changed?.Invoke("");
		return PyDict.Of("ok", true, "source", r?.Source ?? "");
	}

	/// <summary>已启用扩展的 UI 贡献汇总(kind 分发表数据源):manifest 静态声明 + 运行时 ui.register。</summary>
	public List<PyDict> UiContributions()
	{
		List<PyDict> list = new List<PyDict>();
		foreach (PluginInstanceInfo info in Discover())
		{
			if (!info.Enabled || info.Manifest == null || !HasUiPermission(info.Manifest))
			{
				continue;
			}
			foreach ((string kind, PyDict spec) one in info.Manifest.UiContributions)
			{
				list.Add(PyDict.Of("plugin", info.Id, "kind", one.kind, "id", Py.Strip(Py.S(one.spec.Get("id"))), "spec", one.spec));
			}
			List<(string kind, PyDict spec)> runtime;
			lock (_uiLock)
			{
				runtime = _uiRuntime.TryGetValue(info.Id, out List<(string kind, PyDict spec)> regs) ? new List<(string kind, PyDict spec)>(regs) : new List<(string kind, PyDict spec)>();
			}
			foreach ((string kind, PyDict spec) one2 in runtime)
			{
				list.Add(PyDict.Of("plugin", info.Id, "kind", one2.kind, "id", Py.Strip(Py.S(one2.spec.Get("id"))), "spec", one2.spec));
			}
		}
		return list;
	}

	/// <summary>
	/// 某个动作槽当前该渲染的按钮（v2 §1.1）：manifest contributes.actions + 运行时
	/// ui.actions.register + 老的 ui.register kind=action，三份合并后按 order 升序。
	/// 只算「已启用且不是 error」的扩展 —— 停用/崩溃后按钮必须消失；manifest 声明还要求 ui 权限。
	/// </summary>
	public List<PyDict> ActionsForSlot(string slot)
	{
		List<PyDict> rows = new List<PyDict>();
		if (!PluginActions.IsKnownSlot(slot))
		{
			return rows;
		}
		HashSet<string> enabled = new HashSet<string>(StringComparer.Ordinal);
		foreach (PluginInstanceInfo info in Discover())
		{
			if (!info.Enabled || info.Manifest == null || info.State == "error")
			{
				continue;
			}
			enabled.Add(info.Id);
			if (!HasUiPermission(info.Manifest))
			{
				continue;
			}
			foreach ((string kind, PyDict spec) one in info.Manifest.UiContributions)
			{
				if (one.kind == "action" && MatchesSlot(one.spec, slot))
				{
					rows.Add(ActionRow(info.Id, one.spec));
				}
			}
			lock (_uiLock)
			{
				if (_uiRuntime.TryGetValue(info.Id, out List<(string kind, PyDict spec)> regs))
				{
					foreach ((string kind, PyDict spec) one2 in regs)
					{
						if (one2.kind == "action" && MatchesSlot(one2.spec, slot))
						{
							rows.Add(ActionRow(info.Id, one2.spec));
						}
					}
				}
			}
		}
		foreach (PluginActionEntry entry in PluginActions.ForSlot(slot))
		{
			if (enabled.Contains(entry.Plugin))
			{
				rows.Add(ActionRow(entry.Plugin, entry.Spec));
			}
		}
		return rows
			.OrderBy((PyDict r) => Py.IntOr(((PyDict)r.Get("spec")).Get("order"), PluginActions.DefaultOrder))
			.ThenBy((PyDict r) => Py.S(r.Get("plugin")), StringComparer.Ordinal)
			.ThenBy((PyDict r) => Py.S(r.Get("id")), StringComparer.Ordinal)
			.ToList();
	}

	/// <summary>
	/// 点了动作槽按钮：把 ui.action 定向发给扩展（不等待扩展返回）。
	/// 走 credentials.updated 同一条定向事件通道 —— 扩展端 ctx.ui.onAction 收 data。
	/// </summary>
	public void DispatchAction(string plugin, string actionId, string slot, PyDict context)
	{
		if (string.IsNullOrEmpty(plugin) || string.IsNullOrEmpty(actionId))
		{
			return;
		}
		Runtime.NotifyAction(plugin, actionId, slot, context);
	}

	private bool HasUiPermission(PluginManifest m)
	{
		var record = _store.Get(m.Id);
        if (record?.Managed == true)
            return record.Enabled && !record.RequiresConsent && m.Permissions.Contains(PluginPermissions.Ui)
                && record.GrantedPermissions.Contains(PluginPermissions.Ui);
        if (m.Permissions.Contains(PluginPermissions.Ui))
		{
			return true;
		}
		return _store.Get(m.Id)?.GrantedPermissions?.Contains(PluginPermissions.Ui) ?? false;
	}

	// PLUGIN-UI-EXT：slot / 老字段 where 归一后比较，visible:false 不渲染（PluginSlots.Matches，WPF 同一份）
	private static bool MatchesSlot(PyDict spec, string slot)
	{
		return PluginSlots.Matches(spec, slot);
	}

	private static PyDict ActionRow(string plugin, PyDict spec)
	{
		return PyDict.Of("plugin", plugin, "kind", "action", "id", Py.Strip(Py.S(spec.Get("id"))), "spec", spec);
	}

	public void AppendLog(string id, string line)
	{
		string path = _dirs.LogFile(id);
		AppendLine(path, line);
	}

	/// <summary>宿主级日志(不属于某个扩展):plugin-logs/_host.log。</summary>
	public void AppendHostLog(string line)
	{
		AppendLine(HostLogFile, line);
	}

	private static void AppendLine(string path, string line)
	{
		lock (LogLock)
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine, new UTF8Encoding(false));
			}
			catch (Exception)
			{
			}
		}
	}

	public string ReadLog(string id, int maxLines = 200)
	{
		try
		{
			string path = _dirs.LogFile(id);
			if (!File.Exists(path))
			{
				return "";
			}
			string[] lines = File.ReadAllLines(path);
			int start = Math.Max(0, lines.Length - maxLines);
			return string.Join(Environment.NewLine, lines.Skip(start));
		}
		catch (Exception)
		{
			return "";
		}
	}

	public string ReadHostLog(int maxLines = 200)
	{
		try
		{
			if (!File.Exists(HostLogFile))
			{
				return "";
			}
			string[] lines = File.ReadAllLines(HostLogFile);
			int start = Math.Max(0, lines.Length - maxLines);
			return string.Join(Environment.NewLine, lines.Skip(start));
		}
		catch (Exception)
		{
			return "";
		}
	}

	public void Dispose()
	{
		if (_runtime.IsValueCreated)
		{
			_runtime.Value.Dispose();
		}
	}
}
