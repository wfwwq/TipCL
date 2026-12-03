// i18n:ignore-file（插件协议错误文案；界面文案由 App 侧 TaskStore 与 Tr 负责）
//
// tasks.*（契约 §1.2）：插件把自己的长任务登记到启动器任务列表。
//
// 这一层只做协议、权限、任务 id 与「谁的任务」的记账；真正的任务行在 App 的 TaskStore 里，
// 通过 IPluginTaskBackend 接过来。这样 Core 的单测可以只给一个记账后端，不依赖界面。
//
// 几个口径（与契约一致）：
//   · taskId 由宿主发：plugin:<插件id>:<n>，插件不能自己编；
//   · 用户点取消 → App 后端调 CancelFromHost → 向插件发 tasks.cancel 通知（定向，不走订阅过滤）；
//   · 插件卸载/崩溃 → FailPlugin 把它没结束的任务全部标失败，避免任务列表永远转圈。
using System;
using System.Collections.Generic;
using System.Globalization;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// tasks.* 的落点（App 用 TaskStore 实现）。Core 不引用 App，所以任务行只能经这个接口创建/更新。
/// 所有方法都可能从宿主 RPC 线程调用，实现方自行保证线程安全。
/// </summary>
public interface IPluginTaskBackend
{
	/// <summary>新建任务行；<paramref name="title"/> 已经带好插件名前缀。</summary>
	void Start(string plugin, string taskId, string title, string detail, bool indeterminate, long total);

	/// <summary>更新进度：<paramref name="progress"/> 为 0..1，或 <paramref name="done"/> + <paramref name="total"/> 二选一。</summary>
	void Progress(string plugin, string taskId, double? progress, long? done, long? total, string detail);

	/// <summary>任务结束（成功/失败/取消都由插件报）。</summary>
	void Finish(string plugin, string taskId, bool success, string message);

	/// <summary>插件自己调 tasks.cancel：宿主只把任务标成已取消，不杀任何东西。</summary>
	void Cancelled(string plugin, string taskId);

	/// <summary>用户已在任务列表点了取消，等插件收尾；界面显示「取消中」。</summary>
	void CancelPending(string plugin, string taskId);
}

/// <summary>tasks.* 的协议层：校验、任务 id、活动任务表与定向通知。</summary>
public sealed class PluginTasks
{
	private sealed class Entry
	{
		public string Plugin = "";
	}

	private readonly IPluginHostApiHost _host;

	private readonly object _gate = new object();

	/// <summary>还没结束的任务（taskId → 归属插件）。</summary>
	private readonly Dictionary<string, Entry> _active = new Dictionary<string, Entry>(StringComparer.Ordinal);

	/// <summary>每个插件自己的序号：taskId 里的 n 从 1 开始，插件重启也继续往下发，避免同一 id 指向两个任务。</summary>
	private readonly Dictionary<string, int> _seq = new Dictionary<string, int>(StringComparer.Ordinal);

	public PluginTasks(IPluginHostApiHost host)
	{
		_host = host ?? throw new ArgumentNullException(nameof(host));
	}

	/// <summary>任务列表承载；没接（Core 单测/无界面宿主）时 tasks.* 回 unsupported。</summary>
	public IPluginTaskBackend Backend { get; set; }

	/// <summary>当前还没结束的任务数（诊断/用例）。</summary>
	public int ActiveCount
	{
		get
		{
			lock (_gate)
			{
				return _active.Count;
			}
		}
	}

