using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Layout;
using static TipCL.Core.Launcher.Ai.LayoutTools;

namespace TipCL.Extensions;

internal sealed partial class LayoutPack
{
	/// <summary>布局摘要(AI 看的紧凑格式,不含整份方案快照)。</summary>
	public string Get()
	{
		LayoutV2 doc = LayoutStoreV2.Load();
		Dictionary<string, object?> summary = Map();
		summary["version"] = LayoutSchema.CurrentVersion;
		summary["active_profile"] = doc.ActiveProfile;
		summary["profiles"] = doc.Profiles.Keys.ToList<object?>();
		Dictionary<string, object?> shell = Map();
		shell["tabs"] = doc.Layout.Shell.Tabs.OfType<string>().ToList<object?>();
		shell["density"] = doc.Layout.Shell.Density;
		summary["shell"] = shell;
		Dictionary<string, object?> pages = Map();
		foreach (KeyValuePair<string, PageLayoutV2> kv in doc.Layout.Pages)
		{
			Dictionary<string, object?> page = Map();
			page["mode"] = kv.Value.Mode;
			page["cols"] = kv.Value.Cols;
			page["gap"] = kv.Value.Gap;
			List<object?> blocks = new List<object?>();
			foreach (BlockLayout block in kv.Value.Blocks)
			{
				blocks.Add(block.Hidden ? (block.Id + "(hidden)") : block.Id);
			}
			page["blocks"] = blocks;
			pages[kv.Key] = page;
		}
		summary["pages"] = pages;
		if (doc.Layout.Widgets.Count > 0)
		{
			List<object?> widgets = new List<object?>();
			foreach (WidgetDef widget in doc.Layout.Widgets)
			{
				Dictionary<string, object?> item = Map();
				item["id"] = widget.Id;
				item["type"] = widget.Type;
				item["title"] = widget.Title;
				item["block_id"] = "custom:" + widget.Id;
				if (LayoutSchema.IsDangerousWidgetType(widget.Type))
				{
					item["enabled"] = WidgetEnabled(widget);
				}
				widgets.Add(item);
			}
			summary["widgets"] = widgets;
		}
		if (doc.Layout.Splits.Count > 0)
		{
			Dictionary<string, object?> splits = Map();
			foreach (KeyValuePair<string, SplitState> kv2 in doc.Layout.Splits)
			{
				Dictionary<string, object?> ratios = Map();
				foreach (KeyValuePair<string, double> ratio in kv2.Value.Ratios)
				{
					ratios[ratio.Key] = ratio.Value;
				}
				splits[kv2.Key] = ratios;
			}
			summary["splits"] = splits;
		}
		return PyJson.Dumps(summary, 2, ensureAscii: false);
	}

	/// <summary>
	/// 应用布局改动:先在副本上改 → 校验 → 把**改之前**的布局备份成方案 → Save(v2 + 写通 v1)。
	/// 任何一步失败都返回中文原因,且不落盘(不会留下半成品)。
	/// </summary>
	public string Apply(PyDict? args)
	{
		PyDict input = args ?? new PyDict();
		LayoutV2 current = LayoutStoreV2.Load();
		LayoutV2 next = current.Clone();
		List<string> changes = new List<string>();
		string? error = ApplyOps(next, input, changes);
		if (error != null)
		{
			return error;
		}
		if (changes.Count == 0)
		{
			return "没有识别到要修改的内容:请给 page+blocks(改某一页)、profile(应用方案)、json(整份文档)、widgets 或 shell_tabs 中的一个。";
		}
		string backup = BackupPrefix + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
		next.Profiles[backup] = current.Layout.Clone();
		PruneBackups(next);
		LayoutSchema.Sanitize(next);
		LayoutStoreV2.Save(next);
		// 写通 v1 后清掉老路径的缓存,让还走 v1 的读取立刻看到新值(L0 报告的坑 3);
		// 具体动作在注入缝里(Pages 侧 = PageLayoutStore.Reload),Core 不需要认识它
		LayoutStoreV2.RefreshV1Cache();
		return "已更新布局:" + string.Join(";", changes) + "。改动前的布局已备份为方案「" + backup + "」(可在设置 → 布局里切回)。";
	}

	/// <summary>
	/// 确认卡预览用的「先算不改」(AI5-D4):在副本上跑一遍 ApplyOps,给出改动说明 + 改前改后的整份布局文档。
	/// 不落盘、不碰 profiles、不改进程内缓存 —— Apply 里的 Save / RefreshV1Cache 都不走。
	/// 返回字典:error(非空 = 这次改动用不了,直接照它显示)、changes(逐条中文说明)、before / after(整份 v2 JSON)。
	/// (Linux 侧是 LayoutTools.Plan + Summary,同一路数)
	/// </summary>
	public PyDict PreviewPlan(PyDict? args)
	{
		PyDict input = args ?? new PyDict();
		LayoutV2 current = LayoutStoreV2.Load();
		LayoutV2 next = current.Clone();
		List<string> changes = new List<string>();
		string? error = ApplyOps(next, input, changes);
		return PyDict.Of(
			"error", error ?? "",
			"changes", changes.Cast<object>().ToList(),
			"before", LayoutStoreV2.ExportJson(current),
			"after", LayoutStoreV2.ExportJson(next));
	}

