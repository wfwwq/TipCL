// i18n:ignore-file（宿主↔插件的预设协议错误文案；界面文案一律走 Tr）
// AI 预设（插件宿主 API presets.*）：一个预设 = 一段系统提示词 + 可选的工具白/黑名单 + 轮数上限。
//
// 来源是 Windows 版 Core/Plugins/AgentPresets.cs；Linux 侧放在 Ai 命名空间，因为它的影响面在
// AI 子系统（AiData.SystemPrompt / AiAgent 的系统消息与工具表），插件层只是注册入口。
//
// 持久化：$TIPCL_HOME/ai_presets.json（与 ai_chats.json 同一层）。插件重新加载时会再注册一遍，
// 文件里的副本用于「插件没加载时界面仍能看到预设」；注册/反注册都会立刻落盘。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher.Ai;

/// <summary>一个 AI 预设。完整 id：<c>plugin:&lt;插件id&gt;/&lt;预设id&gt;</c>。</summary>
public sealed class AiPreset
{
	public string FullId = "";

	public string Plugin = "";

	public string Id = "";

	public string Name = "";

	public string Description = "";

	public long Order = 100L;

	public string SystemPrompt = "";

	public bool ReplaceSystemPrompt;

	public bool IncludeRuntimeContext = true;

	/// <summary>工具白名单（glob，* 和 ?）。</summary>
	public List<string> ToolInclude = new List<string>();

	/// <summary>工具黑名单（glob），优先于白名单。</summary>
	public List<string> ToolExclude = new List<string>();

	/// <summary>true：还带启动器内置工具（走原有的按需选择）。</summary>
	public bool Builtin = true;

	/// <summary>0 = 不限（硬上限 <see cref="AiPresets.HardMaxRounds"/>）；&lt;0 = 用全局设置。</summary>
	public long MaxRounds = -1L;

	public string View = "";

	/// <summary>注册时的原始字典（保留未知字段，供以后扩展）。</summary>
	public PyDict Raw = new PyDict();

	private static readonly Regex IdRe = new Regex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant);

	public static string MakeFullId(string plugin, string id)
	{
		return "plugin:" + plugin + "/" + id;
	}

	/// <summary>从 manifest / 运行时注册的字典解析；systemPromptFile 相对 <paramref name="pluginDir"/> 读。</summary>
	public static AiPreset FromDict(string plugin, PyDict d, string pluginDir = null)
	{
		if (d == null)
		{
			throw new PluginRpcException("invalid_args", "缺少 preset");
		}
		string id = Py.Strip(Py.S(d.Get("id")));
		if (id.Length == 0)
		{
			throw new PluginRpcException("invalid_args", "预设缺少 id");
		}
		if (!IdRe.IsMatch(id))
		{
			throw new PluginRpcException("invalid_args", "预设 id 只能用字母、数字、点、下划线、短横线（1~64 个字符）：" + id);
		}
		AiPreset p = new AiPreset
		{
			Plugin = plugin ?? "",
			Id = id,
			FullId = MakeFullId(plugin ?? "", id),
			Name = Py.S(d.Get("name")),
			Description = Py.S(d.Get("description")),
			Order = Py.IntOr(d.Get("order"), 100L),
			SystemPrompt = Py.S(d.Get("systemPrompt")),
			ReplaceSystemPrompt = Py.Truthy(d.Get("replaceSystemPrompt")),
			IncludeRuntimeContext = !d.ContainsKey("includeRuntimeContext") || Py.Truthy(d.Get("includeRuntimeContext")),
			View = Py.S(d.Get("view")),
			Raw = d.Copy()
		};
		if (p.Name.Length == 0)
		{
			p.Name = id;
		}
		string file = Py.S(d.Get("systemPromptFile"));
		if (p.SystemPrompt.Length == 0 && file.Length > 0)
		{
			if (pluginDir == null || !PluginManifest.IsSafeRelPath(file))
			{
				throw new PluginRpcException("invalid_args", "systemPromptFile 必须是插件目录里的相对路径：" + file);
			}
			try
			{
				p.SystemPrompt = File.ReadAllText(Path.Combine(pluginDir, file));
			}
			catch (Exception ex)
			{
				throw new PluginRpcException("invalid_args", "读不了 systemPromptFile " + file + "：" + ex.Message);
			}
		}
		if (d.ContainsKey("maxRounds") && d.Get("maxRounds") != null)
		{
			p.MaxRounds = Math.Max(0L, Py.IntOr(d.Get("maxRounds"), 0L));
		}
		object tools = d.Get("tools");
		if (tools is PyDict td)
		{
			p.ToolInclude = Strs(td.Get("include"));
			p.ToolExclude = Strs(td.Get("exclude"));
			p.Builtin = !td.ContainsKey("builtin") || Py.Truthy(td.Get("builtin"));
		}
		else if (tools is List<object>)
		{
			p.ToolInclude = Strs(tools);
			p.Builtin = false;
		}
		return p;

		static List<string> Strs(object o)
		{
			if (o is string s)
			{
				return s.Length > 0 ? new List<string> { s } : new List<string>();
			}
			return Py.ListOr(o).Select(Py.S).Where((string x) => x.Length > 0).ToList();
		}
	}

	/// <summary>给界面（新建对话选预设）用的摘要。</summary>
	public PyDict ToInfo()
	{
		return PyDict.Of("id", FullId, "plugin", Plugin, "name", Name, "description", Description, "order", Order, "view", View);
	}

	/// <summary>落盘用的形状（与注册字典同一套键）。</summary>
	public PyDict ToRaw()
	{
		PyDict tools = PyDict.Of("include", ToolInclude.Cast<object>().ToList(), "exclude", ToolExclude.Cast<object>().ToList(), "builtin", Builtin);
		PyDict raw = PyDict.Of(
			"id", Id,
			"plugin", Plugin,
			"name", Name,
			"description", Description,
			"order", Order,
			"systemPrompt", SystemPrompt,
			"replaceSystemPrompt", ReplaceSystemPrompt,
			"includeRuntimeContext", IncludeRuntimeContext,
			"view", View,
			"tools", tools);
		// -1 = 用全局设置；不落盘，免得重读时被 Math.Max(0, …) 变成 0（0 = 不限步数）
		if (MaxRounds >= 0)
		{
			raw["maxRounds"] = MaxRounds;
		}
		return raw;
	}
}

