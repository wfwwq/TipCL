// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/Java.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TipCL.Core.Launcher;

public static class Java
{
	public static readonly PyDict JAVA_VENDORS = PyDict.Of("adoptium", "Adoptium Temurin", "zulu", "Azul Zulu", "microsoft", "Microsoft OpenJDK");

	public static readonly string[] RUNTIME_MANIFEST_URLS = new string[2] { "https://piston-meta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json", "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json" };

	public const long RUNTIME_MANIFEST_TTL = 86400L;

	public const string ADOPTIUM_BINARY_URL = "https://api.adoptium.net/v3/binary/latest/{major}/ga/{os}/{arch}/jre/hotspot/normal/eclipse";

	public static readonly string PLATFORM_KEY = _PlatformKey();

	private static readonly Dictionary<string, long> _MAJOR_CACHE = new Dictionary<string, long>();

	private static readonly object _MAJOR_LOCK = new object();

	private static double _SYS_JAVA_T;

	private static List<object> _SYS_JAVA_DATA;

	private static readonly object _SYS_JAVA_LOCK = new object();

	public static Func<string, string> VersionOutputHook;

	private static readonly Regex _VER_RE = new Regex(@"version ""([0-9]+(?:\.[0-9]+)*)(?:[-_][a-zA-Z0-9][^""\s]*|\+[0-9][^""\s]*)?""", RegexOptions.CultureInvariant);

	private static readonly string[] _JAVA_HINTS = new string[17]
	{
		"java", "jdk", "jre", "zulu", "jbr", "temurin", "adoptium", "corretto", "graal", "semeru",
		"bellsoft", "liberica", "dragonwell", "openjdk", "ojdkbuild", "sapmachine", "konajdk"
	};

	public const double SCAN_BUDGET_SEC = 8.0;

	private static double _scan_deadline = double.MaxValue;

	private static readonly string[] _VENDOR_WRAPPERS = new string[10] { "microsoft", "eclipse adoptium", "eclipse foundation", "bellsoft", "liberica", "amazon corretto", "semeru", "sapmachine", "graalvm", "jetbrains" };

	public static List<object> JavaVendorList()
	{
		return JAVA_VENDORS.Keys.Cast<object>().ToList();
	}

	public static string JavaVendorLabel(object vendor)
	{
		string key = Py.Lower(Py.S(vendor));
		if (!JAVA_VENDORS.ContainsKey(key))
		{
			return Py.Str(Py.Or(vendor, "adoptium"));
		}
		return (string)JAVA_VENDORS[key];
	}

	private static string _PlatformKey()
	{
		string oS_NAME = Utils.OS_NAME;
		string aRCH = Utils.ARCH;
		switch (oS_NAME)
		{
		case "windows":
			if (!(aRCH == "x64") && !(aRCH == "arm64"))
			{
				return "windows-x86";
			}
			return "windows-" + aRCH;
		case "linux":
			return aRCH switch
			{
				"arm64" => "linux-arm64", 
				"x86" => "linux-i386", 
				"x64" => "linux", 
				_ => "linux", 
			};
		case "osx":
			if (!(aRCH == "arm64"))
			{
				return "osx";
			}
			return "osx-arm64";
		default:
			return "linux";
		}
	}

	private static string Pick(string key, params string[] kv)
	{
		for (int i = 0; i + 1 < kv.Length; i += 2)
		{
			if (kv[i] == key)
			{
				return kv[i + 1];
			}
		}
		throw new KeyError(Py.ReprStr(key));
	}

	private static string _AdoptiumOs()
	{
		return Pick(Utils.OS_NAME, "windows", "windows", "osx", "mac", "linux", "linux");
	}

	private static string _AdoptiumArch(string arch = null)
	{
		return Pick(arch ?? Utils.ARCH, "x64", "x64", "x86", "x86", "arm64", "aarch64");
	}

	public static long AdoptiumMajor(long major)
	{
		if (major <= 8)
		{
			return 8L;
		}
		if (major <= 11)
		{
			return 11L;
		}
		if (major <= 17)
		{
			return 17L;
		}
		return major <= 21 ? 21L : Math.Max(25L, major);
	}

	public static string JavaVersionOutput(object java_exe)
	{
		if (!Py.Truthy(java_exe))
		{
			return "";
		}
		Func<string, string> versionOutputHook = VersionOutputHook;
		if (versionOutputHook != null)
		{
			return versionOutputHook(Py.Str(java_exe));
		}
		try
		{
			ProcessStartInfo processStartInfo = new ProcessStartInfo
			{
				FileName = Utils.AbsPath(Py.Str(java_exe)),
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				WorkingDirectory = Utils.AbsPath(Utils.ROOT)
			};
			processStartInfo.Arguments = "-version";
			Process proc = Process.Start(processStartInfo);
			try
			{
				try
				{
					proc.StandardInput.Close();
				}
				catch (Exception)
				{
				}
				MemoryStream outMs = new MemoryStream();
				MemoryStream errMs = new MemoryStream();
				Thread thread = new Thread((ThreadStart)delegate
				{
					try
					{
						proc.StandardOutput.BaseStream.CopyTo(outMs);
					}
					catch (Exception)
					{
					}
				})
				{
					IsBackground = true
				};
				Thread thread2 = new Thread((ThreadStart)delegate
				{
					try
					{
						proc.StandardError.BaseStream.CopyTo(errMs);
					}
					catch (Exception)
					{
					}
				})
				{
					IsBackground = true
				};
				thread.Start();
				thread2.Start();
				if (!proc.WaitForExit(6000))
				{
					try
					{
						proc.Kill();
					}
					catch (Exception)
					{
					}
					return "";
				}
				thread.Join(2000);
				thread2.Join(2000);
				byte[] bytes = errMs.ToArray().Concat(outMs.ToArray()).ToArray();
				string text = Encoding.UTF8.GetString(bytes);
				if (!Py.Lower(text).Contains("version"))
				{
					text = Gbk().GetString(bytes);
				}
				return text;
			}
			finally
			{
				if (proc != null)
				{
					((IDisposable)proc).Dispose();
				}
			}
		}
		catch (Exception)
		{
			return "";
		}
	}

	internal static Encoding Gbk()
	{
		try
		{
			return Encoding.GetEncoding(936);
		}
		catch (Exception)
		{
			return Encoding.UTF8;
		}
	}

