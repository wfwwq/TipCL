// Linux 版 Node 运行时（DESIGN §3.1）：找 node、按需下载便携版、释放内置宿主脚本。
// 参考 Windows 版 src/TipCL/Core/Plugins/NodeRuntime.cs；差异只有平台本身：
//   · 便携版是 node-vX-linux-<arch>.tar.gz（不是 win-x64.zip），解压走系统 `tar -xzf`；
//   · 解出来是 <prefix>/bin/node（不是 <prefix>/node.exe），npm-cli.js 在 <prefix>/lib/node_modules；
//   · 便携版目录是 runtime/node，和 Windows 侧同名字段（PluginDirs.NodeDir），不另起契约。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Node 运行时：找 node、按需下载便携版、释放内置宿主脚本。
/// 只做第一阶段需要的事（定位 / 下载 / 解压 / 释放宿主）；<c>npm install</c> 留给后续。
/// </summary>
public static class NodeRuntime
{
	public const int MinMajor = 22;

	/// <summary>便携版下载源（按顺序尝试）。</summary>
	public static readonly string[] Mirrors = new string[2] { "https://npmmirror.com/mirrors/node/", "https://nodejs.org/dist/" };

	/// <summary>内置宿主脚本资源前缀（csproj：LogicalName = TipCL.Core.plugin-host.%(Filename)%(Extension)）。</summary>
	public const string HostResourcePrefix = "TipCL.Core.plugin-host.";

	public sealed class NodeInfo
	{
		public string Path;

		public string Version;

		/// <summary>system | portable | env</summary>
		public string Source;

		public long Major
		{
			get
			{
				SemVer v = SemVer.TryParse(Version);
				return (v == null) ? 0 : v.Major;
			}
		}
	}

	private static string ExeName => OperatingSystem.IsWindows() ? "node.exe" : "node";

	/// <summary>nodejs.org 的发布平台名（node-vX-&lt;platform&gt;.tar.gz / .zip）。</summary>
	public static string PlatformOf(Architecture arch)
	{
		string os = OperatingSystem.IsMacOS() ? "darwin" : (OperatingSystem.IsWindows() ? "win" : "linux");
		switch (arch)
		{
		case Architecture.X64:
			return os + "-x64";
		case Architecture.Arm64:
			return os + "-arm64";
		case Architecture.Arm:
			if (os != "linux")
			{
				break; // nodejs.org 只有 linux-armv7l,没有 darwin / win 的 32 位 arm 包
			}
			return "linux-armv7l";
		case Architecture.Ppc64le:
			if (os != "linux")
			{
				break;
			}
			return "linux-ppc64le";
		case Architecture.S390x:
			if (os != "linux")
			{
				break;
			}
			return "linux-s390x";
		default:
			break;
		}
		throw new RuntimeError("当前平台（" + os + "/" + arch + "）没有 Node 便携版，请自行安装 Node " + MinMajor + " 或更高版本");
	}