	public PyDict Start(PluginManifest m, PyDict prm)
	{
		IPluginTaskBackend backend = RequireBackend();
		string title = Py.Strip(Py.S(prm.Get("title")));
		if (title.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 title");
		}
		string detail = Py.S(prm.Get("detail"));
		long total = NumericLong(prm, "total", 0L, allowZero: true, "total");
		bool indeterminate = true;
		if (prm.ContainsKey("indeterminate") && prm.Get("indeterminate") != null)
		{
			indeterminate = Py.Truthy(prm.Get("indeterminate"));
		}
		else
		{
			// 没显式说「不确定」但给了总数：任务本来就有分母，默认走确定进度。
			indeterminate = total <= 0;
		}
		string display = string.IsNullOrWhiteSpace(m.Name) ? m.Id : m.Name.Trim();
		string id = NextId(m.Id);
		Entry entry = new Entry { Plugin = m.Id };
		lock (_gate)
		{
			_active[id] = entry;
		}
		try
		{
			backend.Start(m.Id, id, display + " · " + title, detail, indeterminate, total);
		}
		catch (Exception)
		{
			// 任务行没建起来就不要留下一个永远收不到进度的活动任务。
			lock (_gate)
			{
				_active.Remove(id);
			}
			throw;
		}
		return PyDict.Of("taskId", id);
	}

	public void Progress(string plugin, PyDict prm)
	{
		IPluginTaskBackend backend = RequireBackend();
		string taskId = RequireTaskId(prm);
		RequireOwned(plugin, taskId);
		string detail = Py.S(prm.Get("detail"));

		bool hasProgress = prm.ContainsKey("progress") && prm.Get("progress") != null;
		bool hasDone = prm.ContainsKey("done") && prm.Get("done") != null;
		bool hasTotal = prm.ContainsKey("total") && prm.Get("total") != null;
		if (hasProgress && (hasDone || hasTotal))
		{
			throw new PluginRpcException("invalid_args", "progress 与 done/total 只能给一种");
		}
		double? progress = null;
		long? done = null;
		long? total = null;
		if (hasProgress)
		{
			double value = NumericDouble(prm, "progress", "progress");
			if (value < 0.0 || value > 1.0)
			{
				throw new PluginRpcException("invalid_args", "progress 必须在 0..1 之间");
			}
			progress = value;
		}
		else if (hasDone || hasTotal)
		{
			if (!hasDone || !hasTotal)
			{
				throw new PluginRpcException("invalid_args", "done 与 total 必须一起给");
			}
			done = NumericLong(prm, "done", 0L, allowZero: true, "done");
			total = NumericLong(prm, "total", 0L, allowZero: false, "total");
			if (done.Value > total.Value)
			{
				throw new PluginRpcException("invalid_args", "done 不能大于 total");
			}
		}
		if (!hasProgress && !hasDone && detail.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少进度（progress 或 done/total）");
		}
		backend.Progress(plugin, taskId, progress, done, total, detail);
	}

	public void Finish(string plugin, PyDict prm)
	{
		IPluginTaskBackend backend = RequireBackend();
		string taskId = RequireTaskId(prm);
		RequireOwned(plugin, taskId);
		if (!prm.ContainsKey("success") || prm.Get("success") is not bool success)
		{
			throw new PluginRpcException("invalid_args", "缺少 success（布尔值）");
		}
		string message = Py.S(prm.Get("message"));
		lock (_gate)
		{
			_active.Remove(taskId);
		}
		backend.Finish(plugin, taskId, success, message);
	}

	public void Cancel(string plugin, PyDict prm)
	{
		IPluginTaskBackend backend = RequireBackend();
		string taskId = RequireTaskId(prm);
		RequireOwned(plugin, taskId);
		lock (_gate)
		{
			_active.Remove(taskId);
		}
		backend.Cancelled(plugin, taskId);
	}

	/// <summary>
	/// 用户在任务列表点了取消：给插件发定向通知，任务仍留在活动表里——插件收到后应该尽快停，
	/// 再自己调 tasks.finish 收尾（契约 §1.2）。插件不在跑就没有人收尾，直接标失败。
	/// </summary>
	public bool CancelFromHost(string plugin, string taskId)
	{
		bool owned;
		lock (_gate)
		{
			owned = taskId != null && _active.TryGetValue(taskId, out Entry e) && e.Plugin == plugin;
		}
		if (!owned)
		{
			return false;
		}
		if (!_host.IsRunning(plugin))
		{
			FailPlugin(plugin, I18nCore.Tr("插件已退出"));
			return true;
		}
		try
		{
			Backend?.CancelPending(plugin, taskId);
		}
		catch (Exception)
		{
			// 界面状态更新失败不影响通知：插件收不到取消才是真的坏事。
		}
		_host.EmitToPlugins("tasks.cancel", PyDict.Of("taskId", taskId), new List<string> { plugin });
		return true;
	}

