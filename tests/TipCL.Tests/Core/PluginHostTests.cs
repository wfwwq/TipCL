// M3-C1：插件宿主（Core.Plugins.PluginHost）最小契约测试。全部走临时目录，
// 不碰真实 plugins 目录 / plugins.json。
using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class PluginHostTests : IDisposable
{
	private readonly string _home;
	private readonly PluginDirs _dirs;
	private readonly PluginHost _host;

	public PluginHostTests()
	{
		_home = Path.Combine(Path.GetTempPath(), "tipcl-pluginhost-" + Guid.NewGuid().ToString("N"));
		_dirs = new PluginDirs(_home);
		_host = new PluginHost(_dirs, "0.1.0-m3");
	}

	public void Dispose()
	{
		try { _host.Dispose(); } catch (Exception) { }
		try { Directory.Delete(_home, recursive: true); } catch (Exception) { }
	}

	private string Install(string id, string manifestJson)
	{
		string dir = _dirs.PluginDir(id);
		Directory.CreateDirectory(dir);
		// Explicitly model a previously installed record, not an untrusted copied directory.
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), manifestJson.Replace("hello-node", id));
        _host.StateStore.Update(id, rec => { rec.Version = "1.0.0"; rec.Enabled = true; });
		return dir;
	}

	private const string NodeManifest = "{\"id\":\"hello-node\",\"name\":\"你好 Node\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"index.js\"}";
	private const string NodeManifestWithUi = "{\"id\":\"hello-node\",\"name\":\"你好 Node\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"index.js\",\"permissions\":[\"ui\"],\"contributes\":{\"pages\":[{\"id\":\"panel\",\"label\":\"面板\",\"url\":\"https://example.com/panel\"}]}}";

    [Fact]
    public void CopiedDirectoryWithoutConsentDoesNotStartOrContributeUi()
    {
        string dir = _dirs.PluginDir("hello-node");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), NodeManifestWithUi);
        Assert.False(Assert.Single(_host.Discover()).Enabled);
        Assert.Empty(_host.LoadEnabled());
        Assert.Empty(_host.UiContributions());
        Assert.False(_host.IsRunning("hello-node"));
    }

    [Fact]
    public void FolderCannotImpersonateAnotherManifest()
    {
        string dir = _dirs.PluginDir("different-id");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), NodeManifest);
        Assert.Equal("error", Assert.Single(_host.Discover()).State);
        Assert.Empty(_host.LoadEnabled());
    }

	[Fact]
	public void DiscoverReturnsEmptyWhenRootMissing()
	{
		Assert.Empty(_host.Discover());
	}

	[Fact]
	public void DiscoverListsInstalledPluginsAsStopped()
	{
		Install("hello-node", NodeManifest);
		var list = _host.Discover();
		Assert.Single(list);
		Assert.Equal("hello-node", list[0].Id);
		Assert.True(list[0].Enabled);
		Assert.Equal("stopped", list[0].State);
		Assert.Equal("1.0.0", list[0].Manifest.Version);
	}

	[Fact]
	public void DiscoverFlagsBrokenManifestAsError()
	{
		Install("broken", "{ not json");
		var info = _host.Discover().Single((TipCL.Core.Plugins.PluginInstanceInfo i) => i.Id == "broken");
		Assert.Equal("error", info.State);
		Assert.False(string.IsNullOrEmpty(info.Error));
	}

	/// <summary>
	/// 语义变更(M4-H P6 → Node 运行时阶段):Node 插件不再是「永远跑不起来」。
	/// 这里只查门面的 runnable/reason(SetEnabled 不拉宿主,App 测试不能依赖机器上有没有 Node);
	/// 真启动在 Core/PluginRuntimeTests 的真 Node 用例里。
	/// </summary>
	[Fact]
	public void NodePluginReportsRunnable_DotNetReportsNoRuntime()
	{
		if (!OperatingSystem.IsWindows())
		{
			// Node 插件现在「启用即运行」：用假宿主验证 runnable 不只是嘴上说说
			Install("hello-node", NodeManifest);
			UseFakeHost(_host);
			var r = _host.SetEnabled("hello-node", true);
			Assert.Equal(true, r.Get("runnable"));
			Assert.Equal("", Py.Str(r.Get("reason")));
			Assert.Equal("running", Py.S(r.Get("state")));
			Assert.True(_host.Info("hello-node").Enabled);
			Assert.True(_host.IsRunning("hello-node"));
			// 插件页的状态现在直接读宿主：写死 "stopped" 会让跑着的插件显示「已停止」
			Assert.Equal("running", _host.Info("hello-node").State);
			_host.SetEnabled("hello-node", false);
			Assert.False(_host.IsRunning("hello-node"));
		}

		string dotnetManifest = "{\"id\":\"dotnet-p\",\"version\":\"1.0.0\",\"runtime\":\"dotnet\",\"assembly\":\"P.dll\",\"entryType\":\"P.Main\"}";
		Install("dotnet-p", dotnetManifest);
		var d = _host.SetEnabled("dotnet-p", true);
		Assert.Equal(false, d.Get("runnable"));
		Assert.Contains("WPF", Py.Str(d.Get("reason")));
		Assert.False(_host.IsRunning("dotnet-p"));
	}

	[Fact]
	public void StartUnknownPluginThrows()
	{
		Assert.Throws<PyException>(() => _host.Start("nope"));
		Assert.Throws<PyException>(() => _host.Stop("nope"));
	}

	[Fact]
	public void StopPersistsDisabledAndStateSurvivesReload()
	{
		Install("hello-node", NodeManifest);
		// 直接改落盘状态：SetEnabled(true) 现在会真的拉起宿主，这条用例只关心「停止后禁用能读回」
		_host.StateStore.Update("hello-node", delegate (PluginRecord r) { r.Enabled = true; });
		var r = _host.Stop("hello-node");
		Assert.Equal(true, r.Get("ok"));

		// 新建宿主（模拟重启进程），disabled 从 plugins.json 读回
		var host2 = new PluginHost(new PluginDirs(_home), "0.1.0-m3");
		var info = host2.Discover().Single((TipCL.Core.Plugins.PluginInstanceInfo i) => i.Id == "hello-node");
		Assert.False(info.Enabled);
		Assert.Equal("disabled", info.State);
	}

	[Fact]
	public void UiContributionsComeFromEnabledManifests()
	{
		Install("hello-node", NodeManifestWithUi);
		Assert.Single(_host.UiContributions());
		var c = _host.UiContributions()[0];
		Assert.Equal("hello-node", Py.Str(c.Get("plugin")));
		Assert.Equal("page", Py.Str(c.Get("kind")));
		Assert.Equal("panel", Py.Str(c.Get("id")));

		_host.Stop("hello-node");
		Assert.Empty(_host.UiContributions());
	}

	[Fact]
	public void HostLogIsAppendedAndReadBack()
	{
		Install("hello-node", NodeManifest);
		_host.AppendLog("hello-node", "第一行");
		_host.AppendLog("hello-node", "第二行");
		string log = _host.ReadLog("hello-node");
		Assert.Contains("第一行", log);
		Assert.Contains("第二行", log);
		Assert.True(File.Exists(_dirs.LogFile("hello-node")));
	}

	[Fact]
	public void LoadEnabledStartsEnabledAndSkipsDisabled()
	{
		if (OperatingSystem.IsWindows())
		{
			return; // 假宿主走 /bin/sh
		}
		Install("sh-on", NodeManifest);
		Install("sh-off", NodeManifest);
		_host.SetEnabled("sh-off", false);
		UseFakeHost(_host);

		List<string> started = _host.LoadEnabled();

		Assert.Equal(new[] { "sh-on" }, started);
		Assert.True(_host.IsRunning("sh-on"));
		Assert.False(_host.IsRunning("sh-off"));
	}

	[Fact]
	public void LoadEnabledStartsDependenciesFirst()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}
		string order = Path.Combine(_home, "order.txt");
		Install("sh-core", "{\"id\":\"sh-core\",\"name\":\"core\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"index.js\"}");
		Install("sh-app", "{\"id\":\"sh-app\",\"name\":\"app\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"index.js\"," +
			"\"dependencies\":{\"sh-core\":\"^1.0.0\"},\"permissions\":[\"ui\"]}");
		UseFakeHost(_host, order);

		List<string> started = _host.LoadEnabled();

		Assert.Equal(2, started.Count);
		Assert.True(WaitUntil(() => File.Exists(order) && File.ReadAllLines(order).Length >= 2), "宿主没有记录加载顺序");
		string[] lines = File.ReadAllLines(order);
		Assert.Equal("sh-core", lines[0]);
		Assert.Equal("sh-app", lines[1]);
	}

	[Fact]
	public void SetEnabledRemembersConfirmedPermissions()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}
		Install("sh-perm", "{\"id\":\"sh-perm\",\"name\":\"perm\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"index.js\",\"permissions\":[\"ui\",\"system\"]}");
		UseFakeHost(_host);

		_host.SetEnabled("sh-perm", true, new List<string> { "ui", "system" });

		var store = new PluginStateStore(_dirs.StateFile);
		store.Load();
		PluginRecord rec = store.Get("sh-perm");
		Assert.Contains("ui", rec.GrantedPermissions);
		Assert.Contains("system", rec.GrantedPermissions);
		Assert.True(rec.Enabled);
	}

	// ───────────────────────────── 假宿主夹具 ─────────────────────────────

	/// <summary>/bin/sh 冒充 node：应答 host.hello / plugin.load / plugin.unload，插件 id 可选落一条顺序记录。</summary>
	private static void UseFakeHost(PluginHost host, string orderFile = "")
	{
		string script = WriteFakeHost(Path.GetDirectoryName(host.Dirs.StateFile) ?? Path.GetTempPath(), orderFile);
		host.Runtime.Locate = _ => new NodeRuntime.NodeInfo { Path = "/bin/sh", Version = "22.0.0", Source = "fake" };
		host.Runtime.HostFactory = (node, hostScript, token) => new NodeHostProcess(node, script, token, enableSourceMaps: false);
	}

	private static string WriteFakeHost(string dir, string orderFile)
	{
		string path = Path.Combine(dir, "fake-host-" + Guid.NewGuid().ToString("N") + ".sh");
		string body = """
			#!/bin/sh
			printf '%s\n' '{"id":1,"method":"host.hello","params":{"hostVersion":"fake-1.0.0","webPort":0,"pid":42}}'
			ORDER_FILE='@ORDER@'
			while IFS= read -r line; do
			  case "$line" in
			    *'"method":"plugin.load"'*)
			      rid=$(printf '%s' "$line" | grep -o '"id":[0-9]*' | head -1 | cut -d: -f2)
			      pid=$(printf '%s' "$line" | grep -o '"id":"[^"]*"' | head -1 | cut -d'"' -f4)
			      if [ -n "$ORDER_FILE" ]; then printf '%s\n' "$pid" >> "$ORDER_FILE"; fi
			      printf '%s\n' "{\"id\":$rid,\"result\":{\"ok\":true}}"
			      ;;
			    *)
			      rid=$(printf '%s' "$line" | grep -o '"id":[0-9]*' | head -1 | cut -d: -f2)
			      if [ -n "$rid" ]; then printf '%s\n' "{\"id\":$rid,\"result\":null}"; fi
			      ;;
			  esac
			done
			""".Replace("@ORDER@", orderFile);
		File.WriteAllText(path, body);
		return path;
	}

	private static bool WaitUntil(Func<bool> cond, int timeoutMs = 15000)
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
			System.Threading.Thread.Sleep(40);
		}
		return false;
	}

	[Fact]
	public void TamperedManagedManifestShowsAReadFailure()
	{
		Install("hello-node", NodeManifest);
		var store = new PluginStateStore(_dirs.StateFile);
		store.Update("hello-node", delegate (PluginRecord r) { r.Managed = true; r.ManifestHash = "stale"; });
		var info = _host.Discover().Single((TipCL.Core.Plugins.PluginInstanceInfo i) => i.Id == "hello-node");
		Assert.False(info.Enabled);
		Assert.Equal("error", info.State);
		Assert.Contains("清单读取失败", info.Error);
	}

	[Fact]
	public void FailedStateWriteKeepsTheRecordAndLeavesNoTempFile()
	{
		var store = new PluginStateStore(_dirs.StateFile);
		store.Update("hello-node", delegate (PluginRecord r) { r.Version = "1.0.0"; r.Enabled = true; });
		File.Delete(_dirs.StateFile);
		Directory.CreateDirectory(_dirs.StateFile);
		Assert.ThrowsAny<IOException>(() => store.Update("hello-node", delegate (PluginRecord r) { r.Enabled = false; r.GrantedPermissions.Add("service.saves"); }));
		Assert.False(File.Exists(_dirs.StateFile + ".tmp"));
		Assert.True(store.Get("hello-node").Enabled);
		Assert.Empty(store.Get("hello-node").GrantedPermissions);
	}

	[Fact]
	public void DevSourcePluginShowsDevState()
	{
		Install("dev-p", NodeManifest);
		var store = new PluginStateStore(_dirs.StateFile);
		store.Update("dev-p", delegate (PluginRecord r) { r.Source = "dev"; });
		var info = _host.Discover().Single((TipCL.Core.Plugins.PluginInstanceInfo i) => i.Id == "dev-p");
		Assert.Equal("dev", info.State);
	}
}
