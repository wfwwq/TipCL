// 扩展界面扩展（PLUGIN-UI-EXT，2026-12-04）：按钮挂载点（slot）+ 设置 schema。
// i18n:ignore-file —— 本文件的中文都是回给扩展开发者的 schema 错误（PluginSchemaException），与 PluginManifest 校验错误同口径，不进词表。
//
// 这一份是**纯逻辑**（不碰 WPF / Avalonia），windos/src/TipCL/Core/Plugins/PluginUiExt.cs 与
// src/TipCL.Core/Plugins/PluginUiExt.cs 两边内容保持一致（改一边就同步另一边），两套单测各钉一遍。
//
// · PluginSlots：宿主开放的按钮挂载点清单、老写法（where=launch/instance）到新 slot 名的归一。
// · PluginSettingsSchema：ctx.settings.section()/page() 声明的字段校验、值规整、默认值合并。
// · PluginSettingsMenu：扩展卡片「⋯」菜单里的「扩展设置」什么时候出现。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TipCL.Core.Plugins;

/// <summary>按钮挂载点（slot）。界面每处只放一个轻量宿主控件（PluginSlotHost），按 slot 名取按钮。</summary>
public static class PluginSlots
{
	/// <summary>标题栏（AI 按钮附近）。context：{}</summary>
	public const string TitleBar = "titlebar";

	/// <summary>启动页启动按钮旁。context：{instance, version}</summary>
	public const string LaunchActions = "launch.actions";

	/// <summary>实例库页顶部工具栏。context：{}</summary>
	public const string LibraryToolbar = "library.toolbar";

	/// <summary>实例库每张实例卡片。context：{instance}</summary>
	public const string LibraryCard = "library.card";

	/// <summary>实例详情 / 版本管理工具栏（老写法 where=instance）。context：{instance, version, gameDir}</summary>
	public const string InstanceToolbar = "instance.toolbar";

	/// <summary>下载页工具栏。context：{tab}</summary>
	public const string DownloadToolbar = "download.toolbar";

	/// <summary>扩展页工具栏。context：{tab}</summary>
	public const string PluginsToolbar = "plugins.toolbar";

	/// <summary>设置页顶部。context：{section}</summary>
	public const string SettingsToolbar = "settings.toolbar";

	/// <summary>存档管理工具栏。context：{instance, version, gameDir}</summary>
	public const string SavesToolbar = "saves.toolbar";

	/// <summary>存档管理的每个世界行（v2 §1.1 已有）。context：{instance, version, gameDir, world, worldDir}</summary>
	public const string SavesWorldRow = "saves.world.row";

	/// <summary>AI 输入框旁（老写法 ai.input）。context：{chatId}</summary>
	public const string AiInput = "ai.input";

	/// <summary>实例卡片右键菜单。context：{instance}</summary>
	public const string MenuLibraryCard = "menu.library.card";

	/// <summary>扩展页已安装卡片的「⋯」菜单。context：{plugin}</summary>
	public const string MenuPluginsCard = "menu.plugins.card";

	/// <summary>存档世界行右键菜单。context：同 saves.world.row</summary>
	public const string MenuWorld = "menu.world";

	/// <summary>托盘菜单（老写法，Windows 版）。</summary>
	public const string Tray = "tray";

	/// <summary>只给布局编辑器用：注册到这里的按钮不出现在任何固定位置，只能被用户拖进自定义布局。</summary>
	public const string LayoutOnly = "layout";

	/// <summary>没写 order 时的排序值（契约缺省）。</summary>
	public const long DefaultOrder = 100;

	/// <summary>宿主开放的全部 slot（文档 docs/plugins/扩展界面API.md 的表与此一致）。</summary>
	public static readonly string[] Known =
	{
		TitleBar, LaunchActions, LibraryToolbar, LibraryCard, InstanceToolbar, DownloadToolbar, PluginsToolbar,
		SettingsToolbar, SavesToolbar, SavesWorldRow, AiInput, MenuLibraryCard, MenuPluginsCard, MenuWorld, Tray, LayoutOnly,
	};

	/// <summary>菜单类 slot：宿主渲染成 MenuItem 而不是按钮。</summary>
	public static bool IsMenu(string slot)
	{
		string s = Normalize(slot);
		return s.StartsWith("menu.", StringComparison.Ordinal) || s == Tray;
	}