	// ————— 具体改动(每项都往 changes 里记一句中文说明) —————

	private static string? ApplyOps(LayoutV2 next, PyDict args, List<string> changes)
	{
		object jsonValue = args.Get("json");
		if (Py.Truthy(jsonValue))
		{
			string text = ((jsonValue is string s) ? s : PyJson.Dumps(jsonValue, 2, ensureAscii: false));
			LayoutV2 parsed;
			try
			{
				parsed = LayoutStoreV2.ParseImport(text);
			}
			catch (InvalidOperationException ex)
			{
				return "这份布局 JSON 用不了:" + ex.Message;
			}
			next.Layout = parsed.Layout;
			next.Profiles = parsed.Profiles;
			next.ActiveProfile = parsed.ActiveProfile;
			changes.Add("用整份 JSON 替换了布局");
		}
		string profile = Py.S(Py.Or(args.Get("profile"), "")).Trim();
		if (profile.Length > 0)
		{
			if (!next.Profiles.TryGetValue(profile, out LayoutBody? body) || body == null)
			{
				return "找不到名为「" + profile + "」的布局方案;先用 layout_get 看现有方案名。";
			}
			next.Layout = body.Clone();
			next.ActiveProfile = profile;
			changes.Add("应用方案「" + profile + "」");
		}
		string page = Py.S(Py.Or(args.Get("page"), "")).Trim();
		List<object> blocks = ListOrEmpty(args, "blocks");
		bool hasPageParams = args.Get("mode") != null || args.Get("cols") != null || args.Get("gap") != null;
		bool canvasNotice = false;
		if (page.Length > 0 && (blocks.Count > 0 || hasPageParams))
		{
			PageLayoutV2? existing = null;
			if (next.Layout.Pages.TryGetValue(page, out PageLayoutV2? found))
			{
				existing = found;
			}
			PageLayoutV2 target = ((existing != null) ? existing.Clone() : new PageLayoutV2());
			if (args.Get("mode") != null)
			{
				string mode = Py.S(Py.Or(args.Get("mode"), "")).Trim();
				// R34(D-81 Q1):canvas 已从界面上去掉 —— 收到 canvas 按 grid 处理,并在结果里提示。
				// 目标页本来就是 canvas 时,先按同一份推导(先 y 后 x、span = round(w×cols))把几何换成网格单位,
				// 否则归一化坐标(0.5 这类)会被当成第 0 列 / 第 0 行,整页挤成一堆。
				// 放在 blocks 合并之前:推导会按 (y, x) 重排块表,不能盖掉 AI 给的新顺序。
				bool canvasAsked = string.Equals(mode, LayoutSchema.ModeCanvas, StringComparison.OrdinalIgnoreCase);
				if (canvasAsked)
				{
					mode = LayoutSchema.ModeGrid;
					canvasNotice = true;
				}
				LayoutCanvasMigration.ConvertInPlace(target);
				target.Mode = mode;
			}
			if (blocks.Count > 0)
			{
				if (blocks.Count > MaxBlocksPerPage)
				{
					return "单个页面的区块不能超过 " + MaxBlocksPerPage + " 个。";
				}
				List<LayoutV1Block> ordered = new List<LayoutV1Block>();
				foreach (object item in blocks)
				{
					if (!(item is PyDict entry))
					{
						continue;
					}
					string id = Py.S(Py.Or(entry.Get("id"), "")).Trim();
					if (id.Length == 0)
					{
						continue;
					}
					ordered.Add(new LayoutV1Block
					{
						Id = id,
						Hidden = Py.Truthy(entry.Get("hidden"))
					});
				}
				if (ordered.Count == 0)
				{
					return "blocks 里没有有效的区块 id。";
				}
				// 顺序 / 显隐以 AI 给的最新顺序为准;同一块的其它 v2 字段(span / style / settings)按 id 保留
				// (实现只有一份:Core 的 LayoutStoreV2.MergeV1Order)
				target = LayoutStoreV2.MergeV1Order(target, ordered);
			}
			if (args.Get("cols") != null)
			{
				target.Cols = (int)Py.Int(args.Get("cols"));
			}
			if (args.Get("gap") != null)
			{
				target.Gap = Py.Float(args.Get("gap"));
			}
			next.Layout.Pages[page] = target;
			changes.Add("页面 " + page + " 的区块顺序/显隐" + (hasPageParams ? "与页面参数" : ""));
			if (canvasNotice)
			{
				changes.Add(CanvasNotice);
			}
		}
		List<object> widgets = ListOrEmpty(args, "widgets");
		if (widgets.Count > 0)
		{
			List<string> touched = new List<string>();
			foreach (object item in widgets)
			{
				if (!(item is PyDict entry))
				{
					continue;
				}
				string id = Py.S(Py.Or(entry.Get("id"), "")).Trim();
				string type = Py.S(Py.Or(entry.Get("type"), "")).Trim();
				if (id.Length == 0)
				{
					// 缺 id 时按类型自动生成(与 LayoutSchema.NewWidgetId 同规则)
					id = LayoutSchema.NewWidgetId();
				}
				if (type.Length == 0)
				{
					return "自建区块 " + id + " 没写 type。";
				}
				if (!LayoutSchema.IsKnownWidgetType(type))
				{
					return "不认识的区块类型「" + type + "」;首期只支持 note / shortcut / clock / divider / playtime(web / button 需显式开启)。";
				}
				WidgetDef? existingWidget = null;
				foreach (WidgetDef w in next.Layout.Widgets)
				{
					if (w != null && string.Equals(w.Id, id, StringComparison.Ordinal))
					{
						existingWidget = w;
						break;
					}
				}
				WidgetDef def = ((existingWidget != null) ? existingWidget : new WidgetDef
				{
					Id = id
				});
				def.Id = id;
				def.Type = type;
				def.Title = Py.S(Py.Or(entry.Get("title"), "")).Trim();
				Dictionary<string, object?> settings = Plain(entry.Get("settings")) as Dictionary<string, object?> ?? new Dictionary<string, object?>(StringComparer.Ordinal);
				def.Settings = settings;
				if (existingWidget == null)
				{
					next.Layout.Widgets.Add(def);
				}
				touched.Add(type + ":" + id);
			}
			if (touched.Count > 0)
			{
				changes.Add("自建区块 " + string.Join("/", touched));
			}
		}
		List<object> tabs = ListOrEmpty(args, "shell_tabs");
		if (tabs.Count > 0)
		{
			List<string> names = new List<string>();
			foreach (object item in tabs)
			{
				string name = Py.S(item).Trim();
				if (name.Length == 0)
				{
					continue;
				}
				if (!LayoutSchema.IsKnownTab(name))
				{
					return "顶栏页签只支持 launch / library / download / plugins / settings,不认识「" + name + "」。";
				}
				if (!names.Contains(name))
				{
					names.Add(name);
				}
			}
			if (names.Count == 0)
			{
				return "shell_tabs 里没有有效的页签名。";
			}
			next.Layout.Shell.Tabs = names;
			changes.Add("顶栏页签 → " + string.Join(" / ", names));
		}
		return null;
	}

