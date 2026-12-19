// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/Instances.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher;

public static class Instances
{
	public const string INSTANCE_META = ".instance.json";

	public const string JAVA_AUTO = "自动选择";

	// The automatic preference is stored independently of its UI label.
	// Older English clients also used the displayed value "Auto" on disk and over RPC.
	internal static string JavaPreferenceValue(object value)
	{
		string text = Py.S(value);
		return text is "" or "auto" or "Auto" or "default" ? JAVA_AUTO : text;
	}

	private const int _MAX_INSTANCE_NAME = 48;

	private static readonly Regex _ILLEGAL_NAME = new Regex("[\\\\/:*?\"<>|\\x00-\\x1f]");

	private static readonly HashSet<string> _WIN_RESERVED = new HashSet<string>(new string[4] { "CON", "PRN", "AUX", "NUL" }.Concat(Enumerable.Range(1, 9).Select(delegate(int i)
	{
		int num = i;
		return "COM" + num;
	})).Concat(Enumerable.Range(1, 9).Select(delegate(int i)
	{
		int num = i;
		return "LPT" + num;
	})));

	public static readonly string[] _STANDARD_DIRS = new string[18]
	{
		"mods", "config", "saves", "resourcepacks", "shaderpacks", "datapacks", "screenshots", "crash-reports", "logs", "options",
		"screenshots", "crash-reports", "logs", "options", "servers", "texturepacks", "versions", "libraries"
	};

	private static readonly Regex _NAME_OK = new Regex("\\A[^\\\\/:*?\"<>|]+\\z");

	public static string RootDir()
	{
		return Config.CONFIG.instances_dir;
	}

	public static string RootName()
	{
		string name = new PPath(RootDir()).Name;
		if (name.Length <= 0)
		{
			return ".minecraft";
		}
		return name;
	}

	public static bool SingleRootMode()
	{
		return LocalFs.IsFile(PPath.Join(RootDir(), ".instance.json"));
	}

	/// <summary>根目录自己的 versions/ 下是否已经有版本文件夹(含 &lt;id&gt;/&lt;id&gt;.json)。</summary>
	public static bool RootHasVersions()
	{
		try
		{
			string versions = Path.Combine(PPath.Abs(RootDir()), "versions");
			if (!Directory.Exists(versions))
			{
				return false;
			}
			foreach (string dir in Directory.EnumerateDirectories(versions))
			{
				string id = Path.GetFileName(dir);
				if (File.Exists(Path.Combine(dir, id + ".json")))
				{
					return true;
				}
			}
		}
		catch (System.Exception)
		{
		}
		return false;
	}

	public static List<object> ListLegacyInstances()
	{
		string text = RootDir();
		if (!LocalFs.IsDir(text))
		{
			return new List<object>();
		}
		List<string> list = new List<string>();
		foreach (string item in Directory.EnumerateDirectories(PPath.Abs(text)))
		{
			if (File.Exists(Path.Combine(item, ".instance.json")))
			{
				list.Add(Path.GetFileName(item));
			}
		}
		list.Sort(string.CompareOrdinal);
		return list.Cast<object>().ToList();
	}

	public static List<object> ListInstances()
	{
		using var serviceLease = Modules.Hold(Modules.Instances);
		return Modules.Discovery.Names(RootName(), ListLegacyInstances(), ExternalInstances.Names());
	}

	public static string EffectiveDefault()
	{
		// R36-F3:默认实例为空、或指向的目录已不在实例列表里(被删/改名)→ 回落到游戏根目录。
		// 绝不返回 "default" 之类的字面量名——那会去建一个名为 default 的子实例。
		string text = Py.SS(Config.CONFIG.Get("default_instance", ""));
		if (text.Length > 0)
		{
			foreach (object item in ListInstances())
			{
				if (Py.Str(item) == text)
				{
					return text;
				}
			}
		}
		return RootName();
	}

	public static string ResolveName(object name)
	{
		string text = Py.SS(name);
		if (text.Length == 0 || text == RootName())
		{
			return "";
		}
		if (ExternalInstances.Find(text) != null) return text;
		if (SingleRootMode() && !LocalFs.IsFile(PPath.Join(RootDir(), text, ".instance.json")))
		{
			return "";
		}
		return text;
	}

	public static string SanitizeInstanceName(object raw, string fallback = "游戏")
	{
		string input = _ILLEGAL_NAME.Replace(Py.SS(raw), "-");
		input = Py.Strip(Regex.Replace(input, "\\s+", " "), " .");
		if (input.Length == 0)
		{
			input = fallback;
		}
		if (input.Length > 48)
		{
			input = Py.RStrip(input.Substring(0, 48), " .");
		}
		if (_WIN_RESERVED.Contains(input.Split(new char[1] { '.' }, 2)[0].ToUpperInvariant()))
		{
			input = "游戏-" + input;
		}
		if (input.Length > 48)
		{
			input = Py.RStrip(input.Substring(0, 48), " .");
		}
		if (input.Length == 0)
		{
			input = fallback;
		}
		return input;
	}

	public static string UniqueInstanceName(object raw, string fallback = "游戏")
	{
		string text = SanitizeInstanceName(raw, fallback);
		HashSet<string> hashSet = new HashSet<string>(from x in ListInstances()
			select (string)x);
		string instances_dir = Config.CONFIG.instances_dir;
		string text2 = text;
		int num = 2;
		while (hashSet.Contains(text2) || LocalFs.Exists(PPath.Join(instances_dir, text2)))
		{
			string text3 = "-" + num;
			string text4 = text;
			int num2 = 48 - text3.Length;
			if (text4.Length > num2)
			{
				text4 = Py.RStrip(text4.Substring(0, num2), " .");
				if (text4.Length == 0)
				{
					text4 = fallback;
				}
			}
			text2 = text4 + text3;
			num++;
		}
		return text2;
	}

	public static string GetInstancePath(object name) => GetInstancePath(name, ExternalInstances.Find(name));

	internal static string GetInstancePath(object name, PyDict external)
	{
		PPath pPath = new PPath(Config.CONFIG.instances_dir).Resolve();
		if (!Py.Truthy(name) || Py.Str(name) == pPath.Name)
		{
			return pPath.ToString();
		}
		string text = Py.Str(name);
		if (text == "." || text == ".." || !_NAME_OK.IsMatch(text))
		{
			throw new InstanceError(Py.Fmt("非法实例名: {0!r}", name));
		}
		if (external != null) return Py.S(external.Get("root"));
		PPath pPath2 = (pPath / text).Resolve();
		if (!pPath2.Parent.Equals(pPath))
		{
			throw new InstanceError(Py.Fmt("非法实例名: {0!r}", name));
		}
		return pPath2.ToString();
	}

	public static Instance CreateUniqueInstance(object raw, string fallback = "游戏", PyDict meta = null)
	{
		// ResolveName is for existing instances: on a single-root profile an unknown
		// name resolves to the game root. Initialize the child before looking it up.
		return Instance.CreateCopy(UniqueInstanceName(raw, fallback), meta, static _ => { });
	}
}
