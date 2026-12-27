// Linux 版 Node 运行时（DESIGN §3.1）：找 node、按需下载便携版、释放内置宿主脚本。
// 参考 Windows 版 src/TipCL/Core/Plugins/NodeRuntime.cs；差异只有平台本身：
//   · 便携版是 node-vX-linux-<arch>.tar.gz（不是 win-x64.zip），解压走系统 `tar -xzf`；
//   · 解出来是 <prefix>/bin/node（不是 <prefix>/node.exe），npm-cli.js 在 <prefix>/lib/node_modules；
//   · 便携版目录是 runtime/node，和 Windows 侧同名字段（PluginDirs.NodeDir），不另起契约。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Formats.Tar;
using System.Net.Http;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Node 运行时：找 node、按需下载便携版、释放内置宿主脚本。
/// 安装和启动共用便携运行时，npm 依赖在暂存目录准备。
/// </summary>
public static partial class NodeRuntime
{
	public const int MinMajor = 22;

	/// <summary>便携版只允许用户确认的 Node 官方来源。</summary>
	private const string OfficialNode = "https://nodejs.org/dist/";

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
			psi.Environment.Remove("NODE_OPTIONS");
			psi.Environment.Remove("NODE_PATH");
			psi.ArgumentList.Add("--version");
			using Process p = Process.Start(psi);
			if (p == null)
			{
				return null;
			}
			var timer = Stopwatch.StartNew();
			var output = p.StandardOutput.ReadToEndAsync();
			_ = p.StandardError.ReadToEndAsync();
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
			// A version-manager shim can exit while a helper still owns stdout.
			int remaining = timeoutMs == -1 ? -1 : (int)Math.Max(0L, timeoutMs - timer.ElapsedMilliseconds);
			if (!output.Wait(remaining)) return null;
			string v = output.GetAwaiter().GetResult().Trim();
			return SemVer.IsValid(v) ? v.TrimStart('v', 'V') : null;
		}
		catch (Exception)
		{
			return null;
		}
	}

	/// <summary>在 PATH 里找可执行文件。</summary>
	public static string FindOnPath(string exe) => PathCandidates(exe).FirstOrDefault();

	private static IEnumerable<string> PathCandidates(string exe)
	{
		var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
		{
			if (string.IsNullOrWhiteSpace(dir)) continue;
			string p;
			try
			{
				p = Path.Combine(dir.Trim().Trim('"'), exe);
				if (!(Path.IsPathFullyQualified(p)) || !File.Exists(p)) continue;
			}
			catch (ArgumentException) { continue; }
			if (seen.Add(p)) yield return p;
		}
	}

	/// <summary>
	/// 找可用的 Node（major ≥ <see cref="MinMajor"/>）：TIPCL_NODE → 系统 PATH → runtime/node。
	/// 都没有返回 null（需要下载）。
	/// </summary>
	public static NodeInfo Locate(PluginDirs dirs) => Locate(dirs, "");

	private static NodeInfo Locate(PluginDirs dirs, string range)
	{
		string env = Environment.GetEnvironmentVariable("TIPCL_NODE");
		if (!string.IsNullOrEmpty(env) && Path.IsPathFullyQualified(env) && File.Exists(env))
		{
			NodeInfo info = Checked(env, "env");
			if (info != null && Satisfies(info.Version, range))
			{
				return info;
			}
		}
		foreach (string sys in PathCandidates(ExeName))
		{
			NodeInfo info2 = Checked(sys, "system");
			if (info2 != null && Satisfies(info2.Version, range))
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
			if (info3 != null && Satisfies(info3.Version, range))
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
			if (parts.Length == 2 && parts[1].StartsWith("node-v", StringComparison.Ordinal) && parts[1].EndsWith("-" + platform + ext, StringComparison.Ordinal) && parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit) &&
				System.Text.RegularExpressions.Regex.IsMatch(parts[1], @"\Anode-v[0-9]+\.[0-9]+\.[0-9]+-[a-z0-9-]+\.(?:zip|tar\.gz)\z"))
			{
				return (parts[1], parts[0].ToLowerInvariant());
			}
		}
		return (null, null);
	}

	/// <summary>
	/// 下载便携版 Node <see cref="MinMajor"/> 到 runtime/node：用户确认后从官方站点取 SHASUMS256 → 下载 tarball →
	/// 校验 sha256 → 受限解压 → 挪到 runtime/node。只支持 nodejs.org 有预编译包的平台。
	/// </summary>
	public static NodeInfo Download(PluginDirs dirs, DownloadManager dm, Action<string> log, string platform = null, int major = MinMajor, string requiredRange = "")
	{
		lock (ProvisionLock)
        using (AcquireProvisionLock(dirs, dm.Token))
            return DownloadCore(dirs, dm, log, platform, major, requiredRange);
	}

	private static NodeInfo DownloadCore(PluginDirs dirs, DownloadManager dm, Action<string> log, string platform = null, int major = MinMajor, string requiredRange = "")
	{
		string current = PlatformOf(RuntimeInformation.ProcessArchitecture);
		if ((platform != null && platform != current) || major is not (22 or 24 or 26))
			throw new ValueError("Unsupported Node platform or channel");
		platform = current;
		var token = dm.Token;
		string channel = OfficialNode + "latest-v" + major + ".x/";
		using var client = DownloadClient();
		byte[] index = Fetch(client, new Uri(channel + "SHASUMS256.txt"), 1024 * 1024, token);
		var (file, sha) = PickFromShasums(Encoding.ASCII.GetString(index), platform,
			platform.StartsWith("win-", StringComparison.Ordinal) ? ".zip" : ".tar.gz");
		if (file == null) throw new RuntimeError("No valid Node checksum for " + platform);
		string version = file.Split('-')[1].TrimStart('v');
		if (!Satisfies(version, requiredRange) || SemVer.TryParse(version)?.Major != major)
			throw new RuntimeError("Node " + version + " does not satisfy " + requiredRange);
		log?.Invoke("Node " + version + " · " + platform + " · SHA-256 " + sha);

		string temp = Path.Combine(dirs.RuntimeRoot, ".download-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(temp);
		try
		{
			string archive = Path.Combine(temp, file);
			byte[] bytes = Fetch(client, new Uri(OfficialNode + "v" + version + "/" + file), 128 * 1024 * 1024, token);
			if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), sha, StringComparison.OrdinalIgnoreCase))
				throw new RuntimeError("Node SHA-256 mismatch");
			token.ThrowIfCancellationRequested();
			File.WriteAllBytes(archive, bytes);
			InstallArchive(dirs, archive, file, log, requiredRange, version, token);
			return new NodeInfo { Path = PortableExe(dirs), Version = version, Source = "portable" };
		}
		finally { try { Utils.RemoveTree(temp); } catch { } }
	}

	internal static HttpClient DownloadClient() => new(new HttpClientHandler
	{
		AllowAutoRedirect = false, UseDefaultCredentials = false, UseCookies = false,
	}) { Timeout = TimeSpan.FromMinutes(3) };

	internal static byte[] Fetch(HttpClient client, Uri url, int limit, CancellationToken token)
	{
		if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo != "" ||
			url.Fragment != "" || url.Host is not ("nodejs.org" or "registry.npmjs.org"))
			throw new ValueError("Unsupported package origin");
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
		deadline.CancelAfter(TimeSpan.FromMinutes(3));
		using var request = new HttpRequestMessage(HttpMethod.Get, url);
		using var reply = client.Send(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
		reply.EnsureSuccessStatusCode();
		if (reply.Content.Headers.ContentLength > limit) throw new ValueError("Package too large");
		using var stream = reply.Content.ReadAsStream(deadline.Token);
		using var data = new MemoryStream();
		var buffer = new byte[64 * 1024];
		while (true)
		{
			int count = stream.ReadAsync(buffer.AsMemory(), deadline.Token).AsTask().GetAwaiter().GetResult();
			if (count == 0) break;
			if (data.Length + count > limit) throw new ValueError("Package too large");
			data.Write(buffer, 0, count);
		}
		return data.ToArray();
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
	/// 使用 .NET TarFile 保留归档内部的 bin/npm、bin/npx 链接。
	/// </summary>
	internal static string InstallArchive(PluginDirs dirs, string archive, string file = null, Action<string> log = null)
        => InstallArchive(dirs, archive, file, log, "", null, default);

    private static string InstallArchive(PluginDirs dirs, string archive, string file, Action<string> log,
        string requiredRange, string offeredVersion, CancellationToken token)
	{
		Directory.CreateDirectory(dirs.RuntimeRoot);
		string tmp = Path.Combine(dirs.RuntimeRoot, ".extract-" + Guid.NewGuid().ToString("N").Substring(0, 8));
		try
		{
			Directory.CreateDirectory(tmp);
			token.ThrowIfCancellationRequested();
			if ((file ?? archive).EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
				Utils.SafeExtractZip(archive, tmp);
			else
			{
				using var archiveStream = File.OpenRead(archive);
				using var gzip = new GZipStream(archiveStream, CompressionMode.Decompress);
				TarFile.ExtractToDirectory(gzip, tmp, overwriteFiles: false);
			}
			token.ThrowIfCancellationRequested();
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
			CommitRuntime(inner, dirs.NodeDir, OperatingSystem.IsWindows() ? "node.exe" : Path.Combine("bin", "node"), requiredRange, offeredVersion);
			string installed = PortableExe(dirs);
			if (installed == null)
			{
				throw new RuntimeError("Node 安装包解压后结构不对：缺少 bin/node");
			}
			return offeredVersion ?? VersionFromTarball(file) ?? "0.0.0";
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
		if (!string.IsNullOrEmpty(devDir) && Path.IsPathFullyQualified(devDir) && ExtensionPacks.IsEnabled(ExtensionPacks.DevTools) && File.Exists(Path.Combine(devDir, "host.mjs")))
		{
			return Path.Combine(devDir, "host.mjs");
		}
		Dictionary<string, string> res = HostResources();
		if (res.Count == 0)
		{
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
		if (Directory.Exists(dirs.HostDir) && (File.GetAttributes(dirs.HostDir) & FileAttributes.ReparsePoint) != 0)
            throw new RuntimeError("The Node host may not be a linked directory.");
        // The version stamp is an optimization, not a trust root.
        if (File.Exists(verFile) && File.Exists(hostMjs) && new FileInfo(verFile).Length == hash.Length &&
            File.ReadAllText(verFile).Trim() == hash && res.All(item =>
            {
                string file = Path.Combine(dirs.HostDir, item.Key);
                byte[] expected = CoreResources.ReadByResourceName(item.Value);
                return File.Exists(file) && expected != null && new FileInfo(file).Length == expected.Length &&
                    (File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0 && File.ReadAllBytes(file).SequenceEqual(expected);
            }))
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
