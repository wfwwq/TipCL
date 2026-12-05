// 插件 API v2 §1.1 的动作槽：ui.actions.register / ui.actions.unregister 的运行时注册表。
//
// 分工：
//   · manifest 的 contributes.actions 是静态声明，读清单时由 PluginHost.ActionsForSlot 直接合并，
//     不进这张表（与 pages/aiViews 等静态贡献同一口径）；
//   · ui.register kind=action 仍然落在 PluginHost._uiRuntime（老路径，Windows 版的 `where` 形状）；
//   · 这里只存 ui.actions.register 动态注册的那一份，避免两个存储互相覆盖。
//
// 生命周期：插件停用/崩溃/卸载时由 PluginHost.OnRuntimeState 的非 running 分支统一
// UnregisterPlugin —— 动作按钮必须跟着插件消失，否则世界行会留下一个点了没反应的死按钮。
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Plugins;

/// <summary>一个动作槽条目；PluginHost.ActionsForSlot 的输出单元。</summary>
public sealed class PluginActionEntry
{
	public string Plugin = "";

	public string Id = "";

	public string Slot = "";

	public string Label = "";

	public string Icon = "";

	public long Order = PluginActions.DefaultOrder;

	/// <summary>注册时的原始 spec（label/order/icon 以及将来的字段原样带给界面）。</summary>
	public PyDict Spec = new PyDict();
}

/// <summary>动作槽注册表（线程安全：注册来自插件请求线程，读取来自界面线程）。</summary>
public static class PluginActions
{
	/// <summary>存档管理的世界行（v2 §1.1 最早开放的槽）。</summary>
	public const string SavesWorldRow = PluginSlots.SavesWorldRow;

	/// <summary>没写 order 时的排序值（契约缺省）。</summary>
	public const long DefaultOrder = PluginSlots.DefaultOrder;

	/// <summary>
	/// 界面支持的槽。PLUGIN-UI-EXT 起与 WPF 同一张表（<see cref="PluginSlots.Known"/>：标题栏、启动按钮旁、实例库、下载页、设置页、
	/// 存档、菜单类、layout …）；老名字 launch / instance 由 <see cref="PluginSlots.Normalize"/> 归一。
	/// </summary>
	public static readonly string[] KnownSlots = PluginSlots.Known;

	/// <summary>PLUGIN-UI-EXT：运行时按钮增删改（plugin id；"" = 全部）。界面的 slot 宿主据此重画。</summary>
	public static event Action<string> Changed;

	private static void Raise(string plugin)
	{
		try
		{
			Changed?.Invoke(plugin ?? "");
		}
		catch (Exception)
		{
		}
	}

	private static readonly object Gate = new object();

	/// <summary>plugin → (id → entry)。同一插件内 id 唯一。</summary>
	private static readonly Dictionary<string, Dictionary<string, PluginActionEntry>> ByPlugin =
		new Dictionary<string, Dictionary<string, PluginActionEntry>>(StringComparer.Ordinal);

	public static bool IsKnownSlot(string slot)
	{
		return slot != null && PluginSlots.IsKnown(slot);
	}

	/// <summary>把一个已校验的 spec 规整成条目（缺省 order=100；不校验字段，校验在 PluginHostApi）。</summary>
	public static PluginActionEntry FromSpec(string plugin, PyDict spec)
	{
		PyDict safe = spec ?? new PyDict();
		return new PluginActionEntry
		{
			Plugin = plugin ?? "",
			Id = Py.Strip(Py.S(safe.Get("id"))),
			Slot = PluginSlots.Of(safe),
			Label = Py.S(safe.Get("label")),
			Icon = Py.S(safe.Get("icon")),
			Order = Py.IntOr(safe.Get("order"), DefaultOrder),
			Spec = safe,
		};
	}

	public static bool Has(string plugin, string id)
	{
		lock (Gate)
		{
			return ByPlugin.TryGetValue(plugin ?? "", out Dictionary<string, PluginActionEntry> map)
				&& map.ContainsKey(id ?? "");
		}
	}

	/// <summary>登记（同插件同 id 覆盖；冲突判断由调用方先做）。</summary>
	public static void Register(PluginActionEntry entry)
	{
		if (entry == null || entry.Id.Length == 0)
		{
			return;
		}
		lock (Gate)
		{
			if (!ByPlugin.TryGetValue(entry.Plugin, out Dictionary<string, PluginActionEntry> map))
			{
				ByPlugin[entry.Plugin] = map = new Dictionary<string, PluginActionEntry>(StringComparer.Ordinal);
			}
			map[entry.Id] = entry;
		}
		Raise(entry.Plugin);
	}

	/// <summary>
	/// PLUGIN-UI-EXT ui.actions.update：只改 <see cref="PluginSlots.UpdatableFields"/>（id / slot 不能改），改完重新规整。
	/// 没有这个运行时按钮返回 false；patch 不合法抛 <see cref="PluginSchemaException"/>。
	/// </summary>
	public static bool Update(string plugin, string id, PyDict patch)
	{
		lock (Gate)
		{
			if (!ByPlugin.TryGetValue(plugin ?? "", out Dictionary<string, PluginActionEntry> map) || !map.TryGetValue(id ?? "", out PluginActionEntry old))
			{
				return false;
			}
			map[old.Id] = FromSpec(old.Plugin, PluginSlots.NormalizeButton(PluginSlots.ApplyPatch(old.Spec, patch)));
		}
		Raise(plugin);
		return true;
	}

	/// <summary>撤回一个运行时动作；返回是否真的删掉了（幂等）。</summary>
	public static bool Unregister(string plugin, string id)
	{
		bool removed;
		lock (Gate)
		{
			removed = ByPlugin.TryGetValue(plugin ?? "", out Dictionary<string, PluginActionEntry> map)
				&& map.Remove(id ?? "");
		}
		if (removed)
		{
			Raise(plugin);
		}
		return removed;
	}

	/// <summary>插件停止/崩溃：它的全部运行时动作一起消失。</summary>
	public static void UnregisterPlugin(string plugin)
	{
		bool removed;
		lock (Gate)
		{
			removed = ByPlugin.Remove(plugin ?? "");
		}
		if (removed)
		{
			Raise(plugin);
		}
	}

	/// <summary>某个槽里的全部运行时动作（调用方自己按启用状态过滤）。</summary>
	public static List<PluginActionEntry> ForSlot(string slot)
	{
		List<PluginActionEntry> list = new List<PluginActionEntry>();
		lock (Gate)
		{
			foreach (Dictionary<string, PluginActionEntry> map in ByPlugin.Values)
			{
				foreach (PluginActionEntry entry in map.Values)
				{
					if (string.Equals(entry.Slot, slot, StringComparison.Ordinal))
					{
						list.Add(entry);
					}
				}
			}
		}
		return list;
	}

	/// <summary>全部运行时动作的快照（PluginHost.ActionsForSlot 按插件过滤用）。</summary>
	public static List<PluginActionEntry> All()
	{
		lock (Gate)
		{
			return ByPlugin.Values.SelectMany((Dictionary<string, PluginActionEntry> m) => m.Values).ToList();
		}
	}

	/// <summary>清空（宿主整体退出/测试用；常规卸载走 UnregisterPlugin）。</summary>
	public static void Clear()
	{
		lock (Gate)
		{
			ByPlugin.Clear();
		}
	}
}