	/// <summary>运行 node --version，失败返回 null（版本号去掉前导 v）。</summary>
	public static string ProbeVersion(string nodePath, int timeoutMs = 8000)
	{
		try
		{
			ProcessStartInfo psi = new ProcessStartInfo(nodePath)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = new UTF8Encoding(false),
				StandardErrorEncoding = new UTF8Encoding(false)
			};
			psi.ArgumentList.Add("--version");
			using Process p = Process.Start(psi);
			if (p == null)
			{
				return null;
			}
			string output = p.StandardOutput.ReadToEnd();
			p.StandardError.ReadToEnd();
			if (!p.WaitForExit(timeoutMs))
			{
				try
				{
					p.Kill();
				}
				catch (Exception)
				{
				}
				return null;
			}
			if (p.ExitCode != 0)
			{
				return null;
			}
			string v = output.Trim();
			return SemVer.IsValid(v) ? v.TrimStart('v', 'V') : null;
		}
		catch (Exception)
		{
			return null;
		}
	}

	/// <summary>在 PATH 里找可执行文件。</summary>
	public static string FindOnPath(string exe)
	{
		string path = Environment.GetEnvironmentVariable("PATH") ?? "";
		foreach (string dir in path.Split(Path.PathSeparator))
		{
			if (string.IsNullOrWhiteSpace(dir))
			{
				continue;
			}
			try
			{
				string p = Path.Combine(dir.Trim().Trim('"'), exe);
				if (File.Exists(p))
				{
					return p;
				}
			}
			catch (Exception)
			{
			}
		}
		return null;
	}

	/// <summary>
	/// 找可用的 Node（major ≥ <see cref="MinMajor"/>）：TIPCL_NODE → 系统 PATH → runtime/node。
	/// 都没有返回 null（需要下载）。
	/// </summary>
	public static NodeInfo Locate(PluginDirs dirs)
	{
		string env = Environment.GetEnvironmentVariable("TIPCL_NODE");
		if (!string.IsNullOrEmpty(env) && File.Exists(env))
		{
			NodeInfo info = Checked(env, "env");
			if (info != null)
			{
				return info;
			}
		}
		string sys = FindOnPath(ExeName);
		if (sys != null)
		{
			NodeInfo info2 = Checked(sys, "system");
			if (info2 != null)
			{
				return info2;
			}
		}
		string[] candidates = OperatingSystem.IsWindows()
			? new[] { Path.Combine(dirs.NodeDir, ExeName) }
			: new[] { Path.Combine(dirs.NodeDir, "bin", ExeName), Path.Combine(dirs.NodeDir, ExeName) };
		foreach (string portable in candidates)
		{
			if (!File.Exists(portable))
			{
				continue;
			}
			NodeInfo info3 = Checked(portable, "portable");
			if (info3 != null)
			{
				return info3;
			}
		}
		return null;
	}

	private static NodeInfo Checked(string path, string source)
	{
		string v = ProbeVersion(path);
		if (v == null || (SemVer.TryParse(v)?.Major ?? 0) < MinMajor)
		{
			return null;
		}
		return new NodeInfo
		{
			Path = path,
			Version = v,
			Source = source
		};
	}

	/// <summary>从 SHASUMS256.txt 里挑出目标平台 tarball 的文件名和 sha256。</summary>
	public static (string file, string sha256) PickFromShasums(string shasums, string platform, string ext = ".tar.gz")
	{
		foreach (string line in (shasums ?? "").Split('\n'))
		{
			string[] parts = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length == 2 && parts[1].StartsWith("node-v", StringComparison.Ordinal) && parts[1].EndsWith("-" + platform + ext, StringComparison.Ordinal) && parts[0].Length == 64)
			{
				return (parts[1], parts[0].ToLowerInvariant());
			}
		}
		return (null, null);
	}

	/// <summary>
	/// 下载便携版 Node <see cref="MinMajor"/> 到 runtime/node：镜像取 SHASUMS256 → 下载 tarball →
	/// 校验 sha256 → 系统 tar 解压 → 挪到 runtime/node。只支持 nodejs.org 有预编译包的平台。
	/// </summary>
	public static NodeInfo Download(PluginDirs dirs, DownloadManager dm, Action<string> log, string platform = null)
	{
		platform = platform ?? PlatformOf(RuntimeInformation.ProcessArchitecture);
		Exception last = null;
		foreach (string mirror in Mirrors)
		{
			try
			{
				string baseUrl = mirror + "latest-v" + MinMajor + ".x/";
				log?.Invoke("获取 Node 版本信息：" + baseUrl);
				string shasums = Net.GetText(baseUrl + "SHASUMS256.txt", 6.0, 30.0);
				var (file, sha) = PickFromShasums(shasums, platform);
				if (file == null)
				{
					throw new RuntimeError("SHASUMS256.txt 里没有 " + platform + " 的 tar.gz");
				}
				string downloadDir = Path.Combine(dirs.RuntimeRoot, ".download");
				Directory.CreateDirectory(downloadDir);
				string tarPath = Path.Combine(downloadDir, file);
				log?.Invoke("下载 " + file);
				dm.Download(baseUrl + file, tarPath, null, null, force: false, null, null, sha, null, expand: false);
				string actual = Utils.Sha256File(tarPath);
				if (!string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
				{
					try
					{
						File.Delete(tarPath);
					}
					catch (Exception)
					{
					}
					throw new RuntimeError("Node 安装包校验失败（sha256 不符）");
				}
				log?.Invoke("解压 Node…");
				string version = InstallArchive(dirs, tarPath, file);
				try
				{
					File.Delete(tarPath);
				}
				catch (Exception)
				{
				}
				string exe = PortableExe(dirs);
				if (exe == null)
				{
					throw new RuntimeError("Node 安装包解压后找不到 bin/node");
				}
				string probed = ProbeVersion(exe);
				if (probed != null)
				{
					version = probed;
				}
				log?.Invoke("Node " + version + " 已就绪");
				return new NodeInfo
				{
					Path = exe,
					Version = version,
					Source = "portable"
				};
			}
			catch (Exception ex) when (!(ex is TaskCancelled) && !(ex is OperationCanceledException))
			{
				last = ex;
				log?.Invoke("从 " + mirror + " 下载失败：" + Py.ExcStr(ex));
			}
		}
		throw new RuntimeError("下载 Node 失败：" + ((last != null) ? Py.ExcStr(last) : "未知错误"));
	}

	public static string PortableExe(PluginDirs dirs)
	{
		string[] candidates = OperatingSystem.IsWindows()
			? new[] { Path.Combine(dirs.NodeDir, ExeName) }
			: new[] { Path.Combine(dirs.NodeDir, "bin", ExeName), Path.Combine(dirs.NodeDir, ExeName) };
		return candidates.FirstOrDefault(File.Exists);
	}

	/// <summary>
	/// 把 node-vX-linux-&lt;arch&gt;.tar.gz 解压并安装到 runtime/node。返回包名里的版本号（拿不到就用 "0.0.0"）。
	/// 解压用系统 <c>tar -xzf</c>：tarball 里的 bin/npm、bin/npx 是符号链接，自己写的解包器会把它们丢掉。
	/// </summary>
	public static string InstallArchive(PluginDirs dirs, string archive, string file = null, Action<string> log = null)
	{
		string tarExe = FindOnPath("tar");
		if (tarExe == null)
		{
			throw new RuntimeError("找不到系统 tar，无法解压 Node 安装包（请安装 tar 或自行安装 Node " + MinMajor + "+）");
		}
		Directory.CreateDirectory(dirs.RuntimeRoot);
		string tmp = Path.Combine(dirs.RuntimeRoot, ".extract-" + Guid.NewGuid().ToString("N").Substring(0, 8));
		try
		{
			Directory.CreateDirectory(tmp);
			int code = Utils.RunProcess(new[] { tarExe, "-xzf", Path.GetFullPath(archive), "-C", tmp }, tmp, log, 300.0);
			if (code != 0)
			{
				throw new RuntimeError("解压 Node 安装包失败（tar 退出码 " + code + "）");
			}
			string inner = Directory.GetDirectories(tmp).FirstOrDefault((string d) => File.Exists(Path.Combine(d, "bin", "node")) || File.Exists(Path.Combine(d, "node.exe"))) ?? tmp;
			string exe = OperatingSystem.IsWindows()
				? Path.Combine(inner, "node.exe")
				: Path.Combine(inner, "bin", "node");
			if (!File.Exists(exe))
			{
				throw new RuntimeError("Node 安装包里没有 bin/node：" + (file ?? archive));
			}
			if (!OperatingSystem.IsWindows())
			{
				// tar 会还原权限位；再兜一次，免得 umask 把可执行位吃掉
				File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
			}
			if (Directory.Exists(dirs.NodeDir))
			{
				Utils.RemoveTree(dirs.NodeDir);
			}
			Directory.Move(inner, dirs.NodeDir);
			string installed = PortableExe(dirs);
			if (installed == null)
			{
				throw new RuntimeError("Node 安装包解压后结构不对：缺少 bin/node");
			}
			return VersionFromTarball(file) ?? "0.0.0";
		}
		finally
		{
			try
			{
				Utils.RemoveTree(tmp);
			}
			catch (Exception)
			{
			}
		}
	}

	/// <summary>node-v22.11.0-linux-x64.tar.gz → 22.11.0；不认识的形状返回 null。</summary>
	public static string VersionFromTarball(string file)
	{
		string name = Path.GetFileName(file ?? "");
		if (!name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
		{
			return null;
		}
		string[] parts = name.Split('-');
		if (parts.Length >= 3 && parts[0] == "node")
		{
			string v = parts[1].TrimStart('v');
			if (SemVer.IsValid(v))
			{
				return v;
			}
		}
		return null;
	}

	/// <summary>内置宿主脚本资源：相对路径 → 资源名。</summary>
	public static Dictionary<string, string> HostResources()
	{
		Dictionary<string, string> r = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (string n in typeof(NodeRuntime).Assembly.GetManifestResourceNames())
		{
			if (!n.StartsWith(HostResourcePrefix, StringComparison.Ordinal))
			{
				continue;
			}
			string rel = n.Substring(HostResourcePrefix.Length).Replace('\\', '/');
			if (rel.Length > 0 && PluginManifest.IsSafeRelPath(rel))
			{
				r[rel] = n;
			}
		}
		return r;
	}

	/// <summary>
	/// 把内置宿主脚本释放到 runtime/plugin-host。内容哈希写在 .version 里，相同就不覆盖。
	/// 环境变量 TIPCL_PLUGIN_HOST_DIR 指向开发目录时直接用它。返回 host.mjs 路径。
	/// </summary>
	public static string ExtractHost(PluginDirs dirs)
	{
		string devDir = Environment.GetEnvironmentVariable("TIPCL_PLUGIN_HOST_DIR");
		if (!string.IsNullOrEmpty(devDir) && File.Exists(Path.Combine(devDir, "host.mjs")))
		{
			return Path.Combine(devDir, "host.mjs");
		}
		Dictionary<string, string> res = HostResources();
		if (res.Count == 0)
		{
			string existing = Path.Combine(dirs.HostDir, "host.mjs");
			if (File.Exists(existing))
			{
				return existing;
			}
			throw new RuntimeError("程序里没有内置 Node 宿主脚本（plugin-host）");
		}
		string hash;
		using (SHA256 sha = SHA256.Create())
		{
			foreach (KeyValuePair<string, string> kv in res.OrderBy((KeyValuePair<string, string> x) => x.Key, StringComparer.Ordinal))
			{
				byte[] nameBytes = Encoding.UTF8.GetBytes(kv.Key + "\n");
				sha.TransformBlock(nameBytes, 0, nameBytes.Length, null, 0);
				byte[] data = CoreResources.ReadByResourceName(kv.Value) ?? new byte[0];
				sha.TransformBlock(data, 0, data.Length, null, 0);
			}
			sha.TransformFinalBlock(new byte[0], 0, 0);
			hash = Utils.Hex(sha.Hash);
		}
		string hostMjs = Path.Combine(dirs.HostDir, "host.mjs");
		string verFile = Path.Combine(dirs.HostDir, ".version");
		if (File.Exists(verFile) && File.Exists(hostMjs) && File.ReadAllText(verFile).Trim() == hash)
		{
			return hostMjs;
		}
		Directory.CreateDirectory(dirs.RuntimeRoot);
		string tmp = dirs.HostDir + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
		try
		{
			Directory.CreateDirectory(tmp);
			foreach (KeyValuePair<string, string> kv2 in res)
			{
				string dest = Path.Combine(tmp, kv2.Key.Replace('/', Path.DirectorySeparatorChar));
				Directory.CreateDirectory(Path.GetDirectoryName(dest));
				File.WriteAllBytes(dest, CoreResources.ReadByResourceName(kv2.Value) ?? new byte[0]);
			}
			File.WriteAllText(Path.Combine(tmp, ".version"), hash, new UTF8Encoding(false));
			if (Directory.Exists(dirs.HostDir))
			{
				Utils.ForceRemoveTree(dirs.HostDir, 2);
			}
			try
			{
				Directory.Move(tmp, dirs.HostDir);
			}
			catch (Exception)
			{
				// 正式目录被占：用临时目录里的完整副本跑（内容一致，只是路径不同）
				return Path.Combine(tmp, "host.mjs");
			}
			return hostMjs;
		}
		catch (Exception ex)
		{
			try
			{
				Utils.RemoveTree(tmp);
			}
			catch (Exception)
			{
			}
			throw new RuntimeError("释放 Node 宿主脚本到 " + dirs.HostDir + " 失败：" + Py.ExcStr(ex));
		}
	}
}