	/// <summary>
	/// 校验并规整一个按钮 spec（ui.actions.register / ui.button / manifest contributes.actions / 老的 ui.register kind=action）。
	/// 必填 id 与 slot（或老字段 where）；slot 必须在 <see cref="Known"/> 里。输出同时写 slot 和 where（老界面读 where），
	/// label 缺省回落 id，order 缺省 100，icon / tooltip / badge 规整成字符串，enabled / visible 缺省 true。
	/// </summary>
	public static PyDict NormalizeButton(PyDict spec)
	{
		if (spec == null)
		{
			throw new PluginSchemaException("缺少按钮 spec");
		}
		string id = Py.S(spec.Get("id")).Trim();
		if (id.Length == 0)
		{
			throw new PluginSchemaException("按钮缺少 id");
		}
		string raw = Py.S(spec.Get("slot")).Trim();
		if (raw.Length == 0)
		{
			raw = Py.S(spec.Get("where")).Trim();
		}
		if (raw.Length == 0)
		{
			throw new PluginSchemaException("按钮缺少 slot");
		}
		string slot = Normalize(raw);
		if (!IsKnown(slot))
		{
			throw new PluginSchemaException("未知挂载点：" + raw + "（可用：" + string.Join(" / ", Known) + "）");
		}
		PyDict d = spec.Copy();
		d["id"] = id;
		d["slot"] = slot;
		d["where"] = slot;
		if (Py.S(spec.Get("label")).Length == 0)
		{
			d["label"] = id;
		}
		d["order"] = Py.IntOr(spec.Get("order"), DefaultOrder);
		foreach (string k in new[] { "icon", "tooltip", "badge" })
		{
			d[k] = Py.S(spec.Get(k));
		}
		d["enabled"] = !(spec.Get("enabled") is bool en) || en;
		d["visible"] = !(spec.Get("visible") is bool vi) || vi;
		d.Remove("onClick");
		return d;
	}

	/// <summary>布局编辑器引用扩展按钮用的组件设置值：<c>&lt;plugin&gt;/&lt;id&gt;</c>。</summary>
	public static string WidgetRef(string plugin, string id)
	{
		return (plugin ?? "") + "/" + (id ?? "");
	}

	/// <summary>解析 <see cref="WidgetRef"/>；格式不对返回 false。</summary>
	public static bool TryParseWidgetRef(string text, out string plugin, out string id)
	{
		plugin = "";
		id = "";
		string t = (text ?? "").Trim();
		int slash = t.IndexOf('/');
		if (slash <= 0 || slash == t.Length - 1)
		{
			return false;
		}
		plugin = t.Substring(0, slash);
		id = t. Substring(slash + 1);
		return true;
	}

	/// <summary>老写法（Windows 版 ui.register kind=action 的 where 值）→ 新 slot 名。</summary>
	private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["launch"] = LaunchActions,
		["instance"] = InstanceToolbar,
		["title"] = TitleBar,
		["titleBar"] = TitleBar,
	};

	/// <summary>把 slot / where 归一成规范名（去空白、老别名换新名）；空串原样返回。</summary>
	public static string Normalize(string slot)
	{
		string s = (slot ?? "").Trim();
		return Aliases.TryGetValue(s, out string to) ? to : s;
	}

	public static bool IsKnown(string slot)
	{
		return Array.IndexOf(Known, Normalize(slot)) >= 0;
	}

	/// <summary>spec 的挂载点：优先 slot，其次老字段 where，归一后返回。</summary>
	public static string Of(PyDict spec)
	{
		if (spec == null)
		{
			return "";
		}
		string slot = Py.S(spec.Get("slot")).Trim();
		if (slot.Length == 0)
		{
			slot = Py.S(spec.Get("where")).Trim();
		}
		return Normalize(slot);
	}

	/// <summary>spec 是否该渲染在 <paramref name="slot"/> 上（隐藏的按钮 visible:false 不渲染）。</summary>
	public static bool Matches(PyDict spec, string slot)
	{
		if (spec == null || Py.S(spec.Get("id")).Trim().Length == 0)
		{
			return false;
		}
		if (spec.ContainsKey("visible") && spec.Get("visible") is bool v && !v)
		{
			return false;
		}
		return string.Equals(Of(spec), Normalize(slot), StringComparison.Ordinal);
	}

	/// <summary>ui.actions.update 允许改的字段（id / slot 不能改：改位置请先注销再注册）。</summary>
	public static readonly string[] UpdatableFields = { "label", "icon", "tooltip", "order", "enabled", "visible", "badge" };

	/// <summary>把 patch 里允许的字段合并进 spec（返回新字典，不改原 spec）。</summary>
	public static PyDict ApplyPatch(PyDict spec, PyDict patch)
	{
		PyDict next = spec?.Copy() ?? new PyDict();
		if (patch == null)
		{
			return next;
		}
		foreach (string k in UpdatableFields)
		{
			if (patch.ContainsKey(k))
			{
				next[k] = patch[k];
			}
		}
		return next;
	}
}

