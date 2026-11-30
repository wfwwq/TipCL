// i18n:ignore-file（写进插件日志页的钩子诊断文案）
// 插件钩子（DESIGN §4 钩子表）：launch.before / launch.after / game.exit / ai.tool.before /
// ai.tool.after / ai.turn.before。按 priority 从大到小依次调用；每个插件 10 秒超时（超时或出错
// 视为「不改」）。处理函数返回修改后的 PyDict，返回 null 表示不改。
//
// 与 Windows 版 PluginHooks.cs 的差异只有一处：失败不再只走一个 OnError 回调，而是
// <see cref="OnFailure"/>（plugin, hook, message, data）—— 宿主用它落日志并广播 hook.failed 主题。
// 钩子抛错 / 超时都只影响钩子自己：调用方（启动链）永远拿得到一份可用的数据。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TipCL.Core.Plugins;

public static class PluginHooks
{
	public static readonly string[] Known =
	{
		"launch.before", "launch.after", "game.exit",
		"ai.tool.before", "ai.tool.after", "ai.turn.before",
	};

	/// <summary>单个插件的钩子超时（对齐 Windows 版）。</summary>
	public static TimeSpan Timeout = TimeSpan.FromSeconds(10.0);

	private sealed class Entry
	{
		public string Plugin;
		public string Hook;
		public long Priority;
		public long Order;
		public Func<PyDict, CancellationToken, object> Handler;
	}

	private static readonly object Lock = new object();

	private static readonly List<Entry> Entries = new List<Entry>();

	private static long _order;

	/// <summary>钩子出错 / 超时：(plugin, hook, 文案, 当时的数据)。</summary>
	public static Action<string, string, string, PyDict> OnFailure;

	public static bool IsKnown(string hook)
	{
		return Array.IndexOf(Known, hook) >= 0;
	}

	/// <summary>AI 执行链上的钩子（launch.* / game.exit 之外的全部）。</summary>
	public static bool IsAiHook(string hook)
	{
		return hook != null && hook.StartsWith("ai.", StringComparison.Ordinal);
	}

	/// <summary>钩子所需权限：ai.tool.* 要 ai.tools；ai.turn.before 要 ai.sessions；其余（启动链）要 launcher。</summary>
	public static string PermissionFor(string hook)
	{
		if (hook != null && hook.StartsWith("ai.tool.", StringComparison.Ordinal))
		{
			return PluginPermissions.AiTools;
		}
		if (hook == "ai.turn.before")
		{
			return PluginPermissions.AiSessions;
		}
		return PluginPermissions.Launcher;
	}

	public static void Register(string plugin, string hook, long priority, Func<PyDict, CancellationToken, object> handler)
	{
		if (!IsKnown(hook))
		{
			throw new PluginRpcException("invalid_args", "未知钩子：" + hook);
		}
		if (handler == null)
		{
			throw new PluginRpcException("invalid_args", "缺少 handler");
		}
		lock (Lock)
		{
			Entries.RemoveAll(e => e.Plugin == plugin && e.Hook == hook);
			Entries.Add(new Entry { Plugin = plugin, Hook = hook, Priority = priority, Order = ++_order, Handler = handler });
		}
	}

	public static void Unregister(string plugin, string hook)
	{
		lock (Lock)
		{
			Entries.RemoveAll(e => e.Plugin == plugin && e.Hook == hook);
		}
	}

	public static void UnregisterPlugin(string plugin)
	{
		lock (Lock)
		{
			Entries.RemoveAll(e => e.Plugin == plugin);
		}
	}

	public static bool Any(string hook)
	{
		lock (Lock)
		{
			return Entries.Any(e => e.Hook == hook);
		}
	}

	/// <summary>某一个插件注册了哪些钩子（plugin.info 用）。</summary>
	public static List<string> HooksOf(string plugin)
	{
		lock (Lock)
		{
			return Entries.Where(e => e.Plugin == plugin).Select(e => e.Hook).Distinct(StringComparer.Ordinal)
				.OrderBy(x => x, StringComparer.Ordinal).ToList();
		}
	}

	public static void Clear()
	{
		lock (Lock)
		{
			Entries.Clear();
		}
	}

	/// <summary>
	/// 依次调用，返回最终数据（总是一个新副本）。<paramref name="stop"/> 返回 true 时提前结束。
	/// 钩子抛错 / 超时 / 返回非字典：都按「不改」继续下一个，并触发 <see cref="OnFailure"/>。
	/// </summary>
	public static PyDict Invoke(string hook, PyDict data, Func<PyDict, bool> stop = null)
	{
		List<Entry> list;
		lock (Lock)
		{
			list = Entries.Where(e => e.Hook == hook)
				.OrderByDescending(e => e.Priority).ThenBy(e => e.Order).ToList();
		}
		PyDict cur = (PyDict)Py.DeepCopy(data ?? new PyDict());
		foreach (Entry e in list)
		{
			object r = null;
			using (CancellationTokenSource cts = new CancellationTokenSource())
			{
				try
				{
					Task<object> t = Task.Run(() => e.Handler((PyDict)Py.DeepCopy(cur), cts.Token));
					if (!t.Wait(Timeout))
					{
						cts.Cancel();
						Fail(e, hook, "钩子 " + hook + " 超时（" + (long)Timeout.TotalSeconds + " 秒），视为不改", cur);
						continue;
					}
					r = t.Result;
				}
				catch (Exception ex)
				{
					Exception inner = ex is AggregateException ae && ae.InnerException != null ? ae.InnerException : ex;
					Fail(e, hook, "钩子 " + hook + " 出错：" + (inner is PluginRpcException pre ? pre.Message : Py.ExcStr(inner)), cur);
					continue;
				}
			}
			if (r is PyDict nd)
			{
				cur = nd;
				if (stop != null && stop(cur))
				{
					break;
				}
			}
		}
		return cur;
	}

	/// <summary>不关心返回值的钩子（launch.after / game.exit）：后台跑，不阻塞调用方。</summary>
	public static void Fire(string hook, PyDict data)
	{
		if (!Any(hook))
		{
			return;
		}
		ThreadPool.QueueUserWorkItem(delegate
		{
			try
			{
				Invoke(hook, data);
			}
			catch (Exception)
			{
			}
		});
	}

	/// <summary>外部（Node 宿主）报上来的失败：与超时/异常走同一条路（日志 + hook.failed 广播）。</summary>
	public static void ReportFailure(string plugin, string hook, string message, PyDict data)
	{
		if (string.IsNullOrEmpty(plugin))
		{
			return;
		}
		try
		{
			OnFailure?.Invoke(plugin, hook ?? "", "钩子 " + hook + " 出错：" + (message ?? ""), data ?? new PyDict());
		}
		catch (Exception)
		{
		}
	}

	private static void Fail(Entry e, string hook, string message, PyDict data)
	{
		try
		{
			OnFailure?.Invoke(e.Plugin, hook, message, data);
		}
		catch (Exception)
		{
		}
	}
}
