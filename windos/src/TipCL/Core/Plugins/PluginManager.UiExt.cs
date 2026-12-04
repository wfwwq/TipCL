// 插件界面扩展（PLUGIN-UI-EXT）在 PluginManager 侧的部分：按钮挂载点（kind=action 的规整 / 更新）与
// 插件设置（kind=settingsSection / settingsPage 的登记、取值、保存、按钮点击）。
//
// · 规整与校验全部走 PluginUiExt.cs（PluginSlots / PluginSettingsSchema），这里只管存取和通知。
// · 设置值存 plugins.json 的 PluginRecord.Settings；password 字段例外，存插件自己的 SecretStore
//   （名字 settings:<key>），和 secret 配置项（config:<key>）同一口径，plugins.json 里不落明文。
// · 通知：Node 插件走 plugin.settingsChanged / plugin.settingsButton（宿主 host.mjs 转成 ctx.settings 的回调），
//   .NET 插件走 Publish("settings.changed" / "settings.button")。
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Plugins;

public sealed partial class PluginManager
{
	private const string SettingsSecretPrefix = "settings:";

	public static bool IsSettingsKind(string kind)
	{
		return kind == PluginSettingsMenu.SettingsSectionKind || kind == PluginSettingsMenu.SettingsPageKind;
	}

	/// <summary>
	/// RegisterUi 前的规整：action → <see cref="PluginSlots.NormalizeButton"/>（老写法没写 slot/where 的落到 layout，只能被布局编辑器引用），
	/// settingsSection / settingsPage → <see cref="PluginSettingsSchema"/>。其他 kind 原样返回。schema 错误转成 invalid_params。
	/// </summary>
	internal static PyDict NormalizeUiSpec(string kind, PyDict spec)
	{
		try
		{
			switch (kind)
			{
			case "action":
			{
				PyDict s = spec ?? new PyDict();
				if (PluginSlots.Of(s).Length == 0)
				{
					s = s.Copy();
					s["slot"] = PluginSlots.LayoutOnly;
				}
				return PluginSlots.NormalizeButton(s);
			}
			case PluginSettingsMenu.SettingsSectionKind:
				return PluginSettingsSchema.NormalizeSection(spec);
			case PluginSettingsMenu.SettingsPageKind:
				return PluginSettingsSchema.NormalizePage(spec);
			default:
				return spec;
			}
		}
		catch (PluginSchemaException ex)
		{
			throw new PluginRpcException("invalid_params", ex.Message);
		}
	}

	// ───────────────────────────── 按钮（kind=action） ─────────────────────────────

	/// <summary>ui.actions.update：只改 <see cref="PluginSlots.UpdatableFields"/>（id / slot 不能改）。</summary>
	public void UpdateAction(string plugin, string id, PyDict patch)
	{
		UiContribution u = FindUi(plugin, "action", id) ?? throw new PluginRpcException("not_found", "没有这个按钮：" + id);
		PyDict next;
		try
		{
			next = PluginSlots.NormalizeButton(PluginSlots.ApplyPatch(u.Spec, patch));
		}
		catch (PluginSchemaException ex)
		{
			throw new PluginRpcException("invalid_params", ex.Message);
		}
		lock (_ui)
		{
			u.Spec = next;
		}
		EmitUiChanged();
	}

	/// <summary>某个 slot 上全部运行中插件的按钮（已过滤 visible:false），按 order、插件 id、按钮 id 排序。</summary>
	public List<UiContribution> ActionsForSlot(string slot)
	{
		List<UiContribution> list;
		lock (_ui)
		{
			list = _ui.Where((UiContribution u) => u.Kind == "action" && PluginSlots.Matches(u.Spec, slot)).ToList();
		}
		return list.Where((UiContribution u) => Get(u.Plugin)?.State == "running")
			.OrderBy((UiContribution u) => Py.IntOr(u.Spec.Get("order"), PluginSlots.DefaultOrder))
			.ThenBy((UiContribution u) => u.Plugin, StringComparer.Ordinal)
			.ThenBy((UiContribution u) => u.Id, StringComparer.Ordinal)
			.ToList();
	}

	// ───────────────────────────── 设置（settingsSection / settingsPage） ─────────────────────────────

