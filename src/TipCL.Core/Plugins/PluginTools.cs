// i18n:ignore-file（回给模型/插件的工具文案与错误，不是界面文案）
// 插件注册给 AI 的工具（DESIGN §4 tools.register / tools.unregister）。
//
// 只做三件事，别的都不在这里：
//   1. 名字 / 参数归一化 + 冲突检查（内置工具与别的插件都不能被覆盖）；
//   2. 把工具表并进 AI 的工具选择（Tools.SelectToolSchemas 读 Schemas()）；
//   3. 执行：把一次调用转成宿主进程的 tool.execute 请求，取消时发 tool.cancel。
//
// 与 Windows 版 PluginTools.cs 的差异（Linux 版如实记录）：
//   · 插件没声明 sideEffect 时按「写操作」处理（Windows 按方案 A 直接放行）。Linux 默认档位是
//     「每次确认」，未声明的插件工具不该悄悄绕过确认；显式声明 none/read/network 才是只读。
//   · 图片结果只回文字说明（附件回读要视觉输入，Linux 侧还没有这条链路），不假装能看图。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Core.Plugins;

/// <summary>插件注册给 AI 的一个工具。</summary>
public sealed class PluginToolEntry
{
	public string Plugin;

	public string Name;

	public string Description = "";

	/// <summary>JSON Schema（type:object）。</summary>
	public PyDict Parameters = PyDict.Of("type", "object", "properties", new PyDict());

	/// <summary>执行超时；0 = 不限（默认 30 分钟，对齐 Windows 版）。</summary>
	public long TimeoutMs = PluginTools.DefaultTimeoutMs;

	public string Label = "";

	/// <summary>未声明时为 null（按写操作处理）。</summary>
	public string SideEffect;

	public List<string> AffectedPaths = new List<string>();

	/// <summary>执行体：{plugin,name,callId,chatId,args,messageText} → content 载荷；取消时 token 触发。</summary>
	public Func<PyDict, CancellationToken, object> Executor;

	/// <summary>工具表里的元信息：没声明副作用的按 write_local / medium 处理。</summary>
	public ToolMetaInfo Meta()
	{
		string effect = string.IsNullOrEmpty(SideEffect) ? "write_local" : SideEffect;
		bool ro = effect == "none" || effect == "read" || effect == "network";
		string risk = effect == "delete" ? "high" : (effect == "write_local" ? "medium" : "low");
		return new ToolMetaInfo(Name, ro, effect, risk, false);
	}

	public PyDict Schema()
	{
		return PyDict.Of("type", "function", "function",
			PyDict.Of("name", Name, "description", Description, "parameters", Parameters));
	}
}

/// <summary>插件工具的执行结果（文字给模型；图片只留说明）。</summary>
public sealed class PluginToolOutput
{
	public string Text = "";

	public bool IsError;

	/// <summary>IsError 时的错误码（plugin_error / timeout / cancelled），由 ToolRunner 写进结果载荷。</summary>
	public string Code = "plugin_error";
}

/// <summary>插件工具注册表。</summary>
public static class PluginTools
{
	public const long DefaultTimeoutMs = 30L * 60L * 1000L;

	public const long MaxTimeoutMs = 24L * 60L * 60L * 1000L;

	/// <summary>与内置 <see cref="ToolMeta"/> 同一套词汇。</summary>
	public static readonly string[] SideEffects = { "none", "read", "network", "write_local", "delete", "launch" };

	private static readonly object Lock = new object();

	private static readonly Dictionary<string, PluginToolEntry> Entries = new Dictionary<string, PluginToolEntry>(StringComparer.Ordinal);

	/// <summary>内置工具名（不许插件覆盖）。测试可替换。</summary>
	public static Func<HashSet<string>> BuiltinNames = delegate
	{
		try
		{
			return new HashSet<string>(Tools.Names(), StringComparer.Ordinal);
		}
		catch (Exception)
		{
			return new HashSet<string>(StringComparer.Ordinal);
		}
	};

	/// <summary>被占用时返回占用者；空 = 没被占。</summary>
	public static string Taken(string name, string byPlugin)
	{
		if (string.IsNullOrEmpty(name))
		{
			return null;
		}
		if (OptionalTools.Owner(name).Length != 0 || name.StartsWith("mcp_", StringComparison.Ordinal) || BuiltinNames().Contains(name))
		{
			return "builtin";
		}
		lock (Lock)
		{
			if (Entries.TryGetValue(name, out PluginToolEntry old) && old.Plugin != byPlugin)
			{
				return old.Plugin;
			}
		}
		return null;
	}

