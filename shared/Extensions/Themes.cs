using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public static class Themes
{
	public const string THEMES_DIR = "themes";

	public const string THEME_EXT = ".json";

	private static IDisposable Begin(out AppearancePlan plan)
	{
		var host = CompositionHost.Current;
		var lease = host.Acquire(AppearancePlan.Capability);
		plan = AppearancePlan.Current(host);
		if (plan.Available) return lease;
		lease.Dispose();
		throw new ValueError(I18nCore.Tr("区块不可用"));
	}

	private static string _themes_dir()
	{
		string text = PPath.Join(Utils.ROOT, "themes");
		Directory.CreateDirectory(PPath.Abs(text));
		return text;
	}

	private static string _theme_path(object name)
	{
		return PPath.Join(_themes_dir(), _sanitize(name) + ".json");
	}

	public static bool IsAlnum(string s, int i)
	{
		UnicodeCategory unicodeCategory = CharUnicodeInfo.GetUnicodeCategory(s, i);
		if ((uint)unicodeCategory <= 4u || (uint)(unicodeCategory - 8) <= 2u)
		{
			return true;
		}
		return false;
	}

	public static string _sanitize(object name)
	{
		string text = Py.AsStr(name, "__iter__");
		StringBuilder stringBuilder = new StringBuilder();
		int num;
		for (num = 0; num < text.Length; num++)
		{
			int num2 = ((!char.IsHighSurrogate(text[num]) || num + 1 >= text.Length || !char.IsLowSurrogate(text[num + 1])) ? 1 : 2);
			char value = text[num];
			if (IsAlnum(text, num) || (num2 == 1 && " _-".IndexOf(value) >= 0))
			{
				stringBuilder.Append(text, num, num2);
			}
			else
			{
				stringBuilder.Append('_');
			}
			num += num2 - 1;
		}
		string text2 = Py.Strip(stringBuilder.ToString());
		if (text2.Length <= 0)
		{
			return "untitled";
		}
		return text2;
	}

	private static PyDict _current_theme()
	{
		LauncherConfig cONFIG = Config.CONFIG;
		return PyDict.Of("name", "当前主题", "theme_color", cONFIG.Get("theme_color", "#2E9B6B"), "ui_dark", Py.Truthy(cONFIG.Get("ui_dark", false)), "ui_background", cONFIG.Get("ui_background", ""), "ui_sidebar_opacity", cONFIG.Get("ui_sidebar_opacity", 100L), "ui_background_blur", cONFIG.Get("ui_background_blur", 0L), "ui_background_dim", cONFIG.Get("ui_background_dim", 0L), "ui_background_folder", cONFIG.Get("ui_background_folder", ""), "ui_background_shuffle", cONFIG.Get("ui_background_shuffle", false), "ui_background_interval", cONFIG.Get("ui_background_interval", 10L), "ui_bg_preset", cONFIG.Get("ui_bg_preset", "default"), "window_mode", cONFIG.Get("window_mode", "window"), "custom_homepage", cONFIG.Get("custom_homepage", ""), "homepage_mode", cONFIG.Get("homepage_mode", "news"));
	}

	public static List<object> ListThemes()
	{
		using var lease = Begin(out var plan);
		string text = _themes_dir();
		List<object> list = new List<object>();
		if (!LocalFs.IsDir(text))
		{
			return list;
		}
		foreach (string item in LocalFs.SortedChildren(text))
		{
			PPath pPath = new PPath(item);
			if (pPath.Suffix.Equals(".json", StringComparison.OrdinalIgnoreCase) && Utils.ReadJson(item) is PyDict pyDict)
			{
				list.Add(PyDict.Of("name", pyDict.Get("name") as string ?? pPath.Stem, "file", pPath.Name,
					"theme_color", pyDict.Get("theme_color") as string ?? "#2E9B6B", "ui_dark", Py.Truthy(pyDict.Get("ui_dark"))));
			}
		}
		return plan.Order(list);
	}

	public static PyDict SaveTheme(object name)
	{
		using var lease = Begin(out var plan);
		PyDict pyDict = plan.Project(_current_theme());
		pyDict["name"] = name;
		Utils.WriteJson(_theme_path(name), pyDict);
		return pyDict;
	}

	private static PyDict ReadPackage(AppearancePlan plan, string path, string name)
	{
		if (!LocalFs.IsFile(path)) throw new FileNotFoundError("主题包不存在: " + name);
		if (Utils.ReadJson(path) is not PyDict data) throw new ValueError("主题包数据损坏: " + name);
		var fields = plan.Project(data);
		if (fields.Count == 0) throw new ValueError(I18nCore.Tr("文件不是有效的主题包"));
		fields["name"] = data.Get("name") is string title && !string.IsNullOrWhiteSpace(title) ? title : name;
		return fields;
	}

	public static object LoadTheme(object name)
	{
		using var lease = Begin(out var plan);
		var package = ReadPackage(plan, _theme_path(name), Py.Str(name));
		var changes = package.Copy();
		changes.Remove("name");
		var config = Config.CONFIG;
		lock (config._lock)
		{
			RecordBackgroundChange(config, changes);
			// Applying a saved theme must not publish changes when its write fails.
			var next = config.data.Copy();
			next.Update(changes);
#if NETFRAMEWORK
			Utils.WriteJson(Config.CONFIG_FILE, next);
#else
			Utils.WriteJson(Config.CONFIG_FILE, next, allowDirectWrite: false);
#endif
			config.data = next;
			config.revision++;
		}
		return package;
	}

	// Both preference saves and theme application record the prior pair under the settings lock.
	internal static void RecordBackgroundChange(LauncherConfig config, PyDict changes)
	{
		if (!changes.ContainsKey("ui_background") && !changes.ContainsKey("ui_background_folder")) return;
		string image = Py.S(config.Get("ui_background"));
		string folder = Py.S(config.Get("ui_background_folder"));
		if (Py.S(changes.Get("ui_background", image)) == image && Py.S(changes.Get("ui_background_folder", folder)) == folder) return;
		var history = Config.PushBackgroundHistory(image, folder);
		changes["ui_background_history"] = history.images;
		changes["ui_background_folder_history"] = history.folders;
	}

	public static void DeleteTheme(object name)
	{
		using var lease = Begin(out _);
		string text = _theme_path(name);
		if (LocalFs.IsFile(text))
		{
			File.Delete(PPath.Abs(text));
		}
	}

	public static void Copy2(string src, string dst)
	{
		string text = PPath.Abs(dst);
		if (Directory.Exists(text))
		{
			text = Path.Combine(text, new PPath(src).Name);
		}
		File.Copy(PPath.Abs(src), text, overwrite: true);
		try
		{
			File.SetLastWriteTimeUtc(text, File.GetLastWriteTimeUtc(PPath.Abs(src)));
		}
		catch (IOException)
		{
		}
	}

	public static string ExportTheme(object name, object dest)
	{
		using var lease = Begin(out var plan);
		string src = _theme_path(name);
		var package = ReadPackage(plan, src, Py.Str(name));
		string target = PPath.Norm(Py.AsStr(dest, "__fspath__"));
		string path = LocalFs.IsDir(target) ? PPath.Join(target, new PPath(src).Name) : target;
		if (string.Equals(PPath.Abs(src), PPath.Abs(path), Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
			throw new IOException(I18nCore.Tr("请选择其他位置"));
		Utils.WriteJson(path, package);
		return target;
	}

	public static string ImportTheme(object path)
	{
		using var lease = Begin(out var plan);
		string src = PPath.Norm(Py.AsStr(path, "__fspath__"));
		var package = ReadPackage(plan, src, new PPath(src).Stem);
		string name = (string)package["name"];
		string target = _theme_path(name);
		if (!string.Equals(PPath.Abs(src), PPath.Abs(target), Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
			Utils.WriteJson(target, package);
		return name;
	}
}