/// <summary>
/// 预设注册表（内存 + $TIPCL_HOME/ai_presets.json）。纯逻辑，不依赖 Node/界面。
/// </summary>
public static class AiPresets
{
	/// <summary>maxRounds:0 时的硬上限，防失控。</summary>
	public const long HardMaxRounds = 10000L;

	private static readonly object Lock = new object();

	private static readonly Dictionary<string, AiPreset> Presets = new Dictionary<string, AiPreset>(StringComparer.Ordinal);

	private static bool _loaded;

	/// <summary>测试可指向临时文件；空 = 默认位置。</summary>
	public static string StoreFileOverride;

	public static string StoreFile => StoreFileOverride ?? PPath.Join(Utils.ROOT, "ai_presets.json");

	public static void Register(AiPreset p)
	{
		if (p == null || string.IsNullOrEmpty(p.FullId))
		{
			throw new PluginRpcException("invalid_args", "预设缺少 id");
		}
		lock (Lock)
		{
			EnsureLoadedLocked();
			Presets[p.FullId] = p;
			SaveLocked();
		}
	}

	public static bool Unregister(string plugin, string id)
	{
		string full = (id ?? "").StartsWith("plugin:", StringComparison.Ordinal) ? id : AiPreset.MakeFullId(plugin, id);
		lock (Lock)
		{
			EnsureLoadedLocked();
			if (!Presets.TryGetValue(full, out AiPreset? p) || p.Plugin != plugin)
			{
				return false;
			}
			bool removed = Presets.Remove(full);
			if (removed)
			{
				SaveLocked();
			}
			return removed;
		}
	}

	public static void UnregisterPlugin(string plugin)
	{
		if (string.IsNullOrEmpty(plugin))
		{
			return;
		}
		lock (Lock)
		{
			EnsureLoadedLocked();
			List<string> keys = Presets.Where((KeyValuePair<string, AiPreset> kv) => kv.Value.Plugin == plugin).Select((KeyValuePair<string, AiPreset> kv) => kv.Key).ToList();
			if (keys.Count == 0)
			{
				return;
			}
			foreach (string k in keys)
			{
				Presets.Remove(k);
			}
			SaveLocked();
		}
	}

	/// <summary>按完整 id 找；也接受只写预设 id（唯一时）。</summary>
	public static AiPreset Get(string id)
	{
		if (string.IsNullOrEmpty(id))
		{
			return null;
		}
		lock (Lock)
		{
			EnsureLoadedLocked();
			if (Presets.TryGetValue(id, out AiPreset p))
			{
				return p;
			}
			List<AiPreset> hits = Presets.Values.Where((AiPreset x) => x.Id == id).ToList();
			return (hits.Count == 1) ? hits[0] : null;
		}
	}