	public static long? GetJavaMajor(object java_exe)
	{
		string key = Py.Str(java_exe);
		lock (_MAJOR_LOCK)
		{
			if (_MAJOR_CACHE.TryGetValue(key, out var value))
			{
				return value;
			}
		}
		string input = JavaVersionOutput(java_exe);
		Match match = _VER_RE.Match(input);
		if (!match.Success)
		{
			return null;
		}
		string value2 = match.Groups[1].Value;
		long value3;
		try
		{
			string[] array = value2.Split('.');
			if (value2.StartsWith("1."))
			{
				if (array.Length < 2)
				{
					return null;
				}
				value3 = Py.Int(array[1]);
			}
			else
			{
				value3 = Py.Int(array[0]);
			}
		}
		catch (ValueError)
		{
			return null;
		}
		catch (TypeError)
		{
			return null;
		}
		lock (_MAJOR_LOCK)
		{
			_MAJOR_CACHE[key] = value3;
		}
		return value3;
	}

	public static void ResetCaches()
	{
		lock (_MAJOR_LOCK)
		{
			_MAJOR_CACHE.Clear();
		}
		lock (_SYS_JAVA_LOCK)
		{
			_SYS_JAVA_DATA = null;
			_SYS_JAVA_T = 0.0;
		}
	}

	private static object MajorObj(long? m)
	{
		if (!m.HasValue)
		{
			return null;
		}
		return m.Value;
	}

	public static bool JavaUsableFor(PyDict version_json, object java_exe)
	{
		if (!Py.Truthy(java_exe))
		{
			return false;
		}
		try
		{
			if (!new PPath(Py.Str(java_exe)).IsFile())
			{
				return false;
			}
		}
		catch (Exception)
		{
			return false;
		}
		long num = RequiredJavaMajor(version_json);
		long? javaMajor = GetJavaMajor(java_exe);
		if (javaMajor.HasValue)
		{
			return javaMajor.Value >= num;
		}
		return false;
	}

	public static string ResolveLaunchJava(PyDict version_json, object prefer = null, DownloadManager dm = null, Action<string, long, long> on_progress = null, Action<string> on_note = null)
	{
		long num = RequiredJavaMajor(version_json);
		string text = PickJavaForVersion(version_json, prefer);
		if (text != null && !JavaUsableFor(version_json, text))
		{
			on_note?.Invoke("候选 Java " + Py.Str(Py.Or(MajorObj(GetJavaMajor(text)), "?")) + " 无法启动此版本（需要 " + num + "+）");
			text = PickJavaForVersion(version_json);
		}
		if ((text == null || !JavaUsableFor(version_json, text)) && dm != null)
		{
			on_note?.Invoke("未找到 Java " + num + "，自动下载中…");
			text = EnsureJavaForVersion(version_json, dm, on_progress);
		}
		if (text != null && JavaUsableFor(version_json, text))
		{
			return PPath.Norm(text);
		}
		foreach (PyDict item in ListInstalledJavas().Concat<object>(FindSystemJavas()))
		{
			object obj = item["exe"];
			if (JavaUsableFor(version_json, obj))
			{
				return PPath.Norm(Py.Str(obj));
			}
		}
		return text;
	}

	internal static string RealPath(string p)
	{
		string text = PPath.Abs(p);
		return new PPath(text).Resolve().ToString();
	}

	private static void AddJavaCandidate(string exe, List<string> results, HashSet<string> seen)
	{
		string key = RealPath(exe);
		if (!Utils.IS_WINDOWS)
		{
			try { key = File.ResolveLinkTarget(key, true)?.FullName ?? key; }
			catch (IOException) { }
			catch (UnauthorizedAccessException) { }
		}
		if (seen.Add(key)) results.Add(exe);
	}

	private static bool _TakeJava(string home, List<string> results, HashSet<string> seen)
	{
		string[] array = new string[2]
		{
			PPath.Join(home, "bin"),
			PPath.Norm(home)
		};
		foreach (string text in array)
		{
			string[] array2 = new string[3] { "java.exe", "java", "javaw.exe" };
			foreach (string text2 in array2)
			{
				string text3 = PPath.Join(text, text2);
				if (new PPath(text3).IsFile())
				{
					AddJavaCandidate(text3, results, seen);
					return true;
				}
			}
		}
		return false;
	}

	private static void _WalkJavas(string root, List<string> results, HashSet<string> seen, int depth = 0)
	{
		if (depth > 6 || string.IsNullOrEmpty(root) || !new PPath(root).IsDir() || (depth > 0 && Py.Time() > _scan_deadline))
		{
			return;
		}
		_TakeJava(root, results, seen);
		List<FileSystemInfo> items;
		try
		{
			items = new DirectoryInfo(Utils.AbsPath(root)).EnumerateFileSystemInfos().ToList();
			items = Py.Sorted(items, (FileSystemInfo e) => Py.Lower(e.Name));
		}
		catch (Exception)
		{
			return;
		}
		foreach (FileSystemInfo item in items)
		{
			string name = item.Name;
			if (name.StartsWith("."))
			{
				continue;
			}
			bool flag;
			try
			{
				flag = item is DirectoryInfo && (item.Attributes & FileAttributes.ReparsePoint) == 0;
			}
			catch (Exception)
			{
				continue;
			}
			if (!flag)
			{
				continue;
			}
			switch (name)
			{
			case "node_modules":
			case "site-packages":
			case "WinSxS":
			case "Windows":
			case "AppData":
				continue;
			}
			string text = PPath.Join(root, name);
			bool flag2 = _TakeJava(text, results, seen);
			string low = Py.Lower(name);
			if (!(low == "bin") && !(low == "lib"))
			{
				bool flag3 = _JAVA_HINTS.Any((string t) => low.Contains(t));
				if (!flag2 || flag3 || name == "Contents")
				{
					_WalkJavas(text, results, seen, depth + 1);
				}
			}
		}
	}

