// 插件界面扩展（PLUGIN-UI-EXT）在 Linux/macOS 版 PluginHost 侧的部分 —— 与 Windows 版
// windos/src/TipCL/Core/Plugins/PluginManager.UiExt.cs 逐项对齐（同名同语义，存储换成本版的 PluginStateStore / SecretStore）：
//   · 按钮：kind=action 的规整（老写法没写 slot/where 的落到 layout）；运行时 ui.actions.* 在 PluginActions；
//   · 插件设置：kind=settingsSection / settingsPage 的登记、取值、保存、按钮点击、显示条件。
// i18n:ignore-file —— 本文件的中文只有回给插件的 RPC 错误与插件日志（[host] …），不是界面文案。
// 规整与校验全部走 PluginUiExt.cs（PluginSlots / PluginSettingsSchema / PluginSettingsMenu，两版同一份），这里只管存取和通知。
// 设置值存 plugins.json 的 PluginRecord.Settings；password 字段例外，存插件自己的 SecretStore（名字 settings:<key>），
// plugins.json 里不落明文。通知走定向事件 settings.changed / settings.button（host-plugin.mjs 转成 ctx.settings 的回调）。
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Plugins;

public sealed partial class PluginHost
{
	private const string SettingsSecretPrefix = "settings:";

	/// <summary>插件设置值变化（plugin id）。界面据此刷新已打开的设置表单。</summary>
	public event Action<string> SettingsChanged;

	public static bool IsSettingsKind(string kind)
	{
		return kind == PluginSettingsMenu.SettingsSectionKind || kind == PluginSettingsMenu.SettingsPageKind;
	}

	/// <summary>
	/// 登记前的规整：action → <see cref="PluginSlots.NormalizeButton"/>（没写 slot/where 的落到 layout，只能被布局编辑器引用），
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

	/// <summary>manifest 静态声明的规整：坏的条目跳过并记日志（插件仍然能跑，只是那一项不显示）。</summary>
	private PyDict TryNormalizeManifestSpec(string plugin, string kind, PyDict spec)
	{
		try
		{
			return NormalizeUiSpec(kind, spec);
		}
		catch (PluginRpcException ex)
		{
			AppendLog(plugin, "[host] manifest 里的 " + kind + " 无效，已忽略：" + ex.Message);
			return null;
		}
	}

	// ───────────────────────────── 设置（settingsSection / settingsPage） ─────────────────────────────

	/// <summary>插件已登记的设置 spec（manifest + 运行时，已规整；运行时同 id 覆盖 manifest）。kind 为空 = section 与 page 都要。</summary>
	public List<PyDict> SettingsSpecs(string plugin, string kind = null)
	{
		Dictionary<string, PyDict> byKey = new Dictionary<string, PyDict>(StringComparer.Ordinal);
		PluginManifest m = Info(plugin)?.Manifest;
		if (m != null)
		{
			foreach ((string k, PyDict spec) one in m.UiContributions)
			{
				if (IsSettingsKind(one.k) && (kind == null || one.k == kind))
				{
					PyDict n = TryNormalizeManifestSpec(plugin, one.k, one.spec);
					if (n != null)
					{
						byKey[one.k + "\n" + Py.S(n.Get("id"))] = n;
					}
				}
			}
		}
		lock (_uiLock)
		{
			if (_uiRuntime.TryGetValue(plugin ?? "", out List<(string kind, PyDict spec)> regs))
			{
				foreach ((string kind, PyDict spec) one in regs)
				{
					if (IsSettingsKind(one.kind) && (kind == null || one.kind == kind))
					{
						byKey[one.kind + "\n" + Py.S(one.spec.Get("id"))] = one.spec.Copy();
					}
				}
			}
		}
		return byKey.Values.ToList();
	}