/// <summary>设置 schema 校验失败（API 层转成各自的 invalid_params / invalid_args）。</summary>
public sealed class PluginSchemaException : ArgumentException
{
	public PluginSchemaException(string message)
		: base(message)
	{
	}
}

/// <summary>
/// 扩展设置 schema（ctx.settings.section / ctx.settings.page）。
/// section：<c>{id, title, description?, icon?, order?, fields:[Field]}</c>，渲染在启动器设置页「扩展设置」里；
/// page：<c>{id:"main", title?, description?, width?, sections:[{title?, description?, fields}] | fields}</c>，
/// 由扩展卡片「⋯ → 扩展设置」打开的独立窗口。
/// Field：<c>{key, type, label?, description?, default?, placeholder?, min?, max?, step?, integer?, options?, buttonText?, disabled?}</c>。
/// </summary>
public static class PluginSettingsSchema
{
	/// <summary>规范的字段类型。</summary>
	public static readonly string[] Types = { "switch", "text", "password", "textarea", "number", "slider", "select", "button", "label" };

	private static readonly Dictionary<string, string> TypeAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
	{
		["boolean"] = "switch",
		["bool"] = "switch",
		["toggle"] = "switch",
		["checkbox"] = "switch",
		["string"] = "text",
		["input"] = "text",
		["secret"] = "password",
		["multiline"] = "textarea",
		["integer"] = "number",
		["int"] = "number",
		["range"] = "slider",
		["dropdown"] = "select",
		["enum"] = "select",
		["combo"] = "select",
		["action"] = "button",
		["info"] = "label",
		["text-block"] = "label",
	};

	/// <summary>单个 section / page 最多多少字段（防扩展塞爆界面）。</summary>
	public const int MaxFields = 64;

	public const string PageId = "main";

	/// <summary>没有值的字段类型（只做展示 / 触发动作）。</summary>
	public static bool HasValue(string type)
	{
		return type != "button" && type != "label";
	}

	public static string NormalizeType(string type)
	{
		string t = (type ?? "").Trim();
		if (TypeAliases.TryGetValue(t, out string to))
		{
			return to;
		}
		return t.ToLowerInvariant();
	}