	/// <summary>插件传短 id（或完整 id）→ 完整 id；找不到抛 invalid_args。</summary>
	public static string ResolveId(string plugin, string preset)
	{
		if (string.IsNullOrEmpty(preset))
		{
			return "";
		}
		AiPreset p = Get(AiPreset.MakeFullId(plugin, preset)) ?? Get(preset);
		if (p == null)
		{
			throw new PluginRpcException("invalid_args", "没有这个预设：" + preset);
		}
		return p.FullId;
	}

	public static List<AiPreset> All()
	{
		lock (Lock)
		{
			EnsureLoadedLocked();
			return Presets.Values.OrderBy((AiPreset p) => p.Order).ThenBy((AiPreset p) => p.Name, StringComparer.Ordinal).ToList();
		}
	}

	/// <summary>清空内存（下一次访问会重新读盘）。测试与「卸载全部插件」用。</summary>
	public static void Reset()
	{
		lock (Lock)
		{
			Presets.Clear();
			_loaded = false;
		}
	}

	private static void EnsureLoadedLocked()
	{
		if (_loaded)
		{
			return;
		}
		_loaded = true;
		try
		{
			if (Utils.ReadJson(StoreFile) is not List<object> rows)
			{
				return;
			}
			foreach (object item in rows)
			{
				if (item is not PyDict d)
				{
					continue;
				}
				string plugin = Py.S(d.Get("plugin"));
				string id = Py.S(d.Get("id"));
				if (plugin.Length == 0 || id.Length == 0)
				{
					continue;
				}
				try
				{
					AiPreset p = AiPreset.FromDict(plugin, d, null);
					Presets[p.FullId] = p;
				}
				catch (Exception)
				{
					// 坏行跳过，不影响其它预设
				}
			}
		}
		catch (Exception)
		{
			// 读不出来就当没有；注册时整份覆盖
		}
	}

	private static void SaveLocked()
	{
		try
		{
			List<object> rows = Presets.Values.OrderBy((AiPreset p) => p.Order).ThenBy((AiPreset p) => p.FullId, StringComparer.Ordinal).Select((AiPreset p) => (object)p.ToRaw()).ToList();
			Utils.WriteJson(StoreFile, rows);
		}
		catch (Exception)
		{
			// 落盘失败不影响本次会话（内存里仍然可用）
		}
	}

	/// <summary>glob（* 任意串，? 单字符），大小写敏感。</summary>
	public static bool GlobMatch(string pattern, string name)
	{
		if (pattern == null || name == null)
		{
			return false;
		}
		string re = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
		return Regex.IsMatch(name, re, RegexOptions.CultureInvariant);
	}

	/// <summary>
	/// 本轮给模型的工具（照 Windows AgentPresets.FilterTools 的口径）：
	///   · 黑名单优先，命中就剔除；
	///   · builtin:true：内置工具全保留；插件工具只保留白名单命中的；
	///   · builtin:false：只保留白名单命中的（插件工具与内置工具一视同仁）。
	/// <paramref name="pluginTools"/> 是插件工具名集合；不传时按「全是内置工具」处理。
	/// </summary>
	public static List<object> FilterTools(AiPreset preset, List<object> schemas, ISet<string>? pluginTools = null)
	{
		if (preset == null || schemas == null)
		{
			return schemas;
		}
		pluginTools ??= new HashSet<string>(PluginTools.All().Select((PluginToolEntry e) => e.Name), StringComparer.Ordinal);
		List<object> r = new List<object>();
		foreach (object s in schemas)
		{
			string name = Tools.SchemaName(s);
			if (name.Length == 0)
			{
				continue;
			}
			if (preset.ToolExclude.Any((string g) => GlobMatch(g, name)))
			{
				continue;
			}
			bool isPlugin = pluginTools != null && pluginTools.Contains(name);
			bool listed = preset.ToolInclude.Any((string g) => GlobMatch(g, name));
			if (preset.Builtin && (!isPlugin || listed))
			{
				r.Add(s);
			}
			else if (!preset.Builtin && listed)
			{
				r.Add(s);
			}
		}
		return r;
	}

	/// <summary>实际最大步数：预设 0 → 硬上限；预设 n → n（不超过硬上限）；无预设 → 设置值（0 时默认 20）。</summary>
	public static long EffectiveMaxRounds(AiPreset preset, long settingsValue)
	{
		if (preset != null && preset.MaxRounds >= 0)
		{
			return (preset.MaxRounds == 0) ? HardMaxRounds : Math.Min(preset.MaxRounds, HardMaxRounds);
		}
		return (settingsValue <= 0) ? 20L : settingsValue;
	}
}
