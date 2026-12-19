// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/I18nCore.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System.Collections.Generic;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static class I18nCore
{
	public static readonly PyDict LANGUAGES = PyDict.Of("zh_CN", "简体中文", "en", "English");

	public const string _DEFAULT_LANG = "zh_CN";

	private static volatile string _current_lang = "zh_CN";

	private static Dictionary<string, PyDict> _strings = new Dictionary<string, PyDict>();

	private static readonly List<string> _order = new List<string>();

	private static volatile bool _loaded;

	private static readonly object _lock = new object();

	public static string CurrentLang
	{
		get
		{
			return _current_lang;
		}
		set
		{
			_current_lang = value;
		}
	}

	private static void LoadStrings()
	{
		Dictionary<string, PyDict> dictionary = new Dictionary<string, PyDict>();
		_order.Clear();
		foreach (string item in CoreResources.ListDir("locales"))
		{
			if (!item.EndsWith(".json"))
			{
				continue;
			}
			string text = item.Substring(0, item.Length - 5);
			try
			{
				if (PyJson.Loads(CoreResources.ReadText("locales/" + item)) is PyDict value)
				{
					dictionary[text] = value;
					_order.Add(text);
				}
			}
			catch (PyException)
			{
			}
		}
		if (!dictionary.ContainsKey("zh_CN"))
		{
			dictionary["zh_CN"] = new PyDict();
			_order.Add("zh_CN");
		}
		if (!dictionary.ContainsKey("en"))
		{
			dictionary["en"] = new PyDict();
			_order.Add("en");
		}
		_strings = dictionary;
		_loaded = true;
	}

	private static void Ensure()
	{
		if (_loaded)
		{
			return;
		}
		lock (_lock)
		{
			if (!_loaded)
			{
				LoadStrings();
			}
		}
	}

	// Catalog parsing needs the installed resource tables independent of any selectable UI plan.
	internal static string[] CatalogLanguages()
	{
		Ensure();
		lock (_lock) return _order.ToArray();
	}

	public static PyDict AvailableLanguages()
	{
		var result = new PyDict();
		foreach (string code in LanguagePlan.Current(CompositionHost.Current).Order(CatalogLanguages()))
			result[code] = LANGUAGES.Get(code, code);
		return result;
	}

	public static string CurrentLanguage()
	{
		return _current_lang;
	}

	public static string NormalizeSelection(object lang)
	{
		Ensure();
		var plan = LanguagePlan.Current(CompositionHost.Current);
		if (!plan.Available) throw new ValueError("Language selection is unavailable.");
		return plan.Resolve(Py.AsStr(Py.Or(lang, ""), "strip"), _strings.ContainsKey);
	}

	public static void SetLanguage(object lang)
	{
		using var lease = CompositionHost.Current.Acquire(LanguagePlan.Capability);
		string code = NormalizeSelection(lang);
		var config = Config.CONFIG;
		lock (config._lock)
		{
			// The editor and restart prompt must only see a confirmed locale.
			var next = config.data.Copy();
			next["language"] = code;
			Utils.WriteJson(Config.CONFIG_FILE, next, allowDirectWrite: false);
			config.data = next;
			config.revision++;
			_current_lang = code;
		}
	}

	public static void InitLanguage(string requested = null)
	{
		Ensure();
		var host = CompositionHost.Current;
		using var lease = host.Acquire(LanguagePlan.Capability);
		var plan = LanguagePlan.Current(host);
		string code = plan.Resolve(requested ?? Py.S(Config.CONFIG.Get("language", "")), _strings.ContainsKey);
		// Do not persist temporary overrides or replace a saved preference while its provider is pending.
		if (requested == null && plan.Available)
		{
			Config.CONFIG.Set("language", code);
			Config.CONFIG.Save();
		}
		_current_lang = code.Length == 0 ? _DEFAULT_LANG : code;
	}

	private static object Lookup(string key, string lang, LanguagePlan plan = null)
	{
		Ensure();
		if (lang == null) return null;
		if (_strings.TryGetValue(lang, out var table) && table.TryGetValue(key, out var direct)) return direct;
		if (lang == "zh_CN" || lang == "en") return null;
		plan ??= LanguagePlan.Current(CompositionHost.Current);
		string fallback = (table == null ? plan.Alias(lang) : null) ?? plan.Fallback(lang);
		return fallback != null && _strings.TryGetValue(fallback, out table) && table.TryGetValue(key, out var value)
			? value : null;
	}

	public static string Tr(string key, string lang = null, string dflt = null)
	{
		if (lang == null)
		{
			lang = CurrentLanguage();
		}
		object obj = Lookup(key, lang);
		if (obj != null)
		{
			return (obj as string) ?? Py.Str(obj);
		}
		return dflt ?? key;
	}

	public static object TrAny(object key, object lang)
	{
		if (key is PyDict || key is List<object>)
		{
			throw new TypeError("unhashable type: '" + Py.TypeName(key) + "'");
		}
		if (lang is PyDict || lang is List<object>)
		{
			throw new TypeError("unhashable type: '" + Py.TypeName(lang) + "'");
		}
		string lang2 = ((lang == null) ? CurrentLanguage() : ((lang as string) ?? ("\0" + Py.Repr(lang))));
		if (!(key is string text))
		{
			return key;
		}
		var plan = LanguagePlan.Current(CompositionHost.Current);
		if (!plan.Available) throw new ValueError("Language preview is unavailable.");
		return Lookup(text, lang2, plan) ?? text;
	}

	public static void AddTranslations(string lang, PyDict mapping)
	{
		Ensure();
		lock (_lock)
		{
			if (!_strings.ContainsKey(lang))
			{
				_strings[lang] = new PyDict();
				_order.Add(lang);
			}
			_strings[lang].Update(mapping);
		}
	}

	public static void SaveTranslations(string lang)
	{
		Ensure();
		if (_strings.ContainsKey(lang))
		{
			Utils.WriteJson(PPath.Join(Utils.ROOT, "mclauncher", "locales", lang + ".json"), _strings[lang]);
		}
	}

	internal static void Reload()
	{
		lock (_lock)
		{
			_loaded = false;
			LoadStrings();
		}
	}
}
