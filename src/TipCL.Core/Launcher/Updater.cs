using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

public static class Updater
{
	public const string DEFAULT_URL = "https://raw.githubusercontent.com/wfwwq/TipCL/main/update-linux.json";

	/// <summary>
	/// 自更新包每个候选源的超时（connect, read）。默认 300s 读超时会让一个挂掉的 ghproxy
	/// 卡住好几分钟才换下一个；镜像是回退而不是主路径，用短超时快速跳过，尽快在下一个源上重试。
	/// 读超时是「每次 Read 的等待」而不是整包总时长，慢速但仍在传的源不会被它误杀。
	/// </summary>
	private static readonly double[] DOWNLOAD_TIMEOUT = new double[2] { 4.0, 12.0 };

	private static readonly Regex _SHA256_RE = new Regex("\\A[0-9a-fA-F]{64}\\z", RegexOptions.CultureInvariant);

	public static List<long> _parse(object ver)
	{
		List<long> list = new List<long>();
		string[] array = Py.Str(Py.Truthy(ver) ? ver : "0").Replace("-", ".").Split('.');
		foreach (string obj in array)
		{
			StringBuilder stringBuilder = new StringBuilder();
			string text = obj;
			foreach (char c in text)
			{
				if (char.IsDigit(c))
				{
					stringBuilder.Append((char)(48 + (int)char.GetNumericValue(c)));
				}
			}
			list.Add((stringBuilder.Length > 0) ? long.Parse(stringBuilder.ToString()) : 0);
		}
		while (list.Count < 3)
		{
			list.Add(0L);
		}
		return list.Take(4).ToList();
	}

	private static int CmpTuple(List<long> a, List<long> b)
	{
		for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
		{
			if (a[i] != b[i])
			{
				if (a[i] >= b[i])
				{
					return 1;
				}
				return -1;
			}
		}
		return a.Count.CompareTo(b.Count);
	}

	public static bool Newer(object remote, string local = AppInfo.APP_VERSION)
	{
		return CmpTuple(_parse(remote), _parse(local)) > 0;
	}

	public static string ManifestUrl()
	{
		return Config.UpdateUrl();
	}

	public static bool ValidSha256(object value)
	{
		return _SHA256_RE.IsMatch(Py.Strip(Py.S(value)));
	}

	private const string ReleasesPage = "https://github.com/wfwwq/TipCL/releases";

