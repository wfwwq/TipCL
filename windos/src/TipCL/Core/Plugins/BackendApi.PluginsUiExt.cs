// 插件界面扩展（PLUGIN-UI-EXT）给 WPF 界面用的 BackendApi RPC：按钮挂载点取数、插件设置的读写与按钮点击。
// 方法名就是 RPC 名（不能重载）。按钮点击沿用 plugins_action（context 里带 slot）。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core;

public partial class BackendApi
{
	/// <summary>
	/// 某个 slot 上全部运行中插件的按钮（已按 order 排好、已去掉 visible:false）：
	/// [{plugin, id, name, label, icon, tooltip, order, enabled, badge, slot, spec}]。
	/// </summary>
	public object plugins_actions_for_slot(object slot)
	{
		PluginManager m = _pm();
		string s = Py.S(slot);
		List<object> rows = new List<object>();
		foreach (UiContribution u in m.ActionsForSlot(s))
		{
			PluginInstance p = m.Get(u.Plugin);
			PyDict spec = u.Spec.Copy();
			rows.Add(PyDict.Of(
				"plugin", u.Plugin,
				"id", u.Id,
				"name", Py.S(Py.Or(p?.Manifest?.Name, u.Plugin)),
				"label", Py.S(Py.Or(spec.Get("label"), p?.Manifest?.Name)),
				"icon", (p != null) ? m.IconOf(p, Py.S(spec.Get("icon"))) : "",
				"tooltip", Py.S(spec.Get("tooltip")),
				"order", Py.IntOr(spec.Get("order"), PluginSlots.DefaultOrder),
				"enabled", !spec.ContainsKey("enabled") || Py.Truthy(spec.Get("enabled")),
				"badge", Py.S(spec.Get("badge")),
				"slot", s,
				"spec", spec));
		}
		return rows;
	}

	/// <summary>启动器设置页「插件设置」：[{plugin, name, icon, section, values(password 已脱敏)}]，已排序。</summary>
	public object plugins_settings_sections()
	{
		return _pm().SettingsSectionRows();
	}

	/// <summary>设置页左侧要不要出现「插件设置」导航。</summary>
	public object plugins_settings_nav()
	{
		return _pm().HasSettingsSections();
	}

	/// <summary>插件卡片「⋯」菜单要不要出现「插件设置」（插件运行中且注册了 ctx.settings.page）。</summary>
	public object plugins_settings_has_page(object plugin)
	{
		return _pm().HasStandaloneSettings(Py.S(plugin));
	}

	/// <summary>独立设置窗口的内容：{plugin, name, icon, page, values(已脱敏)}；没注册时返回 null。</summary>
	public object plugins_settings_page(object plugin)
	{
		PluginManager m = _pm();
		string id = Py.S(plugin);
		if (!m.HasStandaloneSettings(id))
		{
			return null;
		}
		PyDict page = m.SettingsSpecs(id, PluginSettingsMenu.SettingsPageKind).FirstOrDefault();
		if (page == null)
		{
			return null;
		}
		PluginInstance p = m.Require(id);
		return PyDict.Of("plugin", id, "name", Py.S(Py.Or(p.Manifest?.Name, id)), "icon", m.IconOf(p, Py.S(page.Get("icon"))), "page", page, "values", m.SettingsValuesForUi(id));
	}

	/// <summary>当前设置值（password 已脱敏）。</summary>
	public object plugins_settings_get(object plugin)
	{
		return _pm().SettingsValuesForUi(Py.S(plugin));
	}

	/// <summary>
	/// 设置界面保存：values 是 {key: value}。password 字段传占位值（未改）会被跳过。
	/// 返回 {ok:true, values(已脱敏)} 或 {ok:false, error}（字段不合法时，界面就地提示，不弹异常）。
	/// </summary>
	public object plugins_settings_set(object plugin, object values)
	{
		PluginManager m = _pm();
		string id = Py.S(plugin);
		try
		{
			m.SetSettings(id, (values as PyDict) ?? new PyDict(), fromUi: true);
			return PyDict.Of("ok", true, "values", m.SettingsValuesForUi(id));
		}
		catch (PluginRpcException ex)
		{
			return PyDict.Of("ok", false, "error", ex.Message);
		}
	}

	/// <summary>设置界面里 type=button 的字段被点击（通知插件，不等待结果）。</summary>
	public object plugins_settings_button(object plugin, object key, object section = null)
	{
		_pm().InvokeSettingsButton(Py.S(plugin), Py.S(key), Py.S(section));
		return PyDict.Of("ok", true);
	}
}
