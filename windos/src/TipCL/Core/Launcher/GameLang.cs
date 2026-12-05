// 启动游戏时的默认语言：界面是中文、且这个游戏目录还没选过语言时，把 options.txt 的 lang 设成简体中文。
// 只在「用户没选过」时写：options.txt 不存在，或存在但没有 lang: 行。绝不覆盖用户（或整合包）自己的选择。
// 开关：config.json 的 game_default_lang_auto（默认开，设置 → 游戏里可关）。
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

public static class GameLang
{
	public const string ConfigKey = "game_default_lang_auto";

	public static bool Enabled
	{
		get
		{
			try
			{
				object v = Config.CONFIG.Get(ConfigKey, true);
				return v == null || Py.Truthy(v);
			}
			catch (Exception)
			{
				return true;
			}
		}
	}

	/// <summary>需要时写入 lang；返回写入的语言代码，没写返回 null。</summary>
	public static string? EnsureDefault(string gameDir, PyDict? versionJson, string? uiLang)
	{
		if (!Enabled) return null;
		if (string.IsNullOrEmpty(gameDir)) return null;
		if (!(uiLang ?? "zh_CN").StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return null;
		string code = UsesLowerCaseLang(versionJson) ? "zh_cn" : "zh_CN";
		Directory.CreateDirectory(gameDir);
		string path = Path.Combine(gameDir, "options.txt");
		UTF8Encoding utf8 = new UTF8Encoding(false);
		if (!File.Exists(path))
		{
			File.WriteAllText(path, "lang:" + code + "\n", utf8);
			return code;
		}
		string text = File.ReadAllText(path, Encoding.UTF8);
		if (HasLang(text)) return null;
		string prefix = (text.Length > 0 && !text.EndsWith("\n", StringComparison.Ordinal)) ? "\n" : "";
		File.AppendAllText(path, prefix + "lang:" + code + "\n", utf8);
		return code;
	}

	public static bool HasLang(string optionsText)
	{
		return (optionsText ?? "").Split('\n').Any((string l) => l.TrimStart('\uFEFF').StartsWith("lang:", StringComparison.Ordinal));
	}

	private static readonly Regex Release = new Regex("^(\\d+)\\.(\\d+)", RegexOptions.Compiled);

	private static readonly Regex Snapshot = new Regex("^(\\d{2})w(\\d{2})[a-z]", RegexOptions.Compiled);

	/// <summary>1.11（快照 16w32a）起语言代码是小写 zh_cn，之前是 zh_CN。认不出的版本按新版处理。</summary>
	public static bool UsesLowerCaseLang(PyDict? vj)
	{
		if (vj == null) return true;
		string[] keys = new string[4] { "inheritsFrom", "assets", "clientVersion", "id" };
		foreach (string key in keys)
		{
			string raw = Py.Str(Py.Or(vj.Get(key), "")).Trim();
			if (raw.Length == 0) continue;
			bool? r = Classify(raw);
			if (r.HasValue) return r.Value;
		}
		return true;
	}

	/// <summary>true=小写，false=大写，null=认不出。</summary>
	public static bool? Classify(string version)
	{
		string v = (version ?? "").Trim().ToLowerInvariant();
		if (v == "legacy" || v == "pre-1.6") return false;
		Match m = Release.Match(v);
		if (m.Success)
		{
			int major = int.Parse(m.Groups[1].Value);
			int minor = int.Parse(m.Groups[2].Value);
			if (major != 1) return true;   // 26.x 这类新版本号
			return minor >= 11;
		}
		Match s = Snapshot.Match(v);
		if (s.Success)
		{
			int year = int.Parse(s.Groups[1].Value);
			int week = int.Parse(s.Groups[2].Value);
			return year > 16 || (year == 16 && week >= 32);
		}
		return null;
	}
}