	// AI 备份只留最近 5 份(按名字里的时间倒序),避免 profiles 被撑爆
	private static void PruneBackups(LayoutV2 doc)
	{
		List<string> names = doc.Profiles.Keys.Where((string key) => key.StartsWith(BackupPrefix, StringComparison.Ordinal)).OrderByDescending((string key) => key, StringComparer.Ordinal).ToList();
		for (int i = MaxBackups; i < names.Count; i++)
		{
			doc.Profiles.Remove(names[i]);
		}
	}

	private static bool WidgetEnabled(WidgetDef widget)
	{
		return widget.Settings.TryGetValue("enabled", out object? value) && value is bool flag && flag;
	}

	// 可选数组参数:缺失 / 空 / 类型不对都当"没给"(Py.ListCtor(null) 会抛 TypeError,不能直接调)
	private static List<object> ListOrEmpty(PyDict args, string key)
	{
		object? value = args.Get(key);
		if (value == null || value is string)
		{
			return new List<object>();
		}
		if (value is List<object> list)
		{
			return list;
		}
		if (!Py.Truthy(value))
		{
			return new List<object>();
		}
		return Py.ListCtor(value);
	}

	private static Dictionary<string, object?> Map()
	{
		return new Dictionary<string, object?>(StringComparer.Ordinal);
	}

	// PyDict / List<object> → 契约用的朴素值(字符串 / long / double / bool / 字典 / 列表)
	private static object? Plain(object? value)
	{
		if (value == null)
		{
			return null;
		}
		if (value is PyDict dict)
		{
			Dictionary<string, object?> map = Map();
			foreach (string key in dict.Keys)
			{
				map[key] = Plain(dict[key]);
			}
			return map;
		}
		if (value is string text)
		{
			return text;
		}
		if (value is bool flag)
		{
			return flag;
		}
		if (value is int i)
		{
			return (long)i;
		}
		if (value is long || value is double)
		{
			return value;
		}
		if (value is System.Collections.IEnumerable list)
		{
			List<object?> items = new List<object?>();
			foreach (object item in list)
			{
				items.Add(Plain(item));
			}
			return items;
		}
		return value;
	}
}