	/// <summary>校验并规整一个字段（返回新字典）。不认识的类型、缺 key、选项为空等抛 <see cref="PluginSchemaException"/>。</summary>
	public static PyDict NormalizeField(PyDict field)
	{
		if (field == null)
		{
			throw new PluginSchemaException("字段必须是对象");
		}
		PyDict f = field.Copy();
		string rawType = Py.S(field.Get("type"));
		string type = NormalizeType(rawType);
		if (type.Length == 0)
		{
			type = "text";
		}
		if (Array.IndexOf(Types, type) < 0)
		{
			throw new PluginSchemaException("未知字段类型：" + rawType + "（可用：" + string.Join(" / ", Types) + "）");
		}
		if (string.Equals(rawType.Trim(), "integer", StringComparison.OrdinalIgnoreCase) || string.Equals(rawType.Trim(), "int", StringComparison.OrdinalIgnoreCase))
		{
			f["integer"] = true;
		}
		f["type"] = type;
		string key = Py.S(field.Get("key")).Trim();
		if (key.Length == 0 && type != "label")
		{
			throw new PluginSchemaException(type + " 字段缺少 key");
		}
		if (key.Length > 0)
		{
			f["key"] = key;
		}
		if (Py.S(f.Get("label")).Length == 0)
		{
			f["label"] = key;
		}
		if (type == "number" || type == "slider")
		{
			double? min = Num(f.Get("min"));
			double? max = Num(f.Get("max"));
			if (Py.Truthy(f.Get("integer")) && PluginInteger.TryParse(f.Get("min"), out long minInt) &&
				PluginInteger.Compare(minInt, f.Get("max")) > 0)
				throw new PluginSchemaException(key + "：min 不能大于 max");
			if (type == "slider")
			{
				min = min ?? 0.0;
				max = max ?? 100.0;
				f["min"] = Py.Truthy(f.Get("integer")) && PluginInteger.TryParse(f.Get("min"), out long exactMin) ? (object)exactMin : min.Value;
				f["max"] = Py.Truthy(f.Get("integer")) && PluginInteger.TryParse(f.Get("max"), out long exactMax) ? (object)exactMax : max.Value;
				if (Num(f.Get("step")) is not double st || st <= 0)
				{
					f["step"] = Py.Truthy(f.Get("integer")) ? 1.0 : (max.Value - min.Value) / 100.0;
				}
			}
			if (min.HasValue && max.HasValue && min.Value > max.Value)
			{
				throw new PluginSchemaException(key + "：min 不能大于 max");
			}
		}
		if (type == "select")
		{
			List<object> opts = NormalizeOptions(field.Get("options") ?? field.Get("enum"), field.Get("enumLabels"));
			if (opts.Count == 0)
			{
				throw new PluginSchemaException(key + "：select 字段至少要有一个选项（options）");
			}
			f["options"] = opts;
			f.Remove("enum");
			f.Remove("enumLabels");
		}
		// 默认值也按字段规整；规整失败就丢掉默认值（不让一个写错的 default 把整组设置拒掉）
		if (HasValue(type))
		{
			if (f.ContainsKey("default") && f.Get("default") != null)
			{
				try
				{
					f["default"] = Coerce(f, f.Get("default"));
				}
				catch (PluginSchemaException)
				{
					f.Remove("default");
				}
			}
			if (!f.ContainsKey("default") || f.Get("default") == null)
			{
				f["default"] = ImplicitDefault(f);
			}
		}
		// 函数（Node 侧 onClick）不会过 JSON；这里保险再删一次
		f.Remove("onClick");
		return f;
	}