	public static bool IsValidName(string name)
	{
		return !string.IsNullOrEmpty(name) && name.Length <= 64 && Regex.IsMatch(name, "^[A-Za-z0-9_\\-]+$");
	}

	/// <summary>注册（同插件重名 = 覆盖；跨插件重名 = conflict）。</summary>
	public static void Register(PluginToolEntry e)
	{
		if (e == null || !IsValidName(e.Name))
		{
			throw new PluginRpcException("invalid_args", "工具名只能用字母、数字、_ 和 -（最多 64 位）：" + (e?.Name ?? ""));
		}
		string taken = Taken(e.Name, e.Plugin);
		if (taken == "builtin")
		{
			throw new PluginRpcException("conflict", "工具名和 TipCL 内置工具冲突：" + e.Name);
		}
		if (taken != null)
		{
			throw new PluginRpcException("conflict", "工具名已被插件 " + taken + " 占用：" + e.Name);
		}
		lock (Lock)
		{
			Entries[e.Name] = e;
		}
	}

	public static bool Unregister(string plugin, string name)
	{
		lock (Lock)
		{
			if (Entries.TryGetValue(name ?? "", out PluginToolEntry e) && e.Plugin == plugin)
			{
				Entries.Remove(name);
				return true;
			}
		}
		return false;
	}

	public static void UnregisterPlugin(string plugin)
	{
		lock (Lock)
		{
			foreach (string key in Entries.Where(kv => kv.Value.Plugin == plugin).Select(kv => kv.Key).ToList())
			{
				Entries.Remove(key);
			}
		}
	}