	/// <summary>当前设置值（明文，给插件自己）：默认值 ← plugins.json 已存值 ← SecretStore 里的 password 字段。</summary>
	public PyDict SettingsValues(string plugin)
	{
		List<PyDict> specs = SettingsSpecs(plugin);
		PyDict stored = _store.Get(plugin)?.Settings?.Copy() ?? new PyDict();
		foreach (PyDict f in specs.SelectMany(PluginSettingsSchema.FieldsOf))
		{
			if (Py.S(f.Get("type")) == "password")
			{
				string key = Py.S(f.Get("key"));
				string secret = TryGetSecret(plugin, SettingsSecretPrefix + key);
				if (secret != null)
				{
					stored[key] = secret;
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

	private string TryGetSecret(string plugin, string name)
	{
		try
		{
			return Runtime.SecretsFor(plugin)?.Get(name);
		}
		catch (Exception ex)
		{
			AppendLog(plugin, "[host] 读取设置密钥失败：" + Py.ExcStr(ex));
			return null;
		}
	}

	/// <summary>
	/// 保存设置值。<paramref name="fromUi"/>=true（设置界面）时 key 必须是已声明的有值字段，disabled 字段不许改，
	/// password 收到占位值视为「不修改」；插件自己调 settings.set 时允许存未声明的 key（隐藏值），值为 null 表示删除 / 恢复默认。
	/// 返回保存后的明文值。
	/// </summary>
	public PyDict SetSettings(string plugin, PyDict changes, bool fromUi)
	{
		if (Info(plugin) == null)
		{
			throw new PluginRpcException("not_found", "插件不存在：" + plugin);
		}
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
			_store.Update(plugin, delegate (PluginRecord r)
			{
				r.Settings ??= new PyDict();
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
			SecretStore store = Runtime.SecretsFor(plugin) ?? throw new PluginRpcException("unsupported", "插件没有密钥存储，不能保存 password 字段");
			foreach (KeyValuePair<string, object> kv3 in secrets)
			{
				string s = Py.S(kv3.Value);
				store.Set(SettingsSecretPrefix + kv3.Key, s.Length == 0 ? null : s);
			}
		}
		PyDict values = SettingsValues(plugin);
		PyDict changed = new PyDict();
		foreach (string k in plain.Keys.Concat(secrets.Keys))
		{
			changed[k] = values.Get(k);
		}
		NotifySettings(plugin, "settings.changed", PyDict.Of("changes", changed, "values", values, "source", fromUi ? "ui" : "plugin"));
		try
		{
			SettingsChanged?.Invoke(plugin);
		}
		catch (Exception)
		{
		}
		return values;
	}

	/// <summary>设置界面里 type=button 的字段被点击。</summary>
	public void InvokeSettingsButton(string plugin, string key, string section)
	{
		PyDict f = PluginSettingsSchema.FindAnyField(SettingsSpecs(plugin), key);
		if (f == null || Py.S(f.Get("type")) != "button")
		{
			throw new PluginRpcException("not_found", "没有这个设置按钮：" + key);
		}
		if (Py.Truthy(f.Get("disabled")))
		{
			return;
		}
		NotifySettings(plugin, "settings.button", PyDict.Of("key", key, "section", section ?? "", "values", SettingsValues(plugin)));
	}

	/// <summary>
	/// 设置页「插件设置」用：全部运行中插件登记的 settingsSection，按 <see cref="PluginSettingsMenu.OrderSections"/> 排好。
	/// 每项 {plugin, name, section, values(已脱敏)}（与 WPF plugins_settings_sections 同形状）。
	/// </summary>
	public List<PyDict> SettingsSectionRows()
	{
		List<(string plugin, PyDict spec)> raw = new List<(string plugin, PyDict spec)>();
		foreach (PluginInstanceInfo info in Discover())
		{
			if (info.State != "running")
			{
				continue;
			}
			foreach (PyDict spec in SettingsSpecs(info.Id, PluginSettingsMenu.SettingsSectionKind))
			{
				raw.Add((info.Id, spec));
			}
		}
		List<PyDict> rows = new List<PyDict>();
		Dictionary<string, PyDict> valuesCache = new Dictionary<string, PyDict>(StringComparer.Ordinal);
		foreach ((string plugin, PyDict spec) in PluginSettingsMenu.OrderSections(raw))
		{
			if (!valuesCache.TryGetValue(plugin, out PyDict values))
			{
				valuesCache[plugin] = values = SettingsValuesForUi(plugin);
			}
			rows.Add(PyDict.Of("plugin", plugin, "name", Py.S(Py.Or(Info(plugin)?.Manifest?.Name, plugin)), "section", spec, "values", values));
		}
		return rows;
	}

	/// <summary>独立设置窗口用：{plugin, name, page, values(已脱敏)}；插件没在跑或没注册 settingsPage 返回 null。</summary>
	public PyDict SettingsPage(string plugin)
	{
		if (!HasStandaloneSettings(plugin))
		{
			return null;
		}
		PyDict page = SettingsSpecs(plugin, PluginSettingsMenu.SettingsPageKind).FirstOrDefault();
		if (page == null)
		{
			return null;
		}
		return PyDict.Of("plugin", plugin, "name", Py.S(Py.Or(Info(plugin)?.Manifest?.Name, plugin)), "page", page, "values", SettingsValuesForUi(plugin));
	}

	/// <summary>启动器设置页「插件设置」导航项要不要出现（有运行中插件登记了 section）。</summary>
	public bool HasSettingsSections()
	{
		List<string> kinds = new List<string>();
		foreach (PluginInstanceInfo info in Discover())
		{
			if (info.State == "running")
			{
				kinds.AddRange(SettingsSpecs(info.Id).Select((PyDict s) => SpecKind(s)));
			}
		}
		return PluginSettingsMenu.ShowSettingsNav(kinds);
	}

	/// <summary>插件卡片「⋯ → 插件设置」要不要出现。</summary>
	public bool HasStandaloneSettings(string plugin)
	{
		PluginInstanceInfo info = Info(plugin);
		if (info == null)
		{
			return false;
		}
		List<(string plugin, string kind)> rows = SettingsSpecs(plugin).Select((PyDict s) => (plugin, SpecKind(s))).ToList();
		return PluginSettingsMenu.ShowStandalone(plugin, info.Enabled, info.State, rows);
	}

	// page 的 id 固定是 PluginSettingsSchema.PageId（"main"），section 没有这个保留 id —— 用它区分两种 spec。
	private static string SpecKind(PyDict spec)
	{
		return (Py.S(spec.Get("id")) == PluginSettingsSchema.PageId && spec.Get("sections") is System.Collections.IList)
			? PluginSettingsMenu.SettingsPageKind
			: PluginSettingsMenu.SettingsSectionKind;
	}

	/// <summary>插件发来的 settings.* 请求（PluginRuntime.OnSettingsRequest）。</summary>
	private object OnSettingsRequest(string plugin, string method, PyDict prm)
	{
		prm ??= new PyDict();
		switch (method)
		{
		case "settings.register":
		{
			string kind = Py.S(prm.Get("kind"));
			if (!IsSettingsKind(kind))
			{
				throw new PluginRpcException("invalid_params", "kind 只能是 settingsSection / settingsPage");
			}
			OnRuntimeUiRegister(plugin, kind, (prm.Get("spec") as PyDict) ?? new PyDict());
			return SettingsValues(plugin);
		}
		case "settings.unregister":
		{
			string kind = Py.S(prm.Get("kind"));
			if (!IsSettingsKind(kind))
			{
				throw new PluginRpcException("invalid_params", "kind 只能是 settingsSection / settingsPage");
			}
			string id = (kind == PluginSettingsMenu.SettingsPageKind) ? PluginSettingsSchema.PageId : Py.S(prm.Get("id")).Trim();
			OnRuntimeUiUnregister(plugin, kind, id);
			return null;
		}
		case "settings.get":
		{
			PyDict all = SettingsValues(plugin);
			string key = Py.S(prm.Get("key"));
			return (key.Length == 0) ? all : all.Get(key);
		}
		case "settings.set":
		{
			PyDict changes = prm.Get("values") as PyDict;
			if (changes == null)
			{
				string key = Py.S(prm.Get("key")).Trim();
				if (key.Length == 0)
				{
					throw new PluginRpcException("invalid_params", "缺少 key 或 values");
				}
				changes = PyDict.Of(key, prm.Get("value"));
			}
			return SetSettings(plugin, changes, fromUi: false);
		}
		default:
			throw new PluginRpcException("method_not_found", method);
		}
	}

	private void NotifySettings(string plugin, string topic, PyDict data)
	{
		if (!IsRunning(plugin))
		{
			return;
		}
		try
		{
			Runtime.EmitToPlugins(topic, data, new List<string> { plugin });
		}
		catch (Exception ex)
		{
			AppendLog(plugin, "[host] " + topic + " 通知失败：" + Py.ExcStr(ex));
		}
	}
}