	private static object ImplicitDefault(PyDict f)
	{
		string type = Py.S(f.Get("type"));
		switch (type)
		{
		case "switch":
			return false;
		case "number":
		case "slider":
		{
			var lo = Num(f.Get("min"));
			var hi = Num(f.Get("max"));
			if (!Py.Truthy(f.Get("integer"))) return lo ?? Math.Min(0.0, hi ?? 0.0);
			// Prefer the declared minimum; with only a negative maximum, zero is not a valid fallback.
			object bound = lo.HasValue ? f.Get("min") : hi < 0 ? f.Get("max") : 0L;
			if (PluginInteger.TryParse(bound, out long exact)) return Coerce(f, exact);
			if (bound is string text && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal dec) && dec != 0)
				return Coerce(f, lo.HasValue ? Math.Max((decimal)long.MinValue, decimal.Ceiling(dec)) : decimal.Floor(dec));
			return Coerce(f, lo.HasValue ? Math.Max((double)long.MinValue, Math.Ceiling(lo.Value)) : Math.Floor(hi.Value));
		}
		case "select":
			return (Py.ListOr(f.Get("options")).FirstOrDefault() as PyDict)?.Get("value") ?? "";
		default:
			return "";
		}
	}

	/// <summary>选项规整成 [{value, label}]：接受 ["a","b"]、[{value,label}]、或 enum + enumLabels。</summary>
	public static List<object> NormalizeOptions(object options, object labels = null)
	{
		List<object> lab = Py.ListOr(labels);
		List<object> outList = new List<object>();
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		int i = 0;
		foreach (object o in Py.ListOr(options))
		{
			object value;
			string label;
			if (o is PyDict d)
			{
				value = d.Get("value") ?? d.Get("id");
				label = Py.S(d.Get("label") ?? d.Get("name"));
			}
			else
			{
				value = o;
				label = (i < lab.Count) ? Py.S(lab[i]) : "";
			}
			i++;
			if (value == null)
			{
				continue;
			}
			string vs = ValueKey(value);
			if (!seen.Add(vs))
			{
				continue;
			}
			outList.Add(PyDict.Of("value", value, "label", (label.Length > 0) ? label : vs));
		}
		return outList;
	}

	private static string ValueKey(object v)
	{
		return v switch
		{
			null => "",
			bool b => b ? "true" : "false",
			double d => d.ToString("R", CultureInfo.InvariantCulture),
			float fl => ((double)fl).ToString("R", CultureInfo.InvariantCulture),
			_ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
		};
	}

	private static double? Num(object o)
	{
		switch (o)
		{
		case null:
			return null;
		case bool _:
			return null;
		case string s:
			return double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
		default:
			try
			{
				return Convert.ToDouble(o, CultureInfo.InvariantCulture);
			}
			catch (Exception)
			{
				return null;
			}
		}
	}

	/// <summary>按字段声明规整一个值（类型转换、范围、选项）。不合法抛 <see cref="PluginSchemaException"/>。</summary>
	public static object Coerce(PyDict field, object value)
	{
		string type = Py.S(field?.Get("type"));
		string key = Py.S(field?.Get("key"));
		switch (type)
		{
		case "switch":
			if (value is string bs)
			{
				string t = bs.Trim().ToLowerInvariant();
				if (t == "true" || t == "1" || t == "on" || t == "yes")
				{
					return true;
				}
				if (t == "false" || t == "0" || t == "off" || t == "no" || t == "")
				{
					return false;
				}
				throw new PluginSchemaException(key + " 必须是开/关");
			}
			return Py.Truthy(value);
		case "text":
		case "password":
		case "textarea":
		{
			string s = (value == null) ? "" : ((value is string str) ? str : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
			if (type != "textarea" && type != "password")
			{
				s = s.Replace("\r", "").Replace("\n", " ");
			}
			double? maxLen = Num(field.Get("maxLength"));
			if (maxLen.HasValue && s.Length > maxLen.Value)
			{
				throw new PluginSchemaException(key + " 最多 " + (long)maxLen.Value + " 个字符");
			}
			return s;
		}
		case "number":
		case "slider":
		{
			if (Py.Truthy(field.Get("integer")))
			{
				if (!PluginInteger.TryParse(value, out long integer))
					throw new PluginSchemaException(key + " 必须是整数");
				if (PluginInteger.Compare(integer, field.Get("min")) < 0)
					throw new PluginSchemaException(key + " 不能小于 " + Py.Str(field["min"]));
				if (PluginInteger.Compare(integer, field.Get("max")) > 0)
					throw new PluginSchemaException(key + " 不能大于 " + Py.Str(field["max"]));
				return integer;
			}
			double? d = Num(value);
			if (!d.HasValue || double.IsNaN(d.Value) || double.IsInfinity(d.Value))
			{
				throw new PluginSchemaException(key + " 必须是数字");
			}
			double? min = Num(field.Get("min"));
			double? max = Num(field.Get("max"));
			if (min.HasValue && d.Value < min.Value - 1E-09)
			{
				throw new PluginSchemaException(key + " 不能小于 " + min.Value.ToString(CultureInfo.InvariantCulture));
			}
			if (max.HasValue && d.Value > max.Value + 1E-09)
			{
				throw new PluginSchemaException(key + " 不能大于 " + max.Value.ToString(CultureInfo.InvariantCulture));
			}
			return d.Value;
		}
		case "select":
		{
			string want = ValueKey(value);
			foreach (PyDict o in Py.ListOr(field.Get("options")).OfType<PyDict>())
			{
				if (ValueKey(o.Get("value")) == want)
				{
					return o.Get("value");
				}
			}
			throw new PluginSchemaException(key + " 只能取：" + string.Join(" / ", Py.ListOr(field.Get("options")).OfType<PyDict>().Select((PyDict o) => ValueKey(o.Get("value")))));
		}
		default:
			throw new PluginSchemaException(key + "（" + type + "）不是可保存值的字段");
		}
	}

	/// <summary>
	/// 校验并规整一个 section：<c>{id, title, description?, icon?, order?, fields}</c>。
	/// 同一 section 里 key 不能重复。返回新字典。
	/// </summary>
	public static PyDict NormalizeSection(PyDict spec)
	{
		if (spec == null)
		{
			throw new PluginSchemaException("section 必须是对象");
		}
		PyDict s = spec.Copy();
		string id = Py.S(spec.Get("id")).Trim();
		if (id.Length == 0)
		{
			throw new PluginSchemaException("section 缺少 id");
		}
		s["id"] = id;
		if (Py.S(s.Get("title")).Length == 0)
		{
			s["title"] = Py.S(s.Get("label")).Length > 0 ? Py.S(s.Get("label")) : id;
		}
		s["label"] = s["title"];
		HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
		s["fields"] = NormalizeFields(spec.Get("fields"), keys, "section " + id);
		return s;
	}

	/// <summary>
	/// 校验并规整独立设置页：<c>{id?, title?, description?, width?, height?, sections:[{title?, description?, fields}]}</c>，
	/// 也接受直接给 <c>fields</c>（视为一个无标题分组）。id 固定为 <see cref="PageId"/>（一个扩展只有一个独立设置界面）。
	/// </summary>
	public static PyDict NormalizePage(PyDict spec)
	{
		if (spec == null)
		{
			throw new PluginSchemaException("settings page 必须是对象");
		}
		PyDict s = spec.Copy();
		s["id"] = PageId;
		HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
		List<object> groups = new List<object>();
		List<object> rawGroups = Py.ListOr(spec.Get("sections"));
		if (rawGroups.Count == 0 && spec.Get("fields") != null)
		{
			rawGroups = new List<object> { PyDict.Of("fields", spec.Get("fields")) };
		}
		int total = 0;
		foreach (object g in rawGroups)
		{
			if (!(g is PyDict gd))
			{
				throw new PluginSchemaException("sections 的每一项必须是对象");
			}
			PyDict ng = gd.Copy();
			List<object> fields = NormalizeFields(gd.Get("fields"), keys, "settings page");
			total += fields.Count;
			if (total > MaxFields)
			{
				throw new PluginSchemaException("settings page 字段太多（最多 " + MaxFields + " 个）");
			}
			ng["fields"] = fields;
			groups.Add(ng);
		}
		if (groups.Count == 0)
		{
			throw new PluginSchemaException("settings page 至少要有一个字段（sections[].fields 或 fields）");
		}
		s["sections"] = groups;
		s.Remove("fields");
		return s;
	}

	private static List<object> NormalizeFields(object raw, HashSet<string> keys, string where)
	{
		List<object> list = Py.ListOr(raw);
		if (list.Count > MaxFields)
		{
			throw new PluginSchemaException(where + " 字段太多（最多 " + MaxFields + " 个）");
		}
		List<object> outList = new List<object>();
		foreach (object o in list)
		{
			PyDict f = NormalizeField(o as PyDict);
			string key = Py.S(f.Get("key"));
			if (key.Length > 0 && !keys.Add(key))
			{
				throw new PluginSchemaException(where + " 里 key 重复：" + key);
			}
			outList.Add(f);
		}
		return outList;
	}

	/// <summary>一个已规整的 section 或 page 里的全部字段（page 会展开 sections）。</summary>
	public static IEnumerable<PyDict> FieldsOf(PyDict spec)
	{
		if (spec == null)
		{
			yield break;
		}
		foreach (PyDict f in Py.ListOr(spec.Get("fields")).OfType<PyDict>())
		{
			yield return f;
		}
		foreach (PyDict g in Py.ListOr(spec.Get("sections")).OfType<PyDict>())
		{
			foreach (PyDict f2 in Py.ListOr(g.Get("fields")).OfType<PyDict>())
			{
				yield return f2;
			}
		}
	}

	/// <summary>在多个 section/page 里按 key 找有值的字段；找不到返回 null。</summary>
	public static PyDict FindField(IEnumerable<PyDict> specs, string key)
	{
		foreach (PyDict spec in specs ?? Enumerable.Empty<PyDict>())
		{
			foreach (PyDict f in FieldsOf(spec))
			{
				if (Py.S(f.Get("key")) == key && HasValue(Py.S(f.Get("type"))))
				{
					return f;
				}
			}
		}
		return null;
	}

	/// <summary>在多个 section/page 里按 key 找按钮字段（含 label 外的全部类型）；找不到返回 null。</summary>
	public static PyDict FindAnyField(IEnumerable<PyDict> specs, string key)
	{
		foreach (PyDict spec in specs ?? Enumerable.Empty<PyDict>())
		{
			foreach (PyDict f in FieldsOf(spec))
			{
				if (Py.S(f.Get("key")) == key)
				{
					return f;
				}
			}
		}
		return null;
	}

	/// <summary>
	/// 当前值 = 各字段默认值，再叠上已保存的值。已保存但字段已不存在的 key 也保留
	/// （扩展可能晚一点才注册那组设置；也可能是扩展自己用 settings.set 存的隐藏值）。
	/// 已保存的值如果不再符合字段声明（扩展改了 schema），回落到默认值。
	/// </summary>
	public static PyDict Values(IEnumerable<PyDict> specs, PyDict stored)
	{
		PyDict outDict = new PyDict();
		if (stored != null)
		{
			foreach (KeyValuePair<string, object> kv in stored)
			{
				outDict[kv.Key] = kv.Value;
			}
		}
		foreach (PyDict spec in specs ?? Enumerable.Empty<PyDict>())
		{
			foreach (PyDict f in FieldsOf(spec))
			{
				string key = Py.S(f.Get("key"));
				if (key.Length == 0 || !HasValue(Py.S(f.Get("type"))))
				{
					continue;
				}
				if (stored != null && stored.ContainsKey(key))
				{
					try
					{
						outDict[key] = Coerce(f, stored[key]);
						continue;
					}
					catch (PluginSchemaException)
					{
					}
				}
				outDict[key] = f.Get("default");
			}
		}
		return outDict;
	}

	/// <summary>界面要回给扩展的值：password 字段只告诉有没有设置，不回传明文。</summary>
	public static PyDict Redact(IEnumerable<PyDict> specs, PyDict values)
	{
		PyDict outDict = values?.Copy() ?? new PyDict();
		foreach (PyDict spec in specs ?? Enumerable.Empty<PyDict>())
		{
			foreach (PyDict f in FieldsOf(spec))
			{
				if (Py.S(f.Get("type")) == "password")
				{
					string key = Py.S(f.Get("key"));
					outDict[key] = (Py.S(outDict.Get(key)).Length > 0) ? "\u0001set" : "";
				}
			}
		}
		return outDict;
	}

	/// <summary><see cref="Redact"/> 用的占位值：界面收到它就显示「已设置，留空不修改」。</summary>
	public const string RedactedMark = "\u0001set";
}