	/// <summary>插件已登记的设置 spec（已规整）。kind 为空 = section 与 page 都要。</summary>
	public List<PyDict> SettingsSpecs(string plugin, string kind = null)
	{
		lock (_ui)
		{
			return _ui.Where((UiContribution u) => u.Plugin == plugin && (kind == null ? IsSettingsKind(u.Kind) : u.Kind == kind))
				.Select((UiContribution u) => u.Spec.Copy())
				.ToList();
		}
	}

	/// <summary>当前设置值（明文，给插件自己）：默认值 ← plugins.json 已存值 ← SecretStore 里的 password 字段。</summary>
	public PyDict SettingsValues(string plugin)
	{
		PluginInstance p = Require(plugin);
		List<PyDict> specs = SettingsSpecs(plugin);
		PyDict stored = State.Get(plugin)?.Settings?.Copy() ?? new PyDict();
		if (p.Secrets != null)
		{
			foreach (PyDict f in specs.SelectMany(PluginSettingsSchema.FieldsOf))
			{
				if (Py.S(f.Get("type")) == "password")
				{
					string key = Py.S(f.Get("key"));
					string secret = p.Secrets.Get(SettingsSecretPrefix + key);
					if (secret != null)
					{
						stored[key] = secret;
					}
				}
			}
		}
		return PluginSettingsSchema.Values(specs, stored);
	}

	/// <summary>界面用的值：password 只回「已设置」占位（<see cref="PluginSettingsSchema.RedactedMark"/>）。</summary>
	public PyDict SettingsValuesForUi(string plugin)
	{
		return PluginSettingsSchema.Redact(SettingsSpecs(plugin), SettingsValues(plugin));
	}

	/// <summary>
	/// 保存设置值。<paramref name="fromUi"/>=true（设置界面）时 key 必须是已声明的有值字段，disabled 字段不许改，
	/// password 收到占位值视为「不修改」；插件自己调 settings.set 时允许存未声明的 key（隐藏值），值为 null 表示删除。
	/// 返回保存后的明文值。
	/// </summary>
	public PyDict SetSettings(string plugin, PyDict changes, bool fromUi)
	{
		PluginInstance p = Require(plugin);
		List<PyDict> specs = SettingsSpecs(plugin);
		PyDict plain = new PyDict();
		PyDict secrets = new PyDict();
		foreach (KeyValuePair<string, object> kv in changes ?? new PyDict())
		{
			string key = (kv.Key ?? "").Trim();
			if (key.Length == 0)
			{
				continue;
			}
			PyDict f = PluginSettingsSchema.FindField(specs, key);
			if (f == null)
			{
				if (fromUi)
				{
					throw new PluginRpcException("invalid_params", "没有这个设置项：" + key);
				}
				plain[key] = kv.Value;
				continue;
			}
			if (fromUi && Py.Truthy(f.Get("disabled")))
			{
				throw new PluginRpcException("invalid_params", key + " 当前不可修改");
			}
			bool password = Py.S(f.Get("type")) == "password";
			if (password && kv.Value is string mark && mark == PluginSettingsSchema.RedactedMark)
			{
				continue;
			}
			object v;
			try
			{
				v = (kv.Value == null) ? f.Get("default") : PluginSettingsSchema.Coerce(f, kv.Value);
			}
			catch (PluginSchemaException ex)
			{
				throw new PluginRpcException("invalid_params", ex.Message);
			}
			if (password)
			{
				secrets[key] = Py.S(v);
			}
			else
			{
				plain[key] = (kv.Value == null) ? null : v;
			}
		}
		if (plain.Count == 0 && secrets.Count == 0)
		{
			return SettingsValues(plugin);
		}
		if (plain.Count > 0)
		{
			State.Update(plugin, delegate(PluginRecord r)
			{
				r.Settings = r.Settings ?? new PyDict();
				foreach (KeyValuePair<string, object> kv2 in plain)
				{
					if (kv2.Value == null)
					{
						r.Settings.Remove(kv2.Key);
					}
					else
					{
						r.Settings[kv2.Key] = kv2.Value;
					}
				}
			});
		}
		if (secrets.Count > 0)
		{
			if (p.Secrets == null)
			{
				throw new PluginRpcException("unsupported", "插件没有密钥存储，不能保存 password 字段");
			}
			foreach (KeyValuePair<string, object> kv3 in secrets)
			{
				p.Secrets.Set(SettingsSecretPrefix + kv3.Key, Py.S(kv3.Value));
			}
		}
		PyDict values = SettingsValues(plugin);
		PyDict changed = new PyDict();
		foreach (string k in plain.Keys.Concat(secrets.Keys))
		{
			changed[k] = values.Get(k);
		}
		NotifyPluginUi(p, "plugin.settingsChanged", "settings.changed", PyDict.Of("changes", changed, "values", values, "source", fromUi ? "ui" : "plugin"));
		Bus.Emit("plugins.settings_changed", PyDict.Of("plugin", plugin, "keys", changed.Keys.Cast<object>().ToList()));
		return values;
	}

