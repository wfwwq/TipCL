// Node 插件运行时（Linux 第一阶段）测试。
//
// 三层：
//   1. NodeRuntime 的纯逻辑（SHASUMS 选择、平台名、tar 布局、宿主脚本释放、Locate 顺序/版本闸门）；
//   2. 用 /bin/sh 假宿主验证 RPC 往返、stderr 分流、退出回调、崩溃重启策略（不依赖真 Node）；
//   3. 真 Node 端到端：真插件 Start/Stop/崩溃。机器的 node 不是 22+ 时 return（xunit 2.x 没有 Skip），
//      CI 没有 Node 也不能红。
//
// 本类会改 PATH / TIPCL_NODE 这类进程级环境变量，按 GlobalStateCollection 串行跑。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;
using Xunit.Abstractions;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class PluginRuntimeTests
{
	private readonly ITestOutputHelper _out;

	public PluginRuntimeTests(ITestOutputHelper output)
	{
		_out = output;
	}

	// ───────────────────────────── 公共夹具 ─────────────────────────────

	private sealed class Env : IDisposable
	{
		public readonly string Home;
		public readonly PluginDirs Dirs;

		public Env()
		{
			Home = Path.Combine(Path.GetTempPath(), "tipcl-runtime-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Home);
			Dirs = new PluginDirs(Home);
		}

		public string Install(string id, string mainJs, string extraManifest = "")
		{
			string dir = Dirs.PluginDir(id);
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
				"{\"id\":\"" + id + "\",\"name\":\"" + id + "\",\"version\":\"1.0.0\",\"runtime\":\"node\"," +
				"\"main\":\"main.js\",\"permissions\":[\"ui\"]" + extraManifest + "}");
			File.WriteAllText(Path.Combine(dir, "package.json"), "{\"name\":\"" + id + "\",\"version\":\"1.0.0\"}");
			File.WriteAllText(Path.Combine(dir, "main.js"), mainJs);
			return dir;
		}

		public void Dispose()
		{
			try
			{
				Directory.Delete(Home, recursive: true);
			}
			catch (Exception)
			{
			}
		}
	}

	private static bool WaitUntil(Func<bool> cond, int timeoutMs = 8000)
	{
		DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		while (DateTime.UtcNow < deadline)
		{
			try
			{
				if (cond())
				{
					return true;
				}
			}
			catch (Exception)
			{
			}
			Thread.Sleep(40);
		}
		return cond();
	}

	private static string WriteScript(string path, string body)
	{
		File.WriteAllText(path, body.Replace("\r\n", "\n"), new UTF8Encoding(false));
		return path;
	}

	/// <summary>/bin/sh 假宿主与 Unix 文件模式只在类 Unix 上有意义;Windows 上这些用例直接跳过。</summary>
	private static bool RequireUnix() => !OperatingSystem.IsWindows();

	private static void MakeExecutable(string path)
	{
		if (OperatingSystem.IsWindows())
		{
			return; // SetUnixFileMode 在 Windows 上抛 PlatformNotSupportedException
		}
		File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
	}

	private static void ForceRemove(string dir)
	{
		try
		{
			Directory.Delete(dir, recursive: true);
		}
		catch (Exception)
		{
		}
	}

	/// <summary>
	/// 假 NDJSON 宿主：先发 host.hello，然后逐条应答；plugin.load 回 ok，plugin.unload 回 ok 并写 marker。
	/// 用 /bin/sh 就够证明「不是 Node 也能跑通协议」。
	/// </summary>
	private static string OkFakeHost(string dir, string markerPath)
	{
		Directory.CreateDirectory(dir);
		string body = """
			#!/bin/sh
			printf '%s\n' '{"id":1,"method":"host.hello","params":{"hostVersion":"fake-1.0.0","webPort":12345,"pid":42}}'
			printf '%s\n' '[fake-p] booted' >&2
			while IFS= read -r line; do
			  case "$line" in
			    *'"method":'*)
			      id=$(printf '%s' "$line" | sed -n 's/.*"id":\([0-9][0-9]*\).*/\1/p')
			      case "$line" in
			        *'"method":"plugin.load"'*)
			          printf '%s\n' '[fake-p] loaded' >&2
			          printf '%s\n' "{\"id\":$id,\"result\":{\"ok\":true}}"
			          ;;
			        *'"method":"plugin.unload"'*)
			          printf '%s\n' '[fake-p] unloaded' >&2
			          : > 'MARKER'
			          printf '%s\n' "{\"id\":$id,\"result\":{\"ok\":true}}"
			          ;;
			        *'"method":"host.ping"'*)
			          printf '%s\n' "{\"id\":$id,\"result\":{\"ok\":true,\"pong\":true}}"
			          ;;
			        *'"method":"host.shutdown"'*)
			          printf '%s\n' "{\"id\":$id,\"result\":{\"ok\":true}}"
			          exit 0
			          ;;
			        *'"method":"log"'*)
			          printf '%s\n' "{\"id\":$id,\"result\":null}"
			          ;;
			        *)
			          printf '%s\n' "{\"id\":$id,\"error\":{\"code\":-32601,\"message\":\"nope\"}}"
			          ;;
			      esac
			      ;;
			    *)
			      : # 我们这边回的响应，忽略
			      ;;
			  esac
			done
			""";
		return WriteScript(Path.Combine(dir, "fake-host.sh"), body.Replace("MARKER", markerPath));
	}

	/// <summary>握手成功后一收到 plugin.load 就退出（模拟插件把宿主弄崩）。</summary>
	private static string CrashFakeHost(string dir, int exitCode = 1)
	{
		Directory.CreateDirectory(dir);
		string body = """
			#!/bin/sh
			printf '%s\n' '{"id":1,"method":"host.hello","params":{"hostVersion":"fake-crash","webPort":0,"pid":42}}'
			printf '%s\n' '[fake-p] booted' >&2
			while IFS= read -r line; do
			  case "$line" in
			    *'"method":"plugin.load"'*)
			      printf '%s\n' '[fake-p] crashing' >&2
			      exit EXITCODE
			      ;;
			    *'"method":"host.shutdown"'*)
			      exit 0
			      ;;
			  esac
			done
			""";
		return WriteScript(Path.Combine(dir, "fake-host-crash.sh"), body.Replace("EXITCODE", exitCode.ToString()));
	}

	private static PluginRuntime FakeRuntime(Env env, string script)
	{
		PluginRuntime rt = new PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "1.3.0");
		rt.Locate = _ => new NodeRuntime.NodeInfo { Path = "/bin/sh", Version = "22.0.0", Source = "fake" };
		rt.HostFactory = (string node, string hostScript, string token) => new NodeHostProcess(node, script, token, enableSourceMaps: false);
		return rt;
	}

	// ───────────────────────────── NodeRuntime ─────────────────────────────

	[Fact]
	public void PickFromShasumsChoosesLinuxTarball()
	{
		string shasums =
			"1111111111111111111111111111111111111111111111111111111111111111  node-v22.11.0-linux-x64.tar.xz\n" +
			"2222222222222222222222222222222222222222222222222222222222222222  node-v22.11.0-linux-x64.tar.gz\n" +
			"3333333333333333333333333333333333333333333333333333333333333333  node-v22.11.0-win-x64.zip\n";
		var (file, sha) = NodeRuntime.PickFromShasums(shasums, "linux-x64");
		Assert.Equal("node-v22.11.0-linux-x64.tar.gz", file);
		Assert.Equal(new string('2', 64), sha);
		Assert.Equal("22.11.0", NodeRuntime.VersionFromTarball(file));
		Assert.Null(NodeRuntime.VersionFromTarball("node-v22.11.0-win-x64.zip"));
	}

	[Fact]
	public void PlatformOfMapsArchitectures()
	{
		// 平台名跟着当前系统走：macOS 用 darwin-*，Windows 用 win-*，其余按 linux-*（2026-12-01 macOS 移植）
		string os = OperatingSystem.IsMacOS() ? "darwin" : (OperatingSystem.IsWindows() ? "win" : "linux");
		Assert.Equal(os + "-x64", NodeRuntime.PlatformOf(System.Runtime.InteropServices.Architecture.X64));
		Assert.Equal(os + "-arm64", NodeRuntime.PlatformOf(System.Runtime.InteropServices.Architecture.Arm64));
		if (os == "linux")
		{
			Assert.Equal("linux-armv7l", NodeRuntime.PlatformOf(System.Runtime.InteropServices.Architecture.Arm));
		}
		else
		{
			// nodejs.org 只有 linux-armv7l;darwin / win 的 32 位 arm 没有预编译包,如实报错
			Assert.Throws<RuntimeError>(() => NodeRuntime.PlatformOf(System.Runtime.InteropServices.Architecture.Arm));
		}
	}

	[Fact]
	public void ExtractHostWritesEveryEmbeddedScript()
	{
		using Env env = new Env();
		string host = NodeRuntime.ExtractHost(env.Dirs);
		Assert.True(File.Exists(host));
		foreach (string name in new[] { "host.mjs", "host-rpc.mjs", "host-plugin.mjs", "host-console.mjs", "host-loader.mjs", "host-tools.mjs", "host-sessions.mjs", "host-util.mjs", "host-web.mjs", "sdk.js", "sdk-events-worker.js", "tipcl-plugin.d.ts" })
		{
			Assert.True(File.Exists(Path.Combine(env.Dirs.HostDir, name)), "缺少 " + name);
		}
		Assert.Contains("HOST_VERSION", File.ReadAllText(host));
		// 第二次走 .version 命中，不该重写
		DateTime first = File.GetLastWriteTimeUtc(host);
		Thread.Sleep(20);
		Assert.Equal(host, NodeRuntime.ExtractHost(env.Dirs));
		Assert.Equal(first, File.GetLastWriteTimeUtc(host));
        string embedded = File.ReadAllText(host);
        File.WriteAllText(host, "not the embedded host");
        Assert.Equal(embedded, File.ReadAllText(NodeRuntime.ExtractHost(env.Dirs)));
	}

	[Fact]
	public void InstallArchiveProducesPortableLayoutWithSymlinks()
	{
		string tar = NodeRuntime.FindOnPath("tar");
		if (tar == null)
		{
			_out.WriteLine("SKIP: 没有系统 tar");
			return;
		}
		using Env env = new Env();
		string root = Path.Combine(env.Home, "pkg");
		string prefix = Path.Combine(root, "node-v22.5.0-linux-x64");
		Directory.CreateDirectory(Path.Combine(prefix, "bin"));
		Directory.CreateDirectory(Path.Combine(prefix, "lib", "node_modules", "npm", "bin"));
		WriteScript(Path.Combine(prefix, "bin", "node"), "#!/bin/sh\necho v22.5.0\n");
		MakeExecutable(Path.Combine(prefix, "bin", "node"));
		File.WriteAllText(Path.Combine(prefix, "lib", "node_modules", "npm", "bin", "npm-cli.js"), "// npm\n");
		File.CreateSymbolicLink(Path.Combine(prefix, "bin", "npm"), "../lib/node_modules/npm/bin/npm-cli.js");
		string archive = Path.Combine(env.Home, "node-v22.5.0-linux-x64.tar.gz");
		int code = TipCL.Core.Launcher.Utils.RunProcess(new[] { tar, "-czf", archive, "-C", root, "node-v22.5.0-linux-x64" }, root);
		Assert.Equal(0, code);
		string version = NodeRuntime.InstallArchive(env.Dirs, archive, "node-v22.5.0-linux-x64.tar.gz");
		Assert.Equal("22.5.0", version);
		Assert.True(File.Exists(Path.Combine(env.Dirs.NodeDir, "bin", "node")));
		Assert.True(File.Exists(Path.Combine(env.Dirs.NodeDir, "bin", "npm")), "symlink 必须保留（否则 npm/npx 不可用）");
		Assert.Equal("22.5.0", NodeRuntime.ProbeVersion(Path.Combine(env.Dirs.NodeDir, "bin", "node")));
	}

	[Fact]
	public void LocatePrefersEnvAndPortableAndRejectsOldNode()
	{
		if (!RequireUnix())
		{
			return;
		}
		using Env env = new Env();
		string oldPath = Environment.GetEnvironmentVariable("PATH");
		string oldNode = Environment.GetEnvironmentVariable("TIPCL_NODE");
		try
		{
			string fake = Path.Combine(env.Home, "fake-node");
			WriteScript(fake, "#!/bin/sh\necho v22.3.1\n");
			MakeExecutable(fake);
			Environment.SetEnvironmentVariable("TIPCL_NODE", fake);
			NodeRuntime.NodeInfo byEnv = NodeRuntime.Locate(env.Dirs);
			Assert.NotNull(byEnv);
			Assert.Equal(fake, byEnv.Path);
			Assert.Equal("22.3.1", byEnv.Version);
			Assert.Equal("env", byEnv.Source);

			// PATH 里没有 node，便携版目录有：应该落到 portable
			Environment.SetEnvironmentVariable("TIPCL_NODE", null);
			Environment.SetEnvironmentVariable("PATH", "");
			string portable = Path.Combine(env.Dirs.NodeDir, "bin", "node");
			Directory.CreateDirectory(Path.GetDirectoryName(portable));
			WriteScript(portable, "#!/bin/sh\necho v22.4.0\n");
			MakeExecutable(portable);
			NodeRuntime.NodeInfo byPortable = NodeRuntime.Locate(env.Dirs);
			Assert.NotNull(byPortable);
			Assert.Equal(portable, byPortable.Path);
			Assert.Equal("portable", byPortable.Source);

			// 低于 22 的 node 不能算「找到了」
			WriteScript(fake, "#!/bin/sh\necho v20.11.0\n");
			MakeExecutable(fake);
			Environment.SetEnvironmentVariable("TIPCL_NODE", fake);
			ForceRemove(env.Dirs.NodeDir);
			Assert.Null(NodeRuntime.Locate(env.Dirs));
		}
		finally
		{
			Environment.SetEnvironmentVariable("PATH", oldPath);
			Environment.SetEnvironmentVariable("TIPCL_NODE", oldNode);
		}
	}

	[Fact]
	public void RestartPolicyGivesUpWithinWindow()
	{
		DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		RestartPolicy p = new RestartPolicy { Now = () => now };
		Assert.True(p.RecordCrash());
		Assert.True(p.RecordCrash());
		Assert.True(p.RecordCrash());
		Assert.False(p.RecordCrash());
		// 窗口滑过去就重新允许
		now = now.AddSeconds(31);
		Assert.True(p.RecordCrash());
	}

	[Fact]
	public void NodeManifestIsRunnableDotNetIsNot()
	{
		PluginManifest node = PluginManifest.Parse("{\"id\":\"a-node\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"main.js\"}");
		Assert.Equal("", PluginHost.NoRuntimeReason(node));
		PluginManifest dotnet = PluginManifest.Parse("{\"id\":\"a-dotnet\",\"version\":\"1.0.0\",\"runtime\":\"dotnet\",\"assembly\":\"P.dll\",\"entryType\":\"P.Main\"}");
		Assert.Contains("WPF", PluginHost.NoRuntimeReason(dotnet));
	}

	// ───────────────────────────── /bin/sh 假宿主 ─────────────────────────────

	[Fact]
	public void ShHostRoundTripStderrAndExit()
	{
		if (!RequireUnix())
		{
			return;
		}
		using Env env = new Env();
		string marker = Path.Combine(env.Home, "unloaded.marker");
		string script = OkFakeHost(env.Home, marker);
		using NodeHostProcess proc = new NodeHostProcess("/bin/sh", script, "tok", enableSourceMaps: false);
		ManualResetEventSlim hello = new ManualResetEventSlim(false);
		List<(string id, string text)> stderr = new List<(string, string)>();
		PyDict helloParams = null;
		proc.OnStderr = delegate(string id, string text)
		{
			lock (stderr)
			{
				stderr.Add((id, text));
			}
		};
		proc.Start(null, delegate(string method, PyDict prm)
		{
			if (method == "host.hello")
			{
				helloParams = prm;
				hello.Set();
				return PyDict.Of("tipclVersion", "1.3.0");
			}
			throw PluginRpcException.MethodNotFound(method);
		}, delegate { });
		Assert.True(hello.Wait(8000), "假宿主没有发 host.hello");
		Assert.Equal("fake-1.0.0", Py.S(helloParams.Get("hostVersion")));
		Assert.Equal(12345L, Py.IntOr(helloParams.Get("webPort"), 0L));

		PyDict ping = (PyDict)proc.Peer.Request("host.ping", new PyDict(), TimeSpan.FromSeconds(5));
		Assert.True(Py.Truthy(ping.Get("pong")));

		PyDict load = (PyDict)proc.Peer.Request("plugin.load", PyDict.Of("id", "fake-p", "dir", env.Home), TimeSpan.FromSeconds(5));
		Assert.True(Py.Truthy(load.Get("ok")));
		Assert.True(WaitUntil(delegate
		{
			lock (stderr)
			{
				return stderr.Contains(("fake-p", "loaded"));
			}
		}), "stderr 没有按 [fake-p] 分流");

		proc.Peer.Request("plugin.unload", PyDict.Of("id", "fake-p"), TimeSpan.FromSeconds(5));
		Assert.True(WaitUntil(() => File.Exists(marker)), "宿主没收到 plugin.unload");

		proc.Shutdown(TimeSpan.FromSeconds(5));
		Assert.False(proc.Running);
	}

	[Fact]
	public void ShHostExitCallbackFiresOnce()
	{
		if (!RequireUnix())
		{
			return;
		}
		using Env env = new Env();
		string script = WriteScript(Path.Combine(env.Home, "exit-host.sh"), "#!/bin/sh\nprintf '%s\\n' '{\"id\":1,\"method\":\"host.hello\",\"params\":{\"hostVersion\":\"x\"}}'\nexit 7\n");
		using NodeHostProcess proc = new NodeHostProcess("/bin/sh", script, "tok", enableSourceMaps: false);
		int exits = 0;
		int code = -999;
		proc.OnExit = delegate(int c)
		{
			Interlocked.Increment(ref exits);
			code = c;
		};
		proc.Start(null, delegate(string method, PyDict prm)
		{
			return null;
		}, delegate { });
		Assert.True(WaitUntil(() => Volatile.Read(ref exits) > 0), "没有收到退出回调");
		Assert.Equal(7, code);
		Thread.Sleep(300);
		Assert.Equal(1, Volatile.Read(ref exits));
		Assert.False(proc.Running);
	}

    [Fact]
    public void SharedAndIsolatedRuntimeKeepIndependentHosts()
    {
        if (!RequireUnix()) return;
        using var env = new Env();
        env.Install("shared-test", "");
        env.Install("isolated-test", "");
        var state = new PluginStateStore(env.Dirs.StateFile);
        state.Update("isolated-test", r => r.HostMode = "isolated");
        using var runtime = FakeRuntime(env, OkFakeHost(env.Home, Path.Combine(env.Home, "unloaded.marker")));
        Assert.True(Py.Truthy(runtime.Start("shared-test").Get("ok")));
        Assert.True(Py.Truthy(runtime.Start("isolated-test").Get("ok")));
        var shared = runtime.CurrentHost("shared-test");
        var isolated = runtime.CurrentHost("isolated-test");
        Assert.NotNull(shared);
        Assert.NotNull(isolated);
        Assert.NotEqual(shared.Pid, isolated.Pid);
        runtime.Stop("isolated-test");
        Assert.Null(runtime.CurrentHost("isolated-test"));
        Assert.True(shared.Running);
        Assert.True(runtime.IsLoaded("shared-test"));
    }

	[Fact]
	public void RuntimeFakeHostLoadUnload()
	{
		if (!RequireUnix())
		{
			return;
		}
		using Env env = new Env();
		string marker = Path.Combine(env.Home, "unloaded.marker");
		string script = OkFakeHost(env.Home, marker);
		env.Install("fake-p", "module.exports = { apply() {} };");
		using PluginRuntime rt = FakeRuntime(env, script);
		List<string> states = new List<string>();
		rt.OnState = (string id, string state, string error) =>
		{
			lock (states)
			{
				states.Add(state);
			}
		};
		PyDict started = rt.Start("fake-p");
		Assert.True(Py.Truthy(started.Get("ok")), Py.S(started.Get("error")));
		Assert.True(rt.IsLoaded("fake-p"));
		Assert.Equal("fake-1.0.0", rt.HostVersion);

		PyDict stopped = rt.Stop("fake-p");
		Assert.True(Py.Truthy(stopped.Get("ok")));
		Assert.False(rt.IsLoaded("fake-p"));
		Assert.True(File.Exists(marker), "plugin.unload 没到宿主");
		lock (states)
		{
			Assert.Contains("running", states);
			Assert.Contains("stopped", states);
		}
	}

	[Fact]
	public void RuntimeFakeHostCrashStopsRestarting()
	{
		if (!RequireUnix())
		{
			return;
		}
		using Env env = new Env();
		string script = CrashFakeHost(env.Home);
		env.Install("fake-p", "module.exports = { apply() {} };");
		using PluginRuntime rt = FakeRuntime(env, script);
		string lastError = "";
		rt.OnState = (string id, string state, string error) =>
		{
			if (state == "error")
			{
				lastError = error ?? "";
			}
		};
		for (int i = 0; i < 4; i++)
		{
			PyDict r = rt.Start("fake-p");
			Assert.False(Py.Truthy(r.Get("ok")));
		}
		Assert.True(WaitUntil(() => rt.HostError.Contains("崩溃超过")), "HostError=" + rt.HostError + " lastError=" + lastError);
		Assert.False(string.IsNullOrEmpty(lastError), "崩溃没有让插件进入 error");
		// 策略放弃后，之前排队的延迟重启不能把宿主又拉起来
		Thread.Sleep(2500);
		Assert.False(rt.HostRunning);
	}

	// ───────────────────────────── 真 Node 端到端 ─────────────────────────────

	private const string RealPluginJs = """
		module.exports = {
		  apply(ctx) {
		    ctx.logger.info('hi from ' + ctx.id);
		    ctx.ui.page({ id: 'panel', label: '面板', view: 'panel.html' });
		    ctx.effect(() => {
		      ctx.logger.info('cleanup armed');
		      return () => ctx.logger.info('bye from ' + ctx.id);
		    }, 'demo');
		  }
		};
		""";

	/// <summary>
	/// 真机路径：PluginHost.Start 拉起 node host.mjs，插件 apply 里写日志/注册 UI，
	/// Stop 时宿主收到 plugin.unload（effect 被 dispose）。
	/// </summary>
	[Fact]
	public void RealNodePluginStartsLogsAndStops()
	{
		using Env env = new Env();
		NodeRuntime.NodeInfo node = NodeRuntime.Locate(env.Dirs);
		if (node == null)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+，真 Node 用例跳过（CI 允许）");
			return;
		}
		_out.WriteLine("node = " + node.Path + " v" + node.Version + " (" + node.Source + ")");
		env.Install("runtime-hi", RealPluginJs);
		using PluginHost host = new PluginHost(env.Dirs, "1.3.0");
		PyDict started = host.Start("runtime-hi");
		_out.WriteLine("start = " + PyJson.Dumps(started));
		Assert.True(Py.Truthy(started.Get("ok")), Py.S(started.Get("error")));
		Assert.Equal("running", host.Info("runtime-hi").State);
		Assert.True(WaitUntil(() => host.ReadLog("runtime-hi").Contains("hi from runtime-hi"), 8000), host.ReadLog("runtime-hi"));

		// 运行时 ui.register 真的进了宿主侧的 UI 贡献表
		Assert.True(WaitUntil(() => host.UiContributions().Exists(c => Py.S(c.Get("plugin")) == "runtime-hi" && Py.S(c.Get("kind")) == "page" && Py.S(c.Get("id")) == "panel")));
		_out.WriteLine("log after start:\n" + host.ReadLog("runtime-hi"));

		PyDict stopped = host.Stop("runtime-hi");
		_out.WriteLine("stop = " + PyJson.Dumps(stopped));
		Assert.True(Py.Truthy(stopped.Get("ok")));
		Assert.False(host.Runtime.IsLoaded("runtime-hi"));
		Assert.True(WaitUntil(() => host.ReadLog("runtime-hi").Contains("bye from runtime-hi"), 8000), host.ReadLog("runtime-hi"));
		Assert.Contains("effect disposed: demo", host.ReadLog("runtime-hi"));
		_out.WriteLine("log after stop:\n" + host.ReadLog("runtime-hi"));
		_out.WriteLine("host log:\n" + host.ReadHostLog());
	}

	/// <summary>插件里 process.exit(1) 把宿主弄崩：状态 error，且 4 次以内按策略停下。</summary>
	[Fact]
	public void RealNodePluginCrashEndsInErrorAndStopsRestarting()
	{
		using Env env = new Env();
		NodeRuntime.NodeInfo node = NodeRuntime.Locate(env.Dirs);
		if (node == null)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+");
			return;
		}
		env.Install("runtime-crash", "process.exit(1);\n");
		using PluginHost host = new PluginHost(env.Dirs, "1.3.0");
		// 每次 Start 都把当前的宿主弄崩；崩溃结算可能落在下一次 Start 的“死连接”检查里，
		// 所以以 CrashCount 为准循环到策略放弃（上限防止一个真 bug 变成死循环）。
		// 循环到策略真的「放弃」为止：崩溃结算与放弃判定不一定落在同一次 Start 上
		// （Windows runner 上就撞到过 CrashCount 已经 4 但 HostError 还是空的时序）
		int attempts = 0;
		while (!host.Runtime.HostError.Contains("崩溃超过") && attempts < 12)
		{
			int before = host.Runtime.CrashCount;
			PyDict r = host.Start("runtime-crash");
			_out.WriteLine("attempt " + (attempts + 1) + " = " + PyJson.Dumps(r));
			Assert.False(Py.Truthy(r.Get("ok")));
			WaitUntil(() => host.Runtime.CrashCount > before || host.Runtime.HostError.Length > 0, 5000);
			attempts++;
		}
		_out.WriteLine("crashes = " + host.Runtime.CrashCount);
		Assert.True(host.Runtime.CrashCount > 3, "没有攒够崩溃次数，CrashCount=" + host.Runtime.CrashCount);
		Assert.True(WaitUntil(() => host.Info("runtime-crash").State == "error"), "崩溃后状态不是 error");
		Assert.True(WaitUntil(() => host.Runtime.HostError.Contains("崩溃超过")), "HostError=" + host.Runtime.HostError);
		Thread.Sleep(2500);
		Assert.False(host.Runtime.HostRunning, "策略放弃后宿主不该再被拉起来");
		_out.WriteLine("host log:\n" + host.ReadHostLog());
		_out.WriteLine("plugin log:\n" + host.ReadLog("runtime-crash"));
	}
}