/// <summary>扩展卡片「⋯」菜单里「扩展设置」项的显示条件。</summary>
public static class PluginSettingsMenu
{
	/// <summary>
	/// 只有扩展**正在运行**且通过 <c>ctx.settings.page()</c>（kind=settingsPage）注册了独立设置界面时才显示。
	/// <paramref name="uiRows"/> 是 plugins_ui 的行（plugin/kind/id）。
	/// </summary>
	public static bool ShowStandalone(string plugin, bool enabled, string state, IEnumerable<(string plugin, string kind)> uiRows)
	{
		if (!enabled || string.IsNullOrEmpty(plugin) || !string.Equals(state ?? "", "running", StringComparison.Ordinal))
		{
			return false;
		}
		return (uiRows ?? Enumerable.Empty<(string, string)>()).Any(((string plugin, string kind) r) => r.plugin == plugin && r.kind == SettingsPageKind);
	}

	/// <summary>独立设置界面的 UI kind。</summary>
	public const string SettingsPageKind = "settingsPage";

	/// <summary>注入启动器设置页的分组的 UI kind。</summary>
	public const string SettingsSectionKind = "settingsSection";

	/// <summary>启动器设置页左侧「扩展设置」导航项：至少一个运行中的扩展注册了 settingsSection 才显示。</summary>
	public static bool ShowSettingsNav(IEnumerable<string> kinds)
	{
		return (kinds ?? Enumerable.Empty<string>()).Contains(SettingsSectionKind);
	}

	/// <summary>设置页里 section 的顺序：order 升序，同值按扩展 id、section id。</summary>
	public static List<(string plugin, PyDict spec)> OrderSections(IEnumerable<(string plugin, PyDict spec)> sections)
	{
		return (sections ?? Enumerable.Empty<(string, PyDict)>())
			.OrderBy(((string plugin, PyDict spec) s) => Py.IntOr(s.spec?.Get("order"), PluginSlots.DefaultOrder))
			.ThenBy(((string plugin, PyDict spec) s) => s.plugin, StringComparer.Ordinal)
			.ThenBy(((string plugin, PyDict spec) s) => Py.S(s.spec?.Get("id")), StringComparer.Ordinal)
			.ToList();
	}
}