	private static string Which(string name)
	{
		string text = Environment.GetEnvironmentVariable("PATH") ?? "";
		List<string> list = new List<string> { "" };
		string[] array;
		if (Utils.IS_WINDOWS)
		{
			list = new List<string>();
			array = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';');
			foreach (string text2 in array)
			{
				if (text2.Length > 0)
				{
					list.Add(text2);
				}
			}
		}
		array = text.Split(Path.PathSeparator);
		foreach (string text3 in array)
		{
			if (text3.Length == 0)
			{
				continue;
			}
			foreach (string item in list)
			{
				try
				{
					string text4 = Path.Combine(text3, name + item);
					if (File.Exists(text4))
					{
						return text4;
					}
				}
				catch (Exception)
				{
				}
			}
		}
		return null;
	}

	private static bool _Hinted(string name)
	{
		string low = Py.Lower(name);
		if (low.Length == 0 || low.StartsWith("."))
		{
			return false;
		}
		return _JAVA_HINTS.Any((string t) => low.Contains(t));
	}

	private static void _AddRoot(List<string> roots, HashSet<string> seen, string dir)
	{
		if (!string.IsNullOrEmpty(dir))
		{
			string text = PPath.Norm(dir);
			if (seen.Add(Py.Lower(text)) && new PPath(text).IsDir())
			{
				roots.Add(text);
			}
		}
	}

	private static List<string> _Dirs(string dir, int limit = 1200)
	{
		try
		{
			return Directory.EnumerateDirectories(Utils.AbsPath(dir)).Take(limit).ToList();
		}
		catch (Exception)
		{
			return new List<string>();
		}
	}

	private static void _AddInstallRoot(string baseDir, List<string> roots, HashSet<string> seen)
	{
		if (string.IsNullOrEmpty(baseDir) || !new PPath(baseDir).IsDir())
		{
			return;
		}
		foreach (string item in _Dirs(baseDir))
		{
			string name = new PPath(item).Name;
			if (_Hinted(name))
			{
				_AddRoot(roots, seen, item);
				continue;
			}
			string low = Py.Lower(name);
			if (!_VENDOR_WRAPPERS.Any((string t) => low.Contains(t)))
			{
				continue;
			}
			foreach (string item2 in _Dirs(item, 400))
			{
				if (_Hinted(new PPath(item2).Name))
				{
					_AddRoot(roots, seen, item2);
				}
			}
		}
	}

	private static void _AddDataRoot(string dir, List<string> roots, HashSet<string> seen)
	{
		if (string.IsNullOrEmpty(dir) || !new PPath(dir).IsDir())
		{
			return;
		}
		foreach (string item in _Dirs(dir))
		{
			string text = Py.Lower(new PPath(item).Name);
			switch (text)
			{
			default:
				if (!_Hinted(text))
				{
					continue;
				}
				break;
			case "java":
			case "runtime":
			case "jvm":
			case "jbr":
				break;
			}
			_AddRoot(roots, seen, item);
		}
	}

	private static List<string> _WindowsJavaRoots()
	{
		List<string> list = new List<string>();
		HashSet<string> seen = new HashSet<string>();
		string text = Environment.GetEnvironmentVariable("ProgramFiles") ?? "C:\\Program Files";
		string text2 = Environment.GetEnvironmentVariable("ProgramFiles(x86)") ?? "C:\\Program Files (x86)";
		string text3 = Environment.GetEnvironmentVariable("APPDATA") ?? "";
		string text4 = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
		string text5 = Environment.GetEnvironmentVariable("USERPROFILE") ?? "";
		string text6 = Environment.GetEnvironmentVariable("ProgramData") ?? "";
		string[] array = new string[6]
		{
			text,
			text2,
			PPath.Join(text4, "Programs"),
			text6,
			text4,
			text3
		};
		for (int i = 0; i < array.Length; i++)
		{
			_AddInstallRoot(array[i], list, seen);
		}
		_AddRoot(list, seen, PPath.Join(text5, ".jdks"));
		_AddRoot(list, seen, PPath.Join(text5, ".gradle", "jdks"));
		_AddRoot(list, seen, PPath.Join(text6, "Oracle", "Java"));
		_AddDataRoot(PPath.Join(text3, ".hmcl"), list, seen);
		_AddDataRoot(PPath.Join(text3, "HMCL"), list, seen);
		_AddDataRoot(PPath.Join(text3, ".minecraft"), list, seen);
		_AddDataRoot(PPath.Join(text3, "PCL"), list, seen);
		_AddDataRoot(PPath.Join(text3, "PrismLauncher"), list, seen);
		_AddDataRoot(PPath.Join(text4, "Programs", "Prism Launcher"), list, seen);
		_AddDataRoot(PPath.Join(text3, "MultiMC"), list, seen);
		_AddDataRoot(PPath.Join(text4, "Programs", "MultiMC"), list, seen);
		_AddDataRoot(PPath.Join(text3, "Modrinth"), list, seen);
		_AddDataRoot(PPath.Join(text4, "Programs", "com.modrinth.theseus"), list, seen);
		_AddDataRoot(PPath.Join(text3, "xmcl"), list, seen);
		_AddDataRoot(PPath.Join(text4, "xmcl"), list, seen);
		_AddInstallRoot(PPath.Join(text4, "Programs", "JetBrains"), list, seen);
		_AddInstallRoot(PPath.Join(text, "JetBrains"), list, seen);
		_AddInstallRoot(Path.GetTempPath(), list, seen);
		DriveInfo[] drives = DriveInfo.GetDrives();
		foreach (DriveInfo driveInfo in drives)
		{
			if (driveInfo.DriveType != DriveType.Fixed)
			{
				continue;
			}
			string name;
			try
			{
				if (!driveInfo.IsReady)
				{
					continue;
				}
				name = driveInfo.RootDirectory.Name;
				goto IL_036d;
			}
			catch (Exception)
			{
			}
			continue;
			IL_036d:
			_AddInstallRoot(name, list, seen);
			_AddDataRoot(PPath.Join(name, ".hmcl"), list, seen);
			_AddDataRoot(PPath.Join(name, ".minecraft"), list, seen);
			_AddDataRoot(PPath.Join(name, "PCL"), list, seen);
		}
		try
		{
			foreach (object item in Instances.ListInstances())
			{
				_AddDataRoot(Instances.GetInstancePath(item), list, seen);
			}
		}
		catch (Exception)
		{
		}
		return list;
	}

	// Homebrew opt entries are keg links, not directories for the general recursive walker.
	// Only probe the known JDK bundle path; never walk arbitrary linked formula trees.
	internal static void AddHomebrewJavas(string opt, List<string> results, HashSet<string> seen)
	{
		if (!Directory.Exists(opt)) return;
		try
		{
			string bin = Path.Combine("libexec", "openjdk.jdk", "Contents", "Home", "bin", "java");
			foreach (string keg in Directory.GetDirectories(opt, "openjdk*").OrderBy(k => k, StringComparer.Ordinal))
			{
				if (!Regex.IsMatch(Path.GetFileName(keg), @"^openjdk(?:@[0-9]+)?$")) continue;
				string exe = Path.Combine(keg, bin);
				if (!File.Exists(exe) || seen.Contains(exe)) continue;
				// Keep a stable opt path in settings but count aliases of the same installed keg only once.
				string installed = Directory.ResolveLinkTarget(keg, true)?.FullName ?? keg;
				if (seen.Add(Path.Combine(installed, bin)))
				{
					seen.Add(exe);
					results.Add(exe);
				}
			}
		}
		catch (IOException) { }
		catch (UnauthorizedAccessException) { }
	}

	public static List<object> FindSystemJavas()
	{
		double num = Py.Time();
		lock (_SYS_JAVA_LOCK)
		{
			if (_SYS_JAVA_DATA != null && num - _SYS_JAVA_T < 60.0)
			{
				return _SYS_JAVA_DATA;
			}
			List<string> list = new List<string>();
			HashSet<string> seen = new HashSet<string>();
			List<string> list2 = new List<string>();
			string environmentVariable = Environment.GetEnvironmentVariable("JAVA_HOME");
			if (!string.IsNullOrEmpty(environmentVariable))
			{
				if (Utils.IS_WINDOWS) list2.Add(PPath.Norm(environmentVariable));
				else _WalkJavas(PPath.Norm(environmentVariable), list, seen);
			}
			string[] array = new string[2] { "java", "javaw" };
			for (int i = 0; i < array.Length; i++)
			{
				string text = Which(array[i]);
				if (text != null)
				{
					if (Utils.IS_WINDOWS) list2.Add(new PPath(RealPath(text)).Parent.Parent.ToString());
					// On Unix a PATH entry names one executable, not its entire prefix (often /usr).
					else AddJavaCandidate(Path.GetFullPath(text), list, seen);
				}
			}
			if (Utils.IS_WINDOWS)
			{
				_scan_deadline = Py.Time() + 8.0;
				list2.AddRange(_WindowsJavaRoots());
			}
			else if (Utils.IS_MAC)
			{
				list2.Add("/Library/Java/JavaVirtualMachines");
				list2.Add(PPath.Join(Environment.GetEnvironmentVariable("HOME") ?? "", "Library/Java/JavaVirtualMachines"));
				list2.Add(PPath.Join(Environment.GetEnvironmentVariable("HOME") ?? "", ".sdkman/candidates/java"));
				list2.Add(PPath.Join(Environment.GetEnvironmentVariable("HOME") ?? "", ".gradle/jdks"));
				string text2 = Environment.GetEnvironmentVariable("HOME") ?? "";
				list2.Add(PPath.Join(text2, "Library/Application Support/hmcl"));
				list2.Add(PPath.Join(text2, "Library/Application Support/xmcl"));
				list2.Add(PPath.Join(text2, "Library/Application Support/PrismLauncher"));
				list2.Add(PPath.Join(text2, "Library/Application Support/modrinth"));
			}
			else
			{
				list2.Add("/usr/lib/jvm");
				list2.Add("/usr/java");
				list2.Add("/opt/java");
				list2.Add(PPath.Join(Environment.GetEnvironmentVariable("HOME") ?? "", ".sdkman/candidates/java"));
				list2.Add(PPath.Join(Environment.GetEnvironmentVariable("HOME") ?? "", ".jdks"));
				list2.Add(PPath.Join(Environment.GetEnvironmentVariable("HOME") ?? "", ".gradle/jdks"));
			}
			foreach (string item in list2)
			{
				_WalkJavas(item, list, seen);
			}
			if (Utils.IS_MAC)
			{
				AddHomebrewJavas("/opt/homebrew/opt", list, seen);
				AddHomebrewJavas("/usr/local/opt", list, seen);
			}
			List<object> list3 = new List<object>();
			double num2 = Py.Time() + 15.0;
			foreach (string item2 in list.Take(50))
			{
				if (Py.Time() > num2)
				{
					break;
				}
				long? javaMajor = GetJavaMajor(item2);
				list3.Add(PyDict.Of("name", "Java " + Py.Str(Py.Or(MajorObj(javaMajor), "?")) + " (" + item2 + ")", "exe", item2, "major", MajorObj(javaMajor)));
			}
			list3 = Py.Sorted(list3, (object x) => Py.L(((PyDict)x)["major"] == null, Py.Or(((PyDict)x)["major"], 0L)), reverse: true);
			string tempPath = Path.GetTempPath();
			if (!string.IsNullOrEmpty(tempPath))
			{
				string value = Py.Lower(PPath.Norm(tempPath));
				List<object> list4 = new List<object>();
				for (int num3 = list3.Count - 1; num3 >= 0; num3--)
				{
					PyDict pyDict = list3[num3] as PyDict;
					string text3 = Py.Str(Py.Or(pyDict?.Get("exe"), ""));
					if (text3.Length > 0 && Py.Lower(PPath.Norm(text3)).StartsWith(value, StringComparison.Ordinal))
					{
						list4.Insert(0, pyDict);
						list3.RemoveAt(num3);
					}
				}
				list3.AddRange(list4);
			}
			_SYS_JAVA_T = Py.Time();
			_SYS_JAVA_DATA = list3;
			return list3;
		}
	}

	public static List<object> ListInstalledJavas()
	{
		string java_dir = Config.CONFIG.java_dir;
		List<object> list = new List<object>();
		if (!new PPath(java_dir).IsDir())
		{
			return list;
		}
		List<string> list2;
		try
		{
			list2 = Directory.EnumerateFileSystemEntries(Utils.AbsPath(java_dir)).Select(Path.GetFileName).ToList();
		}
		catch (Exception)
		{
			return list;
		}
		list2.Sort(string.CompareOrdinal);
		foreach (string item in list2)
		{
			string text = PPath.Join(java_dir, item);
			if (!new PPath(text).IsDir())
			{
				continue;
			}
			PyDict pyDict = Utils.ReadJson(PPath.Join(text, "runtime.meta.json")) as PyDict;
			if (!Py.Truthy(pyDict))
			{
				pyDict = new PyDict();
			}
			string text2 = Utils.FindExecutable(text);
			if (text2 != null)
			{
				object obj = pyDict.Get("major");
				if (!(obj is long) && !(obj is bool))
				{
					obj = MajorObj(GetJavaMajor(text2));
				}
				list.Add(PyDict.Of("name", pyDict.Get("name", item), "exe", text2, "major", obj, "dir", text, "meta", pyDict));
			}
		}
		return list;
	}

	public static List<object> CachedSystemJavas()
	{
		lock (_SYS_JAVA_LOCK)
		{
			return (_SYS_JAVA_DATA != null && _SYS_JAVA_DATA.Count > 0) ? new List<object>(_SYS_JAVA_DATA) : new List<object>();
		}
	}

	private static List<object> Unique(IEnumerable<object> rows)
	{
		HashSet<string> hashSet = new HashSet<string>();
		List<object> list = new List<object>();
		foreach (PyDict row in rows)
		{
			string item = Py.Str(row.Req("exe"));
			if (hashSet.Add(item))
			{
				list.Add(row);
			}
		}
		return list;
	}

	public static List<object> CachedAllJavas()
	{
		return Unique(ListInstalledJavas().Concat<object>(CachedSystemJavas()));
	}

	public static void WarmSystemJavasAsync()
	{
		Thread thread = new Thread((ThreadStart)delegate
		{
			try
			{
				FindSystemJavas();
			}
			catch (Exception)
			{
			}
		});
		thread.IsBackground = true;
		thread.Name = "tipcl-java-warmup";
		thread.Start();
	}

	public static List<object> AllJavas()
	{
		return Unique(ListInstalledJavas().Concat<object>(FindSystemJavas()));
	}

	public static long RequiredJavaMajor(PyDict version_json)
	{
		version_json = version_json ?? new PyDict();
		object o = Py.DictOr(Py.Or(version_json.Get("javaVersion"), new PyDict())).Get("majorVersion");
		if (Py.Truthy(o))
		{
			try
			{
				return Py.Int(o);
			}
			catch (TypeError)
			{
			}
			catch (ValueError)
			{
			}
		}
		if (Py.Lower(Py.Str(Py.Or(version_json.Get("mainClass"), ""))).Contains("bootstraplauncher"))
		{
			return 17L;
		}
		IEnumerable obj = (Py.Or(Py.DictOr(Py.Or(version_json.Get("arguments"), new PyDict())).Get("jvm"), new List<object>()) as IEnumerable) ?? new List<object>();
		List<object> list = new List<object>();
		foreach (object item2 in obj)
		{
			if (item2 is string item)
			{
				list.Add(item);
			}
			else if (item2 is PyDict pyDict)
			{
				object obj2 = pyDict.Get("value", new List<object>());
				if (obj2 is List<object> collection)
				{
					list.AddRange(collection);
				}
				else
				{
					list.Add(obj2);
				}
			}
		}
		if (list.Any(delegate(object t)
		{
			string text = t as string;
			switch (text)
			{
			default:
				return text == "--add-modules";
			case "-p":
			case "--module-path":
				return true;
			case null:
				return false;
			}
		}))
		{
			return 17L;
		}
		return 8L;
	}

	private static string _PreferToExe(object prefer)
	{
		if (!Py.Truthy(prefer))
		{
			return null;
		}
		string text = Py.Str(prefer);
		PPath pPath = new PPath(text);
		if (pPath.IsFile())
		{
			return pPath.ToString();
		}
		if (pPath.IsDir())
		{
			string text2 = Utils.FindExecutable(pPath.ToString());
			if (text2 != null)
			{
				return text2;
			}
		}
		foreach (PyDict item in AllJavas())
		{
			if (Py.Eq(item.Get("exe"), prefer) || Py.Eq(item.Get("dir"), prefer))
			{
				return Py.Str(item["exe"]);
			}
		}
		return null;
	}

	public static string PickJavaForVersion(PyDict version_json, object prefer = null)
	{
		long required = RequiredJavaMajor(version_json);
		if (Py.Truthy(prefer))
		{
			string text = _PreferToExe(prefer);
			if (text != null)
			{
				long? javaMajor = GetJavaMajor(text);
				if (javaMajor.HasValue && javaMajor.Value >= required)
				{
					return text;
				}
			}
		}
		bool needX86 = _IsLegacy32bit(version_json);
		string text2 = Match(ListInstalledJavas());
		if (text2 != null)
		{
			return text2;
		}
		return Match(FindSystemJavas());
		string Match(List<object> javas)
		{
			List<PyDict> list = (from PyDict j in javas
				where Py.Eq(j.Get("major"), required)
				select j).ToList();
			if (needX86)
			{
				List<PyDict> list2 = list.Where((PyDict j) => Py.S(j.Get("dir")).Contains("x86") || Py.S(j.Get("exe")).Contains("x86")).ToList();
				if (list2.Count == 0)
				{
					return null;
				}
				list = list2;
			}
			if (list.Count > 0)
			{
				return Py.Str(list[0]["exe"]);
			}
			List<PyDict> list3 = (from PyDict j in javas
				where Py.Truthy(j.Get("major")) && Py.Cmp(j["major"], required) > 0
				select j).ToList();
			if (list3.Count > 0 && required >= 17)
			{
				PyDict pyDict = list3[0];
				foreach (PyDict item in list3)
				{
					if (Py.Cmp(item["major"], pyDict["major"]) < 0)
					{
						pyDict = item;
					}
				}
				return Py.Str(pyDict["exe"]);
			}
			return null;
		}
	}

	public static object GetRuntimeManifest(DownloadManager dm, bool force = false)
	{
		string text = PPath.Join(Utils.ROOT, "cache", "java_runtime_manifest.json");
		string path = PPath.Join(Utils.ROOT, "cache", "java_runtime_manifest.meta");
		if (!force)
		{
			PyDict pyDict = Utils.ReadJson(path) as PyDict;
			if (Py.Truthy(pyDict) && new PPath(text).IsFile() && Py.Time() - Py.Float(pyDict.Get("fetched_at", 0L)) < 86400.0)
			{
				object obj = Utils.ReadJson(text);
				if (Py.Truthy(obj))
				{
					return obj;
				}
			}
		}
		Exception ex = null;
		string[] rUNTIME_MANIFEST_URLS = RUNTIME_MANIFEST_URLS;
		foreach (string text2 in rUNTIME_MANIFEST_URLS)
		{
			try
			{
				object obj2 = dm.FetchJson(text2, 60L);
				Utils.EnsureDir(new PPath(text).Parent.ToString());
				Utils.WriteJson(text, obj2);
				Utils.WriteJson(path, PyDict.Of("fetched_at", Py.Time(), "url", text2));
				return obj2;
			}
			catch (Exception ex2)
			{
				ex = ex2;
				Utils.log.Warning("获取 Java 运行时清单失败 %s: %s", text2, Py.ExcStr(ex2));
			}
		}
		object obj3 = Utils.ReadJson(text);
		if (Py.Truthy(obj3))
		{
			Utils.log.Warning("使用缓存中的旧 Java 运行时清单。");
			return obj3;
		}
		throw new DownloadError("无法获取 Java 运行时清单: " + ((ex == null) ? "None" : Py.ExcStr(ex)));
	}

	private static bool _ArchiveValid(string path, string suffix)
	{
		PPath pPath = new PPath(path);
		try
		{
			if (!pPath.IsFile() || new FileInfo(Utils.AbsPath(path)).Length == 0L)
			{
				return false;
			}
			if (suffix == ".zip")
			{
				try
				{
					using (ZipArchive zipArchive = Utils.OpenZip(path))
					{
						_ = zipArchive.Entries.Count;
					}
					return true;
				}
				catch (Exception)
				{
					return false;
				}
			}
			try
			{
				using FileStream stream = File.OpenRead(Utils.AbsPath(path));
				using GZipStream gZipStream = new GZipStream(stream, CompressionMode.Decompress);
				byte[] buffer = new byte[512];
				int i;
				int num;
				for (i = 0; i < 512; i += num)
				{
					num = gZipStream.Read(buffer, i, 512 - i);
					if (num <= 0)
					{
						break;
					}
				}
				return i == 512;
			}
			catch (Exception)
			{
				return false;
			}
		}
		catch (IOException)
		{
			return false;
		}
	}

	private static void _SafeUnlink(string path)
	{
		try
		{
			string path2 = Utils.AbsPath(path);
			if (File.Exists(path2))
			{
				File.Delete(path2);
			}
		}
		catch (Exception)
		{
		}
	}

	/// <summary>
	/// 给解压/下载出来的文件补执行位。
	/// 参考版(Windows 桌面版)这里是空方法——Windows 没有权限位,空着也能跑;Linux/macOS 上
	/// 少了它,<c>bin/java</c> 落盘就是 0644:找得到、判得了存在,一 <c>Process.Start</c> 就是
	/// permission denied,症状是「Java 装好了但启动游戏没反应 / Java ? 无法启动此版本」。
	/// 非 Unix 平台直接返回;文件系统不支持权限位(如挂载的 FAT/exFAT)时静默跳过。
	/// </summary>
	private static void Chmod755(string p)
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}
		if (string.IsNullOrEmpty(p))
		{
			return;
		}
		try
		{
			File.SetUnixFileMode(Utils.AbsPath(p), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
				| UnixFileMode.GroupRead | UnixFileMode.GroupExecute
				| UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
		}
		catch (Exception)
		{
			// 权限位写不进去就当没这回事:后面 GetJavaMajor 会把「不可执行」判成 Unusable,
			// 走「换一个/自动下载」的回退链,不会静默拿坏的 exe 去启动
		}
	}

	public static string InstallMojangRuntime(DownloadManager dm, string component, Action<string, long, long> on_progress = null, bool force = false)
	{
		string java_dir = Config.CONFIG.java_dir;
		PyDict pyDict = Py.DictOr(GetRuntimeManifest(dm)).Get(PLATFORM_KEY) as PyDict;
		if (!Py.Truthy(pyDict))
		{
			Utils.log.Warning("Mojang 运行时清单中没有平台 %s", PLATFORM_KEY);
			return null;
		}
		List<object> list = pyDict.Get(component) as List<object>;
		if (!Py.Truthy(list))
		{
			return null;
		}
		PyDict pyDict2 = Py.DictOr(list[list.Count - 1]);
		PyDict pyDict3 = Py.DictOr(Py.Or(pyDict2.Get("manifest"), new PyDict()));
		object obj = pyDict3.Get("url");
		object obj2 = pyDict3.Get("sha1");
		if (!Py.Truthy(obj))
		{
			return null;
		}
		string text = Py.Str(Py.DictOr(Py.Or(pyDict2.Get("version"), new PyDict())).Get("name", "?"));
		string text2 = PPath.Join(java_dir, component + "-" + PLATFORM_KEY);
		string text3 = Utils.FindExecutable(text2);
		if (text3 != null && !force)
		{
			return text3;
		}
		Utils.EnsureDir(java_dir);
		_SafeUnlink(PPath.Join(java_dir, component + "-" + PLATFORM_KEY + ".zip"));
		on_progress?.Invoke("下载 Mojang Java 运行时 " + component + " (" + text + ")", 0L, 1L);
		string text4 = PPath.Join(java_dir, component + "-" + PLATFORM_KEY + ".manifest.json");
		dm.Download(obj, text4, obj2 as string, (pyDict3.Get("size") == null) ? ((long?)null) : new long?(Py.Int(pyDict3.Get("size"))), force);
		PyDict pyDict4 = Py.DictOr(Py.Or(Py.DictOr(Utils.ReadJson(text4)).Get("files"), new PyDict()));
		if (pyDict4.Count == 0)
		{
			throw new DownloadError("Mojang 运行时清单无效: " + component);
		}
		if (force)
		{
			Utils.RemoveTree(text2);
		}
		Utils.EnsureDir(text2);
		List<DownloadTask> list2 = new List<DownloadTask>();
		foreach (KeyValuePair<string, object> item in pyDict4)
		{
			PyDict pyDict5 = Py.DictOr(item.Value);
			object a = pyDict5.Get("type");
			string text5 = PPath.Join(text2, item.Key);
			if (Py.Eq(a, "directory"))
			{
				Directory.CreateDirectory(Utils.AbsPath(text5));
			}
			else
			{
				if (!Py.Eq(a, "file"))
				{
					continue;
				}
				PyDict pyDict6 = Py.DictOr(Py.Or(Py.DictOr(Py.Or(pyDict5.Get("downloads"), new PyDict())).Get("raw"), new PyDict()));
				object obj3 = pyDict6.Get("url");
				object obj4 = pyDict6.Get("sha1");
				object obj5 = pyDict6.Get("size");
				if (!Py.Truthy(obj3))
				{
					Utils.log.Warning("Mojang 运行时缺少 raw 下载: %s", item.Key);
					continue;
				}
				Directory.CreateDirectory(Path.GetDirectoryName(Utils.AbsPath(text5)));
				if (force || !Utils.FileMatches(text5, obj4, obj5))
				{
					list2.Add(new DownloadTask(obj3, text5, obj4 as string, (obj5 == null) ? ((long?)null) : new long?(Py.Int(obj5))));
				}
			}
		}
		if (list2.Count > 0)
		{
			dm.DownloadAll(list2, "下载 Mojang Java " + component);
		}
		if (!Utils.IS_WINDOWS)
		{
			foreach (KeyValuePair<string, object> item2 in pyDict4)
			{
				if (Py.Truthy(Py.DictOr(item2.Value).Get("executable")))
				{
					string text6 = PPath.Join(text2, item2.Key);
					if (new PPath(text6).IsFile())
					{
						Chmod755(text6);
					}
				}
			}
		}
		text3 = Utils.FindExecutable(text2);
		if (text3 != null)
		{
			Utils.WriteJson(PPath.Join(text2, "runtime.meta.json"), PyDict.Of("kind", "mojang", "name", "Mojang " + component + " (" + text + ")", "component", component, "version", text, "major", MajorObj(GetJavaMajor(text3))));
			return text3;
		}
		Utils.log.Warning("Mojang 运行时安装后未找到 java 可执行文件: %s", text2);
		return null;
	}

	private static string ArchiveSuffix()
	{
		if (!Utils.IS_WINDOWS)
		{
			return ".tar.gz";
		}
		return ".zip";
	}

	/// <summary>
	/// 按**下载地址的真实后缀**决定本地压缩包名(认不出来才用 <paramref name="fallback"/>)。
	/// Zulu 接口请求 zip；在 macOS / Linux 上也要按真实格式解包。
	/// </summary>
	private static string ArchiveSuffixForUrl(object url, string fallback)
	{
		string text = Py.Lower(Py.Strip(Py.S(url)));
		int cut = text.IndexOf('?');
		if (cut >= 0)
		{
			text = text.Substring(0, cut);
		}
		if (text.EndsWith(".zip", StringComparison.Ordinal))
		{
			return ".zip";
		}
		if (text.EndsWith(".tar.gz", StringComparison.Ordinal))
		{
			return ".tar.gz";
		}
		if (text.EndsWith(".tgz", StringComparison.Ordinal))
		{
			return ".tgz";
		}
		return fallback;
	}

	public static string InstallAdoptium(DownloadManager dm, long major, Action<string, long, long> on_progress = null, bool force = false, string arch = null)
	{
		major = AdoptiumMajor(major);
		arch = arch ?? Utils.ARCH;
		string newValue = _AdoptiumArch(arch);
		string java_dir = Config.CONFIG.java_dir;
		string text = PPath.Join(java_dir, "adoptium-" + major + "-" + arch);
		string text2 = Utils.FindExecutable(text);
		if (text2 != null && !force)
		{
			return text2;
		}
		string url = "https://api.adoptium.net/v3/binary/latest/{major}/ga/{os}/{arch}/jre/hotspot/normal/eclipse".Replace("{major}", major.ToString()).Replace("{os}", _AdoptiumOs()).Replace("{arch}", newValue);
		Utils.EnsureDir(java_dir);
		string text3 = ArchiveSuffix();
		string text4 = PPath.Join(java_dir, "adoptium-" + major + "-" + arch + text3);
		on_progress?.Invoke("下载 Adoptium Java " + major + " (" + arch + ") 运行时", 0L, 1L);
		if (!_ArchiveValid(text4, text3))
		{
			dm.Download(url, text4, null, null, force: true);
		}
		try
		{
			Utils.RemoveTree(text);
			Utils.EnsureDir(text);
			DownloadManager.ExtractArchive(text4, text);
		}
		catch (Exception)
		{
			Utils.RemoveTree(text);
			_SafeUnlink(text4);
			throw;
		}
		finally
		{
			_SafeUnlink(text4);
		}
		text2 = Utils.FindExecutable(text);
		if (text2 == null)
		{
			Utils.RemoveTree(text);
			throw new DownloadError("Adoptium Java " + major + " 解压后未找到 java 可执行文件");
		}
		Utils.WriteJson(PPath.Join(text, "runtime.meta.json"), PyDict.Of("kind", "adoptium", "name", "Adoptium Java " + major + " (" + arch + ")", "version", major.ToString(), "major", MajorObj(GetJavaMajor(text2)), "arch", arch));
		return text2;
	}

	private static bool _IsLegacy32bit(PyDict version_json)
	{
		if (!Utils.IS_WINDOWS || !(Utils.ARCH == "x64"))
		{
			return false;
		}
		return Manifest.IsLegacyVersion(version_json);
	}

	public static string EnsureJavaForVersion(PyDict version_json, DownloadManager dm, Action<string, long, long> on_progress = null, bool force = false)
	{
		string text = PickJavaForVersion(version_json);
		if (text != null && !force)
		{
			return text;
		}
		PyDict pyDict = Py.DictOr(Py.Or(version_json.Get("javaVersion"), new PyDict()));
		object obj = pyDict.Get("component");
		object o = Py.Or(pyDict.Get("majorVersion"), RequiredJavaMajor(version_json));
		if (Py.Truthy(obj) && !Py.Eq(obj, "jre-legacy"))
		{
			try
			{
				string text2 = InstallMojangRuntime(dm, Py.Str(obj), on_progress, force);
				if (text2 != null)
				{
					return text2;
				}
			}
			catch (Exception e)
			{
				Utils.log.Warning("Mojang 运行时下载失败，回退 Adoptium: %s", Py.ExcStr(e));
			}
		}
		string arch = (_IsLegacy32bit(version_json) ? "x86" : null);
		return InstallAdoptium(dm, Py.Int(o), on_progress, force, arch);
	}

	public static string JavaForInstaller(string loader, DownloadManager dm, Action<string, long, long> on_progress = null, long minMajor = 17L)
	{
		if (loader == "forge-legacy")
		{
			foreach (PyDict item in ListInstalledJavas().Concat<object>(FindSystemJavas()))
			{
				if (Py.Eq(item.Get("major"), 8L))
				{
					return Py.Str(item["exe"]);
				}
			}
			return InstallAdoptium(dm, 8L, on_progress);
		}
		long num = Math.Max(17L, minMajor);
		foreach (PyDict item2 in ListInstalledJavas())
		{
			if (Py.Truthy(item2.Get("major")) && Py.Cmp(item2["major"], num) >= 0)
			{
				return Py.Str(item2["exe"]);
			}
		}
		foreach (PyDict item3 in FindSystemJavas())
		{
			if (Py.Truthy(item3.Get("major")) && Py.Cmp(item3["major"], num) >= 0)
			{
				return Py.Str(item3["exe"]);
			}
		}
		return InstallAdoptium(dm, num, on_progress);
	}

	public static void CheckVendorMajor(object vendor, long major)
	{
		if (string.Equals(Py.S(vendor), "microsoft", StringComparison.OrdinalIgnoreCase) && AdoptiumMajor(major) == 8)
			throw new DownloadError(I18nCore.Tr("不支持") + ": Microsoft OpenJDK 8. " + I18nCore.Tr("请选择") + ": Adoptium Temurin / Azul Zulu.");
	}

	public static string InstallJavaVendor(DownloadManager dm, object major, object vendor = null, Action<string, long, long> on_progress = null, bool force = false, string arch = null)
	{
		CheckVendorMajor(vendor, Py.Int(major));
		string text = Py.Lower(Py.Str(Py.Or(vendor, "adoptium")));
		return text switch
		{
			"adoptium" => InstallAdoptium(dm, Py.Int(major), on_progress, force, arch), 
			"zulu" => _InstallZulu(dm, Py.Int(major), on_progress, force, arch), 
			"microsoft" => _InstallMicrosoft(dm, Py.Int(major), on_progress, force, arch), 
			_ => throw new DownloadError("未知的 Java 发行版: " + text), 
		};
	}

	private static string _ZuluOs()
	{
		return Pick(Utils.OS_NAME, "windows", "windows", "osx", "macos", "linux", "linux");
	}

	private static string _ZuluArch(string arch = null)
	{
		return Pick(arch ?? Utils.ARCH, "x64", "x64", "x86", "x86", "arm64", "aarch64");
	}

	private static string _InstallZulu(DownloadManager dm, long major, Action<string, long, long> on_progress, bool force, string arch)
	{
		major = AdoptiumMajor(major);
		arch = arch ?? Utils.ARCH;
		string text = _ZuluOs();
		string text2 = _ZuluArch(arch);
		string java_dir = Config.CONFIG.java_dir;
		string text3 = PPath.Join(java_dir, "zulu-" + major + "-" + arch);
		string text4 = Utils.FindExecutable(text3);
		if (text4 != null && !force)
		{
			return text4;
		}
		string url = "https://api.azul.com/metadata/v1/zulu/packages?java_version=" + major + "&os=" + text + "&arch=" + text2 + "&java_package_type=jre&archive_type=zip&latest=true";
		Utils.EnsureDir(java_dir);
		on_progress?.Invoke("查询 Azul Zulu Java " + major + " (" + arch + ")…", 0L, 1L);
		object obj;
		try
		{
			obj = dm.FetchJson(url, 25L);
		}
		catch (Exception)
		{
			obj = null;
		}
		if (!(obj is List<object> { Count: not 0 } list))
		{
			throw new DownloadError("Azul Zulu 没有 Java " + major + " (" + text + "/" + text2 + ") 的 JRE 包");
		}
		object obj2 = Py.DictOr(list[0]).Get("download_url");
		if (!Py.Truthy(obj2))
		{
			throw new DownloadError("Azul 返回的数据缺少下载地址");
		}
		string text5 = ArchiveSuffixForUrl(obj2, ArchiveSuffix());
		string text6 = PPath.Join(java_dir, "zulu-" + major + "-" + arch + text5);
		try
		{
			Utils.RemoveTree(text3);
			Utils.EnsureDir(text3);
			on_progress?.Invoke("下载 Zulu Java " + major + " (" + arch + ") 运行时", 0L, 1L);
			dm.Download(obj2, text6, null, null, force: true);
			DownloadManager.ExtractArchive(text6, text3);
		}
		catch (Exception)
		{
			Utils.RemoveTree(text3);
			_SafeUnlink(text6);
			throw;
		}
		finally
		{
			_SafeUnlink(text6);
		}
		text4 = Utils.FindExecutable(text3);
		if (text4 == null)
		{
			Utils.RemoveTree(text3);
			throw new DownloadError("Zulu Java " + major + " 解压后未找到 java 可执行文件");
		}
		Utils.WriteJson(PPath.Join(text3, "runtime.meta.json"), PyDict.Of("kind", "zulu", "name", "Zulu Java " + major + " (" + arch + ")", "version", major.ToString(), "major", MajorObj(GetJavaMajor(text4)), "arch", arch));
		return text4;
	}

	internal static string MicrosoftJdkUrl(long major, string os, string arch)
	{
		string platform = Pick(os, "windows", "windows", "osx", "macOS", "linux", "linux");
		string cpu = Pick(arch, "x64", "x64", "x86", "x86", "arm64", "aarch64");
		string archive = os == "windows" ? ".zip" : ".tar.gz";
		return $"https://aka.ms/download-jdk/microsoft-jdk-{major}-{platform}-{cpu}{archive}";
	}

	private static string _InstallMicrosoft(DownloadManager dm, long major, Action<string, long, long> on_progress, bool force, string arch)
	{
		major = AdoptiumMajor(major);
		arch = arch ?? Utils.ARCH;
		string java_dir = Config.CONFIG.java_dir;
		string text = PPath.Join(java_dir, "microsoft-" + major + "-" + arch);
		string text2 = Utils.FindExecutable(text);
		if (text2 != null && !force)
		{
			return text2;
		}
		string url = MicrosoftJdkUrl(major, Utils.OS_NAME, arch);
		Utils.EnsureDir(java_dir);
		string text5 = ArchiveSuffixForUrl(url, ArchiveSuffix());
		string text6 = PPath.Join(java_dir, "microsoft-" + major + "-" + arch + text5);
		on_progress?.Invoke("下载 Microsoft Java " + major + " (" + arch + ") 运行时", 0L, 1L);
		try
		{
			Utils.RemoveTree(text);
			Utils.EnsureDir(text);
			dm.Download(url, text6, null, null, force: true);
			DownloadManager.ExtractArchive(text6, text);
		}
		catch (Exception)
		{
			Utils.RemoveTree(text);
			_SafeUnlink(text6);
			throw;
		}
		finally
		{
			_SafeUnlink(text6);
		}
		text2 = Utils.FindExecutable(text);
		if (text2 == null)
		{
			Utils.RemoveTree(text);
			throw new DownloadError("Microsoft Java " + major + " 解压后未找到 java 可执行文件");
		}
		Utils.WriteJson(PPath.Join(text, "runtime.meta.json"), PyDict.Of("kind", "microsoft", "name", "Microsoft Java " + major + " (" + arch + ")", "version", major.ToString(), "major", MajorObj(GetJavaMajor(text2)), "arch", arch));
		return text2;
	}
}