	/// <summary>插件卸载/崩溃：它没结束的任务全部标失败（失败文案通常是「插件已退出」）。</summary>
	public void FailPlugin(string plugin, string message)
	{
		List<string> ids = new List<string>();
		lock (_gate)
		{
			foreach (KeyValuePair<string, Entry> kv in _active)
			{
				if (kv.Value.Plugin == plugin)
				{
					ids.Add(kv.Key);
				}
			}
			foreach (string id in ids)
			{
				_active.Remove(id);
			}
		}
		IPluginTaskBackend backend = Backend;
		if (backend == null)
		{
			return;
		}
		foreach (string id in ids)
		{
			try
			{
				backend.Finish(plugin, id, false, message);
			}
			catch (Exception)
			{
				// 一个任务行更新失败不能挡住别的任务收尾。
			}
		}
	}

	/// <summary>属于这个插件的活动任务 id 快照（诊断/用例）。</summary>
	public List<string> ActiveIds(string plugin)
	{
		lock (_gate)
		{
			List<string> list = new List<string>();
			foreach (KeyValuePair<string, Entry> kv in _active)
			{
				if (kv.Value.Plugin == plugin)
				{
					list.Add(kv.Key);
				}
			}
			list.Sort(StringComparer.Ordinal);
			return list;
		}
	}

	private IPluginTaskBackend RequireBackend()
	{
		return Backend ?? throw new PluginRpcException("unsupported", "Linux 版没有接上任务列表，tasks.* 暂不可用");
	}

	private static string RequireTaskId(PyDict prm)
	{
		string taskId = Py.Strip(Py.S(prm.Get("taskId")));
		if (taskId.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "缺少 taskId");
		}
		return taskId;
	}

	private void RequireOwned(string plugin, string taskId)
	{
		lock (_gate)
		{
			if (_active.TryGetValue(taskId, out Entry entry) && entry.Plugin == plugin)
			{
				return;
			}
		}
		throw new PluginRpcException("invalid_args", "任务不存在或不属于本插件：" + taskId);
	}

	private string NextId(string plugin)
	{
		lock (_gate)
		{
			int n = _seq.TryGetValue(plugin, out int previous) ? previous + 1 : 1;
			_seq[plugin] = n;
			return "plugin:" + plugin + ":" + n.ToString(CultureInfo.InvariantCulture);
		}
	}

	/// <summary>读一个数字参数；缺省用 fallback，给了但不是数字/越界就 invalid_args。</summary>
	private static long NumericLong(PyDict prm, string key, long fallback, bool allowZero, string label)
	{
		object raw = prm.Get(key);
		if (raw == null)
		{
			return fallback;
		}
		if (!Py.IsNum(raw))
		{
			throw new PluginRpcException("invalid_args", label + " 必须是数字");
		}
		double value = Py.FloatOr(raw, -1.0);
		if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0 || (!allowZero && value <= 0.0))
		{
			throw new PluginRpcException("invalid_args", label + " 必须" + (allowZero ? "不小于 0" : "大于 0"));
		}
		return (long)Math.Truncate(value);
	}

	private static double NumericDouble(PyDict prm, string key, string label)
	{
		object raw = prm.Get(key);
		if (raw == null || !Py.IsNum(raw))
		{
			throw new PluginRpcException("invalid_args", label + " 必须是数字");
		}
		double value = Py.FloatOr(raw, double.NaN);
		if (double.IsNaN(value) || double.IsInfinity(value))
		{
			throw new PluginRpcException("invalid_args", label + " 必须是有限数字");
		}
		return value;
	}
}