	public static PluginToolEntry Get(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return null;
		}
		lock (Lock)
		{
			return Entries.TryGetValue(name, out PluginToolEntry e) ? e : null;
		}
	}

	public static bool IsPluginTool(string name)
	{
		return Get(name) != null;
	}

	public static List<PluginToolEntry> All()
	{
		lock (Lock)
		{
			return Entries.Values.OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
		}
	}

	public static List<object> Schemas()
	{
		return All().Select(e => (object)e.Schema()).ToList();
	}

	public static void Clear()
	{
		lock (Lock)
		{
			Entries.Clear();
		}
	}

	/// <summary>归一化 sideEffect：null/空 = 没声明；非法值直接报错（拼错不能静默降级）。</summary>
	public static string NormalizeSideEffect(object raw)
	{
		string text = Py.Strip(Py.S(raw));
		if (text.Length == 0)
		{
			return null;
		}
		if (Array.IndexOf(SideEffects, text) < 0)
		{
			throw new PluginRpcException("invalid_args", "sideEffect 只能是 " + string.Join(" | ", SideEffects) + "，收到：" + text);
		}
		return text;
	}

	public static List<string> NormalizeAffectedPaths(object raw)
	{
		List<string> list = new List<string>();
		foreach (object item in Py.ListOr(raw))
		{
			string text = Py.Strip(Py.S(item));
			if (text.Length > 0 && !list.Contains(text))
			{
				list.Add(text);
			}
		}
		return list;
	}

	/// <summary>超时毫秒：缺省用默认值，负数归零（0 = 不限），上限 24 小时。</summary>
	public static long NormalizeTimeout(object raw)
	{
		if (raw == null)
		{
			return DefaultTimeoutMs;
		}
		long ms = Py.IntOr(raw, DefaultTimeoutMs);
		if (ms <= 0)
		{
			return 0;
		}
		return Math.Min(ms, MaxTimeoutMs);
	}

	/// <summary>
	/// 参数写法兼容：JSON Schema 原样用；DSH 风格 <c>{k:{type, required, description}}</c> 转成 JSON Schema
	/// （照 Windows 版 PluginTools.NormalizeParameters）。
	/// </summary>
	public static PyDict NormalizeParameters(object raw)
	{
		if (raw is not PyDict p || p.Count == 0)
		{
			return PyDict.Of("type", "object", "properties", new PyDict());
		}
		if (Py.Eq(p.Get("type"), "object") || p.ContainsKey("properties"))
		{
			PyDict r = p.Copy();
			if (!r.ContainsKey("type"))
			{
				r["type"] = "object";
			}
			if (r.Get("properties") is not PyDict)
			{
				r["properties"] = new PyDict();
			}
			return r;
		}
		PyDict props = new PyDict();
		List<object> required = new List<object>();
		foreach (KeyValuePair<string, object> kv in p)
		{
			PyDict f = kv.Value is PyDict d ? d.Copy() : PyDict.Of("type", "string");
			if (Py.Truthy(f.Pop("required")))
			{
				required.Add(kv.Key);
			}
			f.Pop("optional");
			props[kv.Key] = f;
		}
		PyDict schema = PyDict.Of("type", "object", "properties", props);
		if (required.Count > 0)
		{
			schema["required"] = required;
		}
		return schema;
	}

	/// <summary>
	/// 执行一次插件工具。阻塞到完成 / 超时 / 取消；取消时抛 <see cref="OperationCanceledException"/>。
	/// </summary>
	public static PluginToolOutput Execute(PluginToolEntry e, string chatId, string callId, PyDict args, string messageText, CancellationToken ct)
	{
		if (e?.Executor == null)
		{
			return Error(e?.Name ?? "", "插件没有提供执行体");
		}
		PyDict prm = PyDict.Of(
			"plugin", e.Plugin,
			"name", e.Name,
			"callId", callId ?? "",
			"chatId", chatId ?? "",
			"args", args ?? new PyDict(),
			"messageText", messageText ?? "");
		using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
		Task<object> task = Task.Run(() => e.Executor(prm, cts.Token), CancellationToken.None);
		double deadline = e.TimeoutMs > 0 ? Py.Monotonic() + e.TimeoutMs / 1000.0 : double.MaxValue;
		while (true)
		{
			bool done;
			try
			{
				done = task.Wait(150);
			}
			catch (AggregateException)
			{
				// 执行体自己抛了（含取消引发的 OperationCanceledException）：下面 GetResult 会如实重抛
				done = true;
			}
			if (done)
			{
				break;
			}
			if (ct.IsCancellationRequested)
			{
				cts.Cancel();
				throw new OperationCanceledException(ct);
			}
			if (Py.Monotonic() > deadline)
			{
				cts.Cancel();
				return Error(e.Name, "插件工具执行超时（" + e.TimeoutMs / 1000 + " 秒）", "timeout");
			}
		}
		object result;
		try
		{
			result = task.GetAwaiter().GetResult();
		}
		catch (OperationCanceledException)
		{
			if (ct.IsCancellationRequested)
			{
				throw;
			}
			return Error(e.Name, "插件工具被取消", "cancelled");
		}
		catch (Exception ex)
		{
			return Error(e.Name, ex is PluginRpcException pre ? pre.Message : Py.ExcStr(ex));
		}
		return ToOutput(result, e.Name);
	}

	private static PluginToolOutput Error(string name, string message, string code = "plugin_error")
	{
		return new PluginToolOutput
		{
			IsError = true,
			Code = code,
			Text = message,
		};
	}

	/// <summary>把插件返回的 {content:[{type,text|image}], isError} 摊平成回给模型的文字。</summary>
	public static PluginToolOutput ToOutput(object result, string name = "")
	{
		PluginToolOutput o = new PluginToolOutput();
		List<object> content;
		if (result is PyDict d && d.Get("content") is List<object> c)
		{
			content = c;
			o.IsError = Py.Truthy(d.Get("isError"));
		}
		else if (result is List<object> l)
		{
			content = l;
		}
		else if (result is string s)
		{
			content = Py.L(PyDict.Of("type", "text", "text", s));
		}
		else
		{
			content = Py.L(PyDict.Of("type", "text", "text", result == null ? "" : PyJson.Dumps(result, null, ensureAscii: false)));
		}
		StringBuilder sb = new StringBuilder();
		foreach (object part in content)
		{
			if (part is string ps)
			{
				Append(ps);
				continue;
			}
			if (part is not PyDict pd)
			{
				continue;
			}
			string type = Py.S(pd.Get("type"));
			if (type == "text")
			{
				Append(Py.S(pd.Get("text")));
			}
			else if (type == "image")
			{
				// 附件回读（视觉输入）Linux 侧还没接：如实说明，不假装模型看到了图。
				Append(("[图片：插件返回了一张图片，Linux 版暂不支持把图片作为视觉输入，未附上]"));
			}
			else
			{
				Append(PyJson.Dumps(pd, null, ensureAscii: false));
			}
		}
		o.Text = sb.ToString().Trim();
		if (o.Text.Length == 0 && o.IsError)
		{
			o.Text = "插件工具没有返回内容（" + name + "）";
		}
		return o;

		void Append(string t)
		{
			if (string.IsNullOrEmpty(t))
			{
				return;
			}
			if (sb.Length > 0)
			{
				sb.Append('\n');
			}
			sb.Append(t);
		}
	}
}
