// PLUGIN-UI-EXT：.NET 插件的按钮挂载点（IPluginUi.RegisterAction/UpdateAction）与插件设置（IPluginSettings）。
// 全部经 PluginHostApi.Invoke 走与 Node 插件同一套实现；点击 / 值变化 / 设置按钮由 PluginManager.Publish(only=插件) 送到 Dispatch。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Plugins;

namespace TipCL.Core.Plugins;

internal sealed partial class DotNetPluginContext
{
	private readonly Dictionary<string, Action<PyDict>> _actionHandlers = new Dictionary<string, Action<PyDict>>(StringComparer.Ordinal);

	private readonly List<Action<PyDict>> _settingsHandlers = new List<Action<PyDict>>();

	private readonly Dictionary<string, List<Action<PyDict>>> _buttonHandlers = new Dictionary<string, List<Action<PyDict>>>(StringComparer.Ordinal);

	public IPluginSettings Settings => this;

	// ── 按钮挂载点 ──

	public IDisposable RegisterAction(PluginActionSpec spec, Action<PyDict> onClick)
	{
		if (spec == null || string.IsNullOrWhiteSpace(spec.Id))
		{
			throw new ArgumentException("PluginActionSpec.Id 不能为空");
		}
		string id = spec.Id.Trim();
		PyDict wire = PyDict.Of("id", id, "slot", spec.Slot ?? "", "label", spec.Label ?? "", "icon", spec.Icon ?? "", "tooltip", spec.Tooltip ?? "", "order", spec.Order, "enabled", spec.Enabled);
		if (!string.IsNullOrEmpty(spec.Badge))
		{
			wire["badge"] = spec.Badge;
		}
		Call("ui.actions.register", PyDict.Of("action", wire));
		if (onClick != null)
		{
			lock (_actionHandlers)
			{
				_actionHandlers[id] = onClick;
			}
		}
		return Track(delegate
		{
			lock (_actionHandlers)
			{
				if (onClick != null && _actionHandlers.TryGetValue(id, out Action<PyDict> cur) && cur == onClick)
				{
					_actionHandlers.Remove(id);
				}
			}
			try
			{
				Call("ui.actions.unregister", PyDict.Of("id", id));
			}
			catch (Exception)
			{
			}
		}, "action " + id);
	}

	public void UpdateAction(string id, IDictionary<string, object> patch)
	{
		Call("ui.actions.update", PyDict.Of("id", id ?? "", "patch", (patch == null) ? new PyDict() : (Py.Box(patch) as PyDict ?? new PyDict())));
	}

	// ── 插件设置 ──

	private static PyDict AsDict(object spec)
	{
		return spec switch
		{
			null => new PyDict(),
			PyDict d => d,
			IDictionary<string, object> m => Py.Box(m) as PyDict ?? new PyDict(),
			_ => throw new ArgumentException("设置 spec 必须是 PyDict 或 IDictionary<string, object>"),
		};
	}

	private IDisposable RegisterSettings(string kind, object spec)
	{
		PyDict s = AsDict(spec);
		Call("settings.register", PyDict.Of("kind", kind, "spec", s));
		string id = (kind == PluginSettingsMenu.SettingsPageKind) ? PluginSettingsSchema.PageId : Py.S(s.Get("id")).Trim();
		return Track(delegate
		{
			try
			{
				Call("settings.unregister", PyDict.Of("kind", kind, "id", id));
			}
			catch (Exception)
			{
			}
		}, "settings " + kind + " " + id);
	}

	IDisposable IPluginSettings.RegisterSection(object spec)
	{
		return RegisterSettings(PluginSettingsMenu.SettingsSectionKind, spec);
	}

	IDisposable IPluginSettings.RegisterPage(object spec)
	{
		return RegisterSettings(PluginSettingsMenu.SettingsPageKind, spec);
	}

	PyDict IPluginSettings.Get()
	{
		return (Call("settings.get", null) as PyDict) ?? new PyDict();
	}

	object IPluginSettings.Get(string key)
	{
		return Call("settings.get", PyDict.Of("key", key ?? ""));
	}

	PyDict IPluginSettings.Set(string key, object value)
	{
		return (Call("settings.set", PyDict.Of("key", key ?? "", "value", value)) as PyDict) ?? new PyDict();
	}

	PyDict IPluginSettings.Set(IDictionary<string, object> values)
	{
		return (Call("settings.set", PyDict.Of("values", AsDict(values))) as PyDict) ?? new PyDict();
	}

	IDisposable IPluginSettings.OnChange(Action<PyDict> handler)
	{
		lock (_settingsHandlers)
		{
			_settingsHandlers.Add(handler);
		}
		return Track(delegate
		{
			lock (_settingsHandlers)
			{
				_settingsHandlers.Remove(handler);
			}
		}, "settings.onChange");
	}

	IDisposable IPluginSettings.OnButton(string key, Action<PyDict> handler)
	{
		string k = key ?? "";
		lock (_buttonHandlers)
		{
			if (!_buttonHandlers.TryGetValue(k, out List<Action<PyDict>> list))
			{
				_buttonHandlers[k] = list = new List<Action<PyDict>>();
			}
			list.Add(handler);
		}
		return Track(delegate
		{
			lock (_buttonHandlers)
			{
				if (_buttonHandlers.TryGetValue(k, out List<Action<PyDict>> list))
				{
					list.Remove(handler);
				}
			}
		}, "settings.onButton " + k);
	}

	// ── 通知分发（异常隔离：只记日志） ──

	private void DispatchUiExt(string topic, object data)
	{
		if (!(data is PyDict d))
		{
			return;
		}
		List<Action<PyDict>> targets;
		PyDict arg = d;
		switch (topic)
		{
		case "action.invoke":
		{
			string id = Py.S(d.Get("id"));
			lock (_actionHandlers)
			{
				targets = _actionHandlers.TryGetValue(id, out Action<PyDict> h) ? new List<Action<PyDict>> { h } : new List<Action<PyDict>>();
			}
			arg = (d.Get("context") as PyDict) ?? new PyDict();
			break;
		}
		case "settings.changed":
			lock (_settingsHandlers)
			{
				targets = _settingsHandlers.ToList();
			}
			break;
		case "settings.button":
			lock (_buttonHandlers)
			{
				targets = _buttonHandlers.TryGetValue(Py.S(d.Get("key")), out List<Action<PyDict>> l) ? l.ToList() : new List<Action<PyDict>>();
			}
			break;
		default:
			return;
		}
		foreach (Action<PyDict> h2 in targets)
		{
			try
			{
				h2(arg);
			}
			catch (Exception ex)
			{
				_mgr.Log(_p.Id, "error", topic + " 处理出错：" + ex.Message);
			}
		}
	}
}
