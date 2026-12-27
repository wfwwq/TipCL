using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Node 运行时（DESIGN §3.1）：找 node、按需下载便携版、释放内置宿主脚本、跑 npm install。
/// </summary>
public static class NodeRuntime
{
	public const int MinMajor = 22;

	/// <summary>便携版下载源（按顺序尝试）。</summary>
	public static readonly string[] Mirrors = new string[2] { "https://npmmirror.com/mirrors/node/", "https://nodejs.org/dist/" };

	/// <summary>内置宿主脚本资源前缀（csproj 里 LogicalName = TipCL.Core.plugin-host.%(RecursiveDir)%(Filename)%(Extension)）。</summary>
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

	private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

	private static string ExeName => IsWindows ? "node.exe" : "node";

	/// <summary>运行 node --version，失败返回 null。</summary>
	public static string ProbeVersion(string nodePath, int timeoutMs = 8000)
	{
		try
		{
			ProcessStartInfo psi = new ProcessStartInfo(nodePath, "--version")
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			using Process p = Process.Start(psi);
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
			if (p.ExitCode != 0) return null;
			// A version-manager shim can exit while a helper still owns stdout.
			int remaining = timeoutMs == -1 ? -1 : (int)Math.Max(0L, timeoutMs - timer.ElapsedMilliseconds);
			if (!output.Wait(remaining)) return null;
			string v = output.GetAwaiter().GetResult().Trim();
			return SemVer.IsValid(v) ? v.TrimStart('v') : null;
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
		var seen = new HashSet<string>(IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
		foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
		{
			if (string.IsNullOrWhiteSpace(dir)) continue;
			string p;
			try
			{
				p = System.IO.Path.Combine(dir.Trim().Trim('"'), exe);
				if (!(System.IO.Path.IsPathRooted(p) && (!IsWindows || System.IO.Path.GetPathRoot(p).Length > 2)) || !File.Exists(p)) continue;
			}
			catch (ArgumentException) { continue; }
			if (seen.Add(p)) yield return p;
		}
	}

	/// <summary>
	/// 找可用的 Node（≥22）：TIPCL_NODE 环境变量 → 系统 PATH → runtime/node。都没有返回 null（需要下载）。
	/// </summary>
	public static NodeInfo Locate(PluginDirs dirs)
	{
		string env = Environment.GetEnvironmentVariable("TIPCL_NODE");
		if (!string.IsNullOrEmpty(env) && File.Exists(env))
		{
			string ve = ProbeVersion(env);
			if (ve != null && SemVer.TryParse(ve).Major >= MinMajor)
			{
				return new NodeInfo
				{
					Path = env,
					Version = ve,
					Source = "env"
				};
			}
		}
		foreach (string sys in PathCandidates(ExeName))
		{
			string v = ProbeVersion(sys);
			if (v != null && SemVer.TryParse(v).Major >= MinMajor)
			{
				return new NodeInfo
				{
					Path = sys,
					Version = v,
					Source = "system"
				};
			}
		}
		string portable = System.IO.Path.Combine(dirs.NodeDir, ExeName);
		if (!IsWindows && !File.Exists(portable))
		{
			portable = System.IO.Path.Combine(dirs.NodeDir, "bin", "node");
		}
		if (File.Exists(portable))
		{
			string v2 = ProbeVersion(portable);
			if (v2 != null && SemVer.TryParse(v2).Major >= MinMajor)
			{
				return new NodeInfo
				{
					Path = portable,
					Version = v2,
					Source = "portable"
				};
			}
		}
		return null;
	}

	/// <summary>从 SHASUMS256.txt 里挑出 v22 win-x64 zip 的文件名和 sha256。</summary>
	public static (string file, string sha256) PickFromShasums(string shasums, string platform = "win-x64", string ext = ".zip")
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
	/// 下载便携版 Node 22 LTS 到 runtime/node（走 TipCL 下载器，校验 SHASUMS256）。只支持 Windows x64（其他平台抛错）。
	/// </summary>
	public static NodeInfo Download(PluginDirs dirs, DownloadManager dm, Action<string> log)
	{
		if (!IsWindows)
		{
			throw new RuntimeError("当前系统不支持自动下载 Node，请自行安装 Node " + MinMajor + " 或更高版本");
		}
		string platform = Environment.Is64BitOperatingSystem ? "win-x64" : "win-x86";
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
					throw new RuntimeError("SHASUMS256.txt 里没有 " + platform + " 的 zip");
				}
				string zip = System.IO.Path.Combine(dirs.RuntimeRoot, ".download", file);
				log?.Invoke("下载 " + file);
				dm.Download(baseUrl + file, zip, null, null, force: false, null, null, sha, null, expand: false);
				if (!string.Equals(Utils.Sha256File(zip), sha, StringComparison.OrdinalIgnoreCase))
				{
					try
					{
						File.Delete(zip);
					}
					catch (Exception)
					{
					}
					throw new RuntimeError("Node 安装包校验失败（sha256 不符）");
				}
				string tmp = dirs.NodeDir + ".tmp";
				if (Directory.Exists(tmp))
				{
					Utils.RemoveTree(tmp);
				}
				log?.Invoke("解压 Node…");
				Utils.SafeExtractZip(zip, tmp);
				// zip 里是 node-v22.x.y-win-x64/ 一层目录
				string inner = Directory.GetDirectories(tmp).FirstOrDefault((string d) => File.Exists(System.IO.Path.Combine(d, "node.exe"))) ?? tmp;
				if (Directory.Exists(dirs.NodeDir))
				{
					Utils.RemoveTree(dirs.NodeDir);
				}
				Directory.Move(inner, dirs.NodeDir);
				if (Directory.Exists(tmp))
				{
					Utils.RemoveTree(tmp);
				}
				try
				{
					File.Delete(zip);
				}
				catch (Exception)
				{
				}
				string exe = System.IO.Path.Combine(dirs.NodeDir, "node.exe");
				string v = ProbeVersion(exe) ?? file.Split('-')[1].TrimStart('v');
				log?.Invoke("Node " + v + " 已就绪");
				return new NodeInfo
				{
					Path = exe,
					Version = v,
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

	/// <summary>内置宿主脚本资源：相对路径 → 资源名。</summary>
	public static Dictionary<string, string> HostResources()
	{
		Dictionary<string, string> r = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (string n in typeof(NodeRuntime).Assembly.GetManifestResourceNames())
		{
			if (n.StartsWith(HostResourcePrefix, StringComparison.Ordinal))
			{
				string rel = n.Substring(HostResourcePrefix.Length).Replace('\\', '/');
				if (rel.Length > 0 && PluginManifest.IsSafeRelPath(rel))
				{
					r[rel] = n;
				}
			}
		}
		return r;
	}

	/// <summary>
	/// 把内置宿主脚本释放到 runtime/plugin-host。内容哈希写在 .version 里，相同就不覆盖。
	/// 环境变量 TIPCL_PLUGIN_HOST_DIR 指向开发目录时直接用它（宿主开发用）。返回 host.mjs 路径。
	/// </summary>
	public static string ExtractHost(PluginDirs dirs)
	{
		string devDir = Environment.GetEnvironmentVariable("TIPCL_PLUGIN_HOST_DIR");
		if (!string.IsNullOrEmpty(devDir) && File.Exists(System.IO.Path.Combine(devDir, "host.mjs")))
		{
			return System.IO.Path.Combine(devDir, "host.mjs");
		}
		Dictionary<string, string> res = HostResources();
		if (res.Count == 0)
		{
			string existing = System.IO.Path.Combine(dirs.HostDir, "host.mjs");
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
		string verFile = System.IO.Path.Combine(dirs.HostDir, ".version");
		string hostMjs = System.IO.Path.Combine(dirs.HostDir, "host.mjs");
		if (File.Exists(verFile) && File.ReadAllText(verFile).Trim() == hash && File.Exists(hostMjs))
		{
			return hostMjs;
		}
		// 以前固定写到 runtime/plugin-host.tmp 再 Directory.Move 过去:杀软 / 索引服务刚扫描新文件、
		// 上次残留的 .tmp 删不掉(只读属性、被占用)时 Move 直接报「对路径 plugin-host.tmp 的访问被拒绝」,
		// 整个扩展宿主起不来、所有 Node 扩展都「出错」。现在:每次用独立的临时目录名、清属性、Move 失败
		// 重试并退回逐文件覆盖;连覆盖都不行就直接用刚释放好的临时目录跑(内容完整,只是没挪到正式位置)。
		CleanupStaleHostTemps(dirs.HostDir);
		string tmp = WriteHostTo(dirs.HostDir + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8), res, hash, out Exception writeError);
		if (tmp == null)
		{
			// runtime 目录本身写不进去(权限 / 被重定向):退到系统临时目录
			string alt = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TipCL-plugin-host-" + hash.Substring(0, 12));
			string altHost = System.IO.Path.Combine(alt, "host.mjs");
			string altVer = System.IO.Path.Combine(alt, ".version");
			if (File.Exists(altVer) && File.ReadAllText(altVer).Trim() == hash && File.Exists(altHost))
			{
				return altHost;
			}
			if (WriteHostTo(alt, res, hash, out Exception altError) != null)
			{
				return altHost;
			}
			throw new RuntimeError("释放到 " + dirs.HostDir + " 失败（" + Py.ExcStr(writeError) + "），临时目录也写不进去（" + Py.ExcStr(altError) + "）。请检查杀毒软件是否拦截了 TipCL。");
		}
		if (Directory.Exists(dirs.HostDir))
		{
			// 旧宿主可能还在跑（文件被占用）：删不掉就逐个覆盖
			Utils.ForceRemoveTree(dirs.HostDir, 2);
		}
		for (int attempt = 0; attempt < 4 && !Directory.Exists(dirs.HostDir); attempt++)
		{
			try
			{
				Directory.Move(tmp, dirs.HostDir);
				return hostMjs;
			}
			catch (Exception) when (attempt < 3)
			{
				Thread.Sleep(200 * (attempt + 1));
			}
			catch (Exception)
			{
			}
		}
		try
		{
			CopyTree(tmp, dirs.HostDir);
			Utils.RemoveTree(tmp);
			return hostMjs;
		}
		catch (Exception)
		{
			// 正式位置写不进去:就地用临时目录里的完整副本
			return System.IO.Path.Combine(tmp, "host.mjs");
		}
	}

	/// <summary>把宿主脚本完整写进 dir（先清空）。成功返回 dir，失败返回 null 并给出原因。</summary>
	private static string WriteHostTo(string dir, Dictionary<string, string> res, string hash, out Exception error)
	{
		error = null;
		try
		{
			if (Directory.Exists(dir) || File.Exists(dir))
			{
				Utils.ForceRemoveTree(dir, 2);
			}
			Directory.CreateDirectory(dir);
			foreach (KeyValuePair<string, string> kv2 in res)
			{
				string dest = System.IO.Path.Combine(dir, kv2.Key.Replace('/', System.IO.Path.DirectorySeparatorChar));
				Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
				File.WriteAllBytes(dest, CoreResources.ReadByResourceName(kv2.Value) ?? new byte[0]);
			}
			File.WriteAllText(System.IO.Path.Combine(dir, ".version"), hash);
			return dir;
		}
		catch (Exception ex)
		{
			error = ex;
			return null;
		}
	}

	/// <summary>清掉以前留下的 plugin-host.tmp / plugin-host.tmp-xxxx（删不掉就算了，不影响本次释放）。</summary>
	private static void CleanupStaleHostTemps(string hostDir)
	{
		try
		{
			string parent = System.IO.Path.GetDirectoryName(hostDir);
			string prefix = System.IO.Path.GetFileName(hostDir) + ".tmp";
			if (parent == null || !Directory.Exists(parent))
			{
				return;
			}
			foreach (string p in Directory.EnumerateFileSystemEntries(parent, prefix + "*"))
			{
				Utils.RemoveTree(p);
			}
		}
		catch (Exception)
		{
		}
	}

	public static void CopyTree(string src, string dst)
	{
		Directory.CreateDirectory(dst);
		foreach (string f in Directory.GetFiles(src))
		{
			string target = System.IO.Path.Combine(dst, System.IO.Path.GetFileName(f));
			if (File.Exists(target))
			{
				Utils.ClearBlockingAttributes(new FileInfo(target));
			}
			File.Copy(f, target, overwrite: true);
		}
		foreach (string d in Directory.GetDirectories(src))
		{
			CopyTree(d, System.IO.Path.Combine(dst, System.IO.Path.GetFileName(d)));
		}
	}

	/// <summary>npm-cli.js 的位置（Windows：&lt;node 目录&gt;/node_modules/npm；Unix：&lt;prefix&gt;/lib/node_modules/npm）。</summary>
	public static string FindNpmCli(string nodePath)
	{
		string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(nodePath));
		string[] candidates = new string[3]
		{
			System.IO.Path.Combine(dir, "node_modules", "npm", "bin", "npm-cli.js"),
			System.IO.Path.Combine(dir, "..", "lib", "node_modules", "npm", "bin", "npm-cli.js"),
			System.IO.Path.Combine(dir, "..", "node_modules", "npm", "bin", "npm-cli.js")
		};
		return candidates.Select(System.IO.Path.GetFullPath).FirstOrDefault(File.Exists);
	}

	/// <summary>
	/// 在扩展目录跑 <c>npm install --omit=dev</c>（可选 --registry）。输出逐行交给 log；token 取消时杀进程。
	/// </summary>
	public static void NpmInstall(string nodePath, string dir, string registry, Action<string> log, CancellationToken token)
	{
		string cli = FindNpmCli(nodePath);
		List<string> args = new List<string>();
		string file;
		if (cli != null)
		{
			file = nodePath;
			args.Add(cli);
		}
		else
		{
			file = FindOnPath(IsWindows ? "npm.cmd" : "npm") ?? throw new RuntimeError("找不到 npm（Node 安装不完整）");
		}
		args.AddRange(new[] { "install", "--omit=dev", "--no-audit", "--no-fund", "--loglevel=error" });
		if (!string.IsNullOrEmpty(registry))
		{
			if (!registry.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !registry.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
			{
				throw new ValueError("npm registry 必须是 http(s) 地址");
			}
			args.Add("--registry=" + registry);
		}
		log?.Invoke("npm install（" + dir + "）");
		int code = RunCancellable(file, args, dir, log, token, TimeSpan.FromMinutes(15.0));
		if (code != 0)
		{
			throw new RuntimeError("npm install 失败（退出码 " + code + "）");
		}
	}

	/// <summary>跑一个进程，逐行回传输出；取消时杀掉整棵进程树。返回退出码。</summary>
	public static int RunCancellable(string file, IList<string> args, string cwd, Action<string> log, CancellationToken token, TimeSpan timeout)
	{
		ProcessStartInfo psi = new ProcessStartInfo(file, Utils.List2CmdLine(args))
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			WorkingDirectory = cwd,
			StandardOutputEncoding = new UTF8Encoding(false),
			StandardErrorEncoding = new UTF8Encoding(false)
		};
		using Process p = new Process
		{
			StartInfo = psi
		};
		p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
		{
			if (e.Data != null)
			{
				log?.Invoke(e.Data);
			}
		};
		p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
		{
			if (e.Data != null)
			{
				log?.Invoke(e.Data);
			}
		};
		p.Start();
		p.BeginOutputReadLine();
		p.BeginErrorReadLine();
		DateTime deadline = DateTime.UtcNow + timeout;
		while (!p.WaitForExit(200))
		{
			if (token.IsCancellationRequested || DateTime.UtcNow > deadline)
			{
				KillTree(p);
				if (token.IsCancellationRequested)
				{
					throw new TaskCancelled();
				}
				throw new TimeoutError("进程超时：" + file);
			}
		}
		p.WaitForExit();
		return p.ExitCode;
	}

	public static void KillTree(Process p)
	{
		try
		{
			if (IsWindows)
			{
				using Process k = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F")
				{
					UseShellExecute = false,
					CreateNoWindow = true
				});
				k?.WaitForExit(5000);
			}
		}
		catch (Exception)
		{
		}
		try
		{
			if (!p.HasExited)
			{
				p.Kill();
			}
		}
		catch (Exception)
		{
		}
	}
}