	private static string IncompatiblePackageMessage(string address)
	{
		if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)) return "";
		string file = Path.GetFileName(uri.AbsolutePath);
		string format = Path.GetExtension(file).ToLowerInvariant();
		// The Avalonia updater copies a standalone payload; it does not install a
		// disk image, unpack a release ZIP, or invoke a Debian package manager.
		// The project's canonical TipCL.exe is the separate WPF launcher.
		bool officialWpf = file.Equals("TipCL.exe", StringComparison.OrdinalIgnoreCase) &&
			uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
			uri.AbsolutePath.StartsWith("/wfwwq/TipCL/releases/download/", StringComparison.OrdinalIgnoreCase);
		if (format is ".dmg" or ".zip" or ".deb" || officialWpf)
			return I18nCore.Tr("当前启动器不能自动安装此发布包。请从发行页选择匹配的版本并手动安装。") + " " + ReleasesPage;

		if (format == ".appimage")
		{
			if (Utils.OS_NAME == "linux" && !new[] { "x64", "arm64", "x86" }.Any(arch =>
				file.EndsWith("-linux-" + arch + ".AppImage", StringComparison.OrdinalIgnoreCase) && arch != Utils.ARCH))
				return "";
		}
		else if (format != ".exe" || Utils.OS_NAME == "windows") return "";
		return I18nCore.Tr("此更新包不适用于当前系统或架构。请从发行页下载匹配的版本。") + " " + ReleasesPage;
	}

	public static PyDict Check(DownloadManager dm = null)
	{
		string url = ManifestUrl();
		dm = dm ?? new DownloadManager(2L);
		try
		{
			object data = (JsonFetcher != null) ? JsonFetcher(url) : dm.FetchJson(url, 12L);
			if (!(data is PyDict manifest))
				throw new FormatException("更新清单不是 JSON 对象");
			string version = Py.SS(Py.Or(manifest["version"], manifest["latest"]));
			if (version.Length == 0)
				throw new FormatException("更新清单缺少版本号");
			bool newer = Newer(version);
			string sha = Py.SS(manifest["sha256"]).ToLowerInvariant();
			string address = (Py.Or(manifest["url"], manifest["download"]) as string ?? "").Trim();
			string error = newer && !ValidSha256(sha) ? "更新清单缺少有效 SHA-256，已拒绝自动更新"
				: newer && address.Length == 0 ? "更新清单没有下载地址" : IncompatiblePackageMessage(address);
			return PyDict.Of("ok", error.Length == 0, "current", AppInfo.APP_VERSION, "latest", version,
				"has_update", newer && error.Length == 0,
				"message", error.Length != 0 ? error : (newer ? "发现 " + version : "已是最新版本"),
				"notes", Py.S(Py.Or(manifest["notes"], manifest["changelog"])), "url", address, "sha256", sha);
		}
		catch (Exception e)
		{
			return PyDict.Of("ok", false, "current", AppInfo.APP_VERSION, "latest", AppInfo.APP_VERSION, "has_update", false, "message", "检查更新失败: " + Py.ExcStr(e), "notes", "", "url", "");
		}
	}

	/// <summary>取清单的注入点(测试替身;为空时走真实 HTTP)。与仓库既有的 News.CachePathOverride / MdView.UrlOpener 同一种做法。</summary>
	internal static Func<string, object?>? JsonFetcher { get; set; }

	/// <summary>自身目标的注入点(测试用;为空时按运行形态判定)。</summary>
	internal static string TargetOverride { get; set; } = "";

	/// <summary>
	/// 要接管的文件:**AppImage 走 `$APPIMAGE`** —— 那是磁盘上那个 `.AppImage` 本身,
	/// 不是运行时解包出来的 `/tmp/.mount_*` 挂载路径(用后者替换等于往临时目录写,毫无意义)。
	/// 自包含单文件取进程自己的可执行路径；散装 DLL 不接管 dotnet 或 apphost。
	/// </summary>
	public static string UpdateTarget()
	{
		if (TargetOverride.Length > 0)
		{
			return TargetOverride;
		}
		string? appImage = CurrentAppImage();
		if (appImage != null) return appImage;
		// Loose DLL builds run inside an apphost or the shared dotnet runtime. Neither is a standalone launcher package.
		// Location is intentionally empty for the bundled entry assembly of a published single-file launcher.
		if (System.Reflection.Assembly.GetEntryAssembly()?.Location != "")
		{
			return "";
		}
		string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
		// 运行中的二进制被删过(常见于"先删后换"的自更新),此时路径已不可用
		return (exe.EndsWith("(deleted)", StringComparison.Ordinal) || !File.Exists(exe)) ? "" : exe;
	}

	/// <summary>当前是不是 AppImage 形态运行(用于给用户一句准确的提示)。</summary>
	public static bool IsAppImage() => CurrentAppImage() != null;

	private static string? CurrentAppImage() => Shortcut.MountedAppImage(Environment.ProcessPath,
		Environment.GetEnvironmentVariable("APPDIR"), Environment.GetEnvironmentVariable("APPIMAGE"));

	/// <summary>
	/// 能不能安全替换:替换是**同目录改名**(rename),所以要的是**目标目录可写**,不是目标文件可写。
	/// 用"在目标目录建一个探针文件再删掉"来实测 —— 比猜权限位可靠(`/opt/TipCL` 就是典型的 root 属主目录)。
	/// </summary>
	public static bool CanReplace(string target)
	{
		try
		{
			if (target.Length == 0 || !File.Exists(target))
			{
				return false;
			}
			string dir = System.IO.Path.GetDirectoryName(target) ?? "";
			if (dir.Length == 0)
			{
				return false;
			}
			string probe = System.IO.Path.Combine(dir, ".tipcl-write-probe-" + Guid.NewGuid().ToString("N").Substring(0, 8));
			File.WriteAllText(probe, "probe");
			File.Delete(probe);
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>
	/// 装更新(Linux 版:**当场替换**,不像 Windows 那样等进程退出再用 PowerShell 换 exe)。
	///
	/// 为什么 Linux 可以当场换:运行中的可执行文件在 Linux 上被换掉是安全的 ——
	/// 进程继续用旧 inode,新文件占的是目录项;AppImage 更宽松(运行时用的是解包挂载,磁盘上那个文件没人占)。
	/// 所以这里下载包 → 同目录写 `*.new` → **原子 rename 覆盖** → 提示重启(或直接重启)。
	///
	/// 目标目录不可写(典型:`.deb` 装到 `/opt/TipCL`)时**不硬来**:返回 `mode=download-only`,
	/// 把包留在下载目录并告诉用户该怎么装完 —— 系统包管理器管的东西不该被应用偷偷替换。
	/// </summary>
	public static PyDict ApplyStaged(string package, bool restart)
	{
		string pkg = Utils.AbsPath(package);
		if (!File.Exists(pkg))
		{
			throw new RuntimeError("更新包不存在: " + pkg);
		}
		string target = UpdateTarget();
		if (!CanReplace(target))
		{
			return PyDict.Of(
				"ok", false,
				"mode", "download-only",
				"target", target,
				"package", pkg,
				"message", "更新包已下载: " + pkg + (target.Length == 0
					? "\n当前运行方式不支持就地更新，请手动安装。"
					: "\n当前文件不可写(" + target + "),通常是用 .deb 装的。请用包管理器安装,或手动替换。"));
		}
		string staged = target + ".new";
		File.Copy(pkg, staged, overwrite: true);
		// 权限跟着旧文件走:下载下来的包是 0644,不补可执行位替换完就跑不起来了
		if (!OperatingSystem.IsWindows())
		{
			// CA1416:这两个 API 只在 Unix 上有实现(本移植只跑 Linux,但分析器要求显式守卫)
			try
			{
				File.SetUnixFileMode(staged, File.GetUnixFileMode(target));
			}
			catch (Exception)
			{
			}
		}
		File.Move(staged, target, overwrite: true);
		bool restarted = false;
		string message = "已更新,重启启动器即可生效。";
		if (restart)
		{
			message = I18nCore.Tr("已更新") + "\n" + I18nCore.Tr("无法拉起新进程，请手动关闭后重新打开");
			try
			{
				using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
				{
					FileName = target,
					UseShellExecute = false,
				});
				restarted = process != null;
				if (restarted) message = "已更新,正在重新启动。";
			}
			catch (Exception ex)
			{
				message += "\n" + ex.Message;
			}
		}
		return PyDict.Of(
			"ok", true,
			"restarted", restarted,
			"mode", IsAppImage() ? "appimage" : "inplace",
			"target", target,
			"package", pkg,
			"message", message);
	}

	public static string Download(PyDict info, DownloadManager dm = null)
	{
		string text = Py.Str(Py.Or(info?["url"], ""));
		if (text.Length == 0)
		{
			throw new RuntimeError("更新清单没有下载地址");
		}
		string text2 = Py.Lower(Py.Strip(Py.Str(Py.Or(info?["sha256"], ""))));
		if (!ValidSha256(text2))
		{
			throw new RuntimeError("更新包缺少有效 SHA-256，已拒绝下载");
		}
		string incompatible = IncompatiblePackageMessage(text);
		if (incompatible.Length != 0) throw new RuntimeError(incompatible);
		dm = dm ?? new DownloadManager(4L);
		string text3 = PPath.Join(Utils.ROOT, "cache", "TipCL-" + Py.Str(Py.Or(info["latest"], "update")) + ".bin");
		DownloadManager downloadManager = dm;
		string sha = text2;
		// 官方地址由 Mirrors.GithubCandidates 排第一，配置的镜像只作回退；
		// 传短超时让每个候选源失败即换（sha256 仍由 Download 与下面这次复核双重校验）。
		downloadManager.Download(text, text3, null, null, force: false, DOWNLOAD_TIMEOUT, null, sha);
		if (Utils.Sha256File(text3).ToLowerInvariant() != text2)
		{
			try
			{
				File.Delete(Utils.AbsPath(text3));
			}
			catch (Exception)
			{
			}
			throw new RuntimeError("更新包 SHA-256 校验失败");
		}
		return text3;
	}
}