	/// <summary>设置界面里 type=button 的字段被点击。</summary>
	public void InvokeSettingsButton(string plugin, string key, string section)
	{
		PluginInstance p = Require(plugin);
		PyDict f = PluginSettingsSchema.FindAnyField(SettingsSpecs(plugin), key);
		if (f == null || Py.S(f.Get("type")) != "button")
		{
			throw new PluginRpcException("not_found", "没有这个设置按钮：" + key);
		}
		if (Py.Truthy(f.Get("disabled")))
		{
			return;
		}
		NotifyPluginUi(p, "plugin.settingsButton", "settings.button", PyDict.Of("key", key, "section", section ?? "", "values", SettingsValues(plugin)));
	}

	/// <summary>
	/// 设置页「插件设置」导航用：全部运行中插件登记的 settingsSection，按 <see cref="PluginSettingsMenu.OrderSections"/> 排好。
	/// 每项 {plugin, name, icon, section, values(已脱敏)}。
	/// </summary>
	public List<object> SettingsSectionRows()
	{
		List<(string plugin, PyDict spec)> raw;
		lock (_ui)
		{
			raw = _ui.Where((UiContribution u) => u.Kind == PluginSettingsMenu.SettingsSectionKind)
				.Select((UiContribution u) => (u.Plugin, u.Spec.Copy()))
				.ToList();
		}
		List<object> rows = new List<object>();
		Dictionary<string, PyDict> valuesCache = new Dictionary<string, PyDict>(StringComparer.Ordinal);
		foreach ((string plugin, PyDict spec) in PluginSettingsMenu.OrderSections(raw))
		{
			PluginInstance p = Get(plugin);
			if (p == null || p.State != "running")
			{
				continue;
			}
			if (!valuesCache.TryGetValue(plugin, out PyDict values))
			{
				valuesCache[plugin] = values = SettingsValuesForUi(plugin);
			}
			rows.Add(PyDict.Of("plugin", plugin, "name", Py.S(Py.Or(p.Manifest?.Name, plugin)), "icon", IconOf(p, Py.S(spec.Get("icon"))), "section", spec, "values", values));
		}
		return rows;
	}

	/// <summary>启动器设置页左侧「插件设置」导航项要不要出现（有运行中插件登记了 section）。</summary>
	public bool HasSettingsSections()
	{
		List<(string plugin, string kind)> kinds;
		lock (_ui)
		{
			kinds = _ui.Select((UiContribution u) => (u.Plugin, u.Kind)).ToList();
		}
		return PluginSettingsMenu.ShowSettingsNav(kinds.Where(((string plugin, string kind) k) => Get(k.plugin)?.State == "running").Select(((string plugin, string kind) k) => k.kind));
	}

	/// <summary>插件卡片「⋯ → 插件设置」要不要出现。</summary>
	public bool HasStandaloneSettings(string plugin)
	{
		PluginInstance p = Get(plugin);
		if (p == null)
		{
			return false;
		}
		List<(string plugin, string kind)> rows;
		lock (_ui)
		{
			rows = _ui.Where((UiContribution u) => u.Plugin == plugin).Select((UiContribution u) => (u.Plugin, u.Kind)).ToList();
		}
		return PluginSettingsMenu.ShowStandalone(plugin, State.Get(plugin)?.Enabled ?? false, p.State, rows);
	}

	private void NotifyPluginUi(PluginInstance p, string nodeMethod, string topic, PyDict data)
	{
		NodeHostProcess h = Host;
		if (p.IsNode && h != null && h.Running && p.State == "running")
		{
			try
			{
				PyDict prm = data.Copy();
				prm["id"] = p.Id;
				h.Peer.Notify(nodeMethod, prm);
			}
			catch (Exception ex)
			{
				Log(p.Id, "warn", nodeMethod + " 通知失败：" + Py.ExcStr(ex));
			}
		}
		if (p.IsDotnet)
		{
			Publish(topic, data, p.Id);
		}
	}
}
