using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Core.Launcher;
using TipCL.Pages.Plugins;
using TipCL.Tests.Core;
using Xunit;

public class PluginMarketTests
{
    [Fact]
    public void WpfInstallRejectsChangesToTheSelectedVersionCatalogOrPackage()
    {
        const string id = "market-selection";
        using var home = new TipCL.Tests.TestHome();
        var config = Config.CONFIG.data.Copy();
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var dirs = new PluginDirs(home.Dir);
        var bus = new EventBus();
        var api = new BackendApi(bus);
        var dispatch = new RpcDispatcher(api);
        var manager = new PluginManager(api, bus, dirs);
        var previousManager = PluginManager.Instance;
        var setManager = typeof(PluginManager).GetMethod("SetInstanceForTest",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.CreateDelegate<Action<PluginManager>>();
        try
        {
            setManager(manager);
            string first = Path.Combine(home.Dir, "first.json");
            string second = Path.Combine(home.Dir, "second.json");
            void WriteIndex(string file, string version, char digest = 'a')
            {
                var row = PyDict.Of("id", id, "version", version, "verified", false,
                    "download", PyDict.Of("url", "unused-package", "sha256", new string(digest, 64)));
                File.WriteAllText(file, PyJson.Dumps(PyDict.Of("schema", 1, "plugins", new List<object> { row })));
            }
            MarketItem VisibleEntry() => DecodeRow<MarketItem>(Assert.IsType<PyDict>(Assert.Single(
                Py.ListOr(manager.Market.Rows(refresh: true).Get("plugins")))));
            string InstallError(MarketItem? selected)
            {
                var args = PyDict.Of("id", id);
                if (selected != null)
                {
                    args["expected_version"] = selected.Version;
                    args["expected_market"] = selected.Market;
                    args["expected_sha256"] = selected.Sha256;
                }
                var started = Assert.IsType<PyDict>(dispatch.Call("plugins_install", args));
                var result = api.wait_task(started["task_id"], 5L);
                Assert.False(Py.Truthy(result.Get("ok")));
                Assert.False(Py.Truthy(result.Get("timeout")));
                return Py.S(result.Get("message"));
            }

            manager.Market.FetchJson = _ => throw new InvalidOperationException("Only the two local catalogs may be read.");
            Config.CONFIG.Set(PluginMarket.SettingAllowUnverified, false);
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { first, second });
            WriteIndex(first, "1.0.0");
            WriteIndex(second, "1.0.0");
            var selected = VisibleEntry();
            Assert.Equal(first, selected.Market);
            Assert.Equal("1.0.0", selected.Version);
            Assert.Equal(new string('a', 64), selected.Sha256);
            string trust = I18nCore.Tr("这是未审核的扩展。请先在设置里打开「允许安装未审核扩展」。");
            Assert.Equal(trust, InstallError(selected));
            Assert.Equal(trust, InstallError(null));

            WriteIndex(first, "1.1.0");
            var updated = VisibleEntry();
            Assert.Equal(first, updated.Market);
            Assert.Equal("1.1.0", updated.Version);
            string stale = I18nCore.Tr("市场条目已经过期,请刷新后重试。");
            Assert.Equal(stale, InstallError(selected));
            Assert.Equal(trust, InstallError(updated));

            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { second, first });
            var otherCatalog = VisibleEntry();
            Assert.Equal(second, otherCatalog.Market);
            Assert.Equal("1.0.0", otherCatalog.Version);
            Assert.Equal(stale, InstallError(selected));
            Assert.Equal(trust, InstallError(otherCatalog));

            WriteIndex(second, "1.0.0", 'A');
            VisibleEntry();
            Assert.Equal(trust, InstallError(otherCatalog)); // Hex letter case is not a package change.
            WriteIndex(second, "1.0.0", 'b');
            var repacked = VisibleEntry();
            Assert.Equal(stale, InstallError(otherCatalog));
            Assert.Equal(trust, InstallError(repacked));
            Assert.Null(manager.State.Get(id));
            Assert.False(Directory.Exists(dirs.PluginDir(id)));
            Assert.False(Directory.Exists(dirs.StagingRoot));
        }
        finally
        {
            setManager(previousManager);
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
            Config.CONFIG.data = config;
        }
    }

    [Fact]
    public void WpfUpdateBadgeTracksMarketRemovalWithoutChangingInstalledIdentityOrConsent()
    {
        const string id = "quiet-market";
        using var home = new TipCL.Tests.TestHome();
        var config = Config.CONFIG.data.Copy();
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var dirs = new PluginDirs(home.Dir);
        var manager = new PluginManager(null, null, dirs);
        try
        {
            string manifest = Path.Combine(Directory.CreateDirectory(dirs.PluginDir(id)).FullName, PluginManifest.FileName);
            File.Copy(ReviewedPlan.Sample(id), manifest);
            const string originalMarket = "https://example.invalid/original-index";
            var record = PyDict.Of("source", "wpf-view", "version", "1.0.0", "enabled", false,
                "manifestHash", Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(manifest))), "market", originalMarket);
            // Discovery requires an install receipt even for disabled declarative
            // records, but receipt alone must never imply a runtime permission grant.
            File.WriteAllText(dirs.StateFile, PyJson.Dumps(PyDict.Of("plugins", PyDict.Of(id, record))));
            manager.Discover();
            var instance = Assert.IsType<PluginInstance>(manager.Get(id));
            Assert.NotNull(instance.Manifest);
            var state = File.ReadAllBytes(dirs.StateFile);
            string index = Path.Combine(home.Dir, "index.json");
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { index });
            manager.Market.FetchJson = _ => throw new InvalidOperationException("A local index should not fetch anything.");

            void Check(string? version, string expectedVersion)
            {
                var rows = new List<object>();
                if (version != null)
                    rows.Add(PyDict.Of("id", id, "version", version,
                        "download", PyDict.Of("url", "https://example.invalid/unused.zip", "sha256", new string('0', 64))));
                File.WriteAllText(index, PyJson.Dumps(PyDict.Of("schema", 1, "plugins", rows)));
                manager.Market.CheckUpdates(refresh: true);
                Assert.Empty(Py.ListOr(manager.Market.Rows(refresh: false).Get("errors")));
                var reply = manager.InfoRow(instance);
                Assert.Equal(expectedVersion, Py.S(reply.Get("updateAvailable")));
                var installed = DecodeRow<PluginInfo>(reply);
                Assert.Equal(expectedVersion.Length != 0, installed.UpdateAvailable);
                Assert.Equal(id, installed.Id);
                Assert.Equal("1.0.0", installed.Version);
                Assert.Equal("wpf-view", installed.Source);
                Assert.Equal(originalMarket, reply.Get("market"));
                Assert.False(installed.Enabled);
                Assert.Empty(installed.Granted);
                Assert.False(manager.HostRunning);
                Assert.Equal(state, File.ReadAllBytes(dirs.StateFile));
            }

            Check("1.1.0", "1.1.0");
            Check("1.0.0", "");
            Check("1.2.0", "1.2.0");
            Check(null, "");
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
            Config.CONFIG.data = config;
        }
    }

    private static T DecodeRow<T>(PyDict row)
    {
        // The headless runner references STJ 8.0.0.0; use the WPF parser's own
        // JsonElement identity (8.0.0.5) to test the same decode the UI calls.
        var decode = typeof(T).GetMethod(nameof(PluginInfo.From))!;
        var stj = decode.GetParameters()[0].ParameterType.Assembly;
        var doc = stj.GetType("System.Text.Json.JsonDocument", throwOnError: true)!;
        var options = stj.GetType("System.Text.Json.JsonDocumentOptions", throwOnError: true)!;
        var parse = doc.GetMethod("Parse", new[] { typeof(string), options })!;
        using var json = Assert.IsAssignableFrom<IDisposable>(
            parse.Invoke(null, new[] { PyJson.Dumps(row), Activator.CreateInstance(options) }));
        return Assert.IsType<T>(decode.Invoke(null, new[] { doc.GetProperty("RootElement")!.GetValue(json) }));
    }

	[Fact]
	public void DefaultIndexUrls_OnlyOfficialGitHubIssuesHashes()
	{
		Assert.Single(PluginMarket.DefaultIndexUrls);
		Assert.Equal(PluginMarket.DefaultIndexUrls.Length, PluginMarket.DefaultIndexUrls.Distinct().Count());
		Assert.All(PluginMarket.DefaultIndexUrls, u => Assert.StartsWith("https://", u));
		Assert.All(PluginMarket.DefaultIndexUrls, u => Assert.EndsWith("/index.json", u));
		Assert.Contains(PluginMarket.OfficialIndexUrl, PluginMarket.DefaultIndexUrls);
	}

	[Fact]
	public void DownloadCandidates_NonGithub_OnlySingle()
	{
		var list = PluginMarket.DownloadCandidates("https://example.com/a.zip", PluginMarket.DefaultMirrors());
		Assert.Single(list);
		Assert.Equal("https://example.com/a.zip", list[0]);
	}

	[Fact]
	public void DownloadCandidates_FollowsMirrorPriority()
	{
		const string url = "https://github.com/wfwwq/TipCL-market/releases/download/x/y.zip";
		const string path = "/wfwwq/TipCL-market/releases/download/x/y.zip";
		var mirrors = PluginMarket.DefaultMirrors();
		Assert.Equal(new[] { url }, PluginMarket.DownloadCandidates(url, mirrors));
		var backup = mirrors.Single(m => m.Id == "gh-proxy");
		backup.Enabled = true;
		backup.Priority = 0;
		Assert.Equal(new[] { url, "https://gh-proxy.com/https://github.com" + path },
			PluginMarket.DownloadCandidates(url, mirrors));
	}

	[Fact]
	public void EnabledMirrors_DisabledFilteredAndPrioritySorted()
	{
		// 关掉 GitHub 官方 + 调乱 priority → 输出只含启用的、按 priority 升序
		var stored = new List<object>
		{
			PyDict.Of("id", "github", "name", "GitHub 官方源", "raw_prefix", "https://raw.githubusercontent.com", "download_prefix", "https://github.com", "enabled", false, "priority", 1L),
			PyDict.Of("id", "cdn-gh-proxy", "name", "cdn 镜像", "raw_prefix", "https://cdn.gh-proxy.com/https://raw.githubusercontent.com", "download_prefix", "https://cdn.gh-proxy.com/https://github.com", "enabled", true, "priority", 5L),
			PyDict.Of("id", "ghproxy-vip", "name", "ghproxy.vip 镜像", "raw_prefix", "https://ghproxy.vip/https://raw.githubusercontent.com", "download_prefix", "https://ghproxy.vip/https://github.com", "enabled", true, "priority", 2L),
		};
		var list = PluginMarket.EnabledMirrors(stored);
		Assert.Equal(new[] { "ghproxy-vip", "cdn-gh-proxy" }, list.Select(m => m.Id));
	}

	[Fact]
	public void EnabledMirrors_NullConfig_FallsBackToDefaults()
	{
		var list = PluginMarket.EnabledMirrors(null);
		Assert.Equal("github", Assert.Single(list).Id);
	}

	[Fact]
	public void EnabledMirrors_EmptyConfig_StaysEmpty()
	{
		Assert.Empty(PluginMarket.EnabledMirrors(new List<object>()));
	}

	[Fact]
	public void MergeIndexes_DedupesByIdAcrossMirrors()
	{
		var entry = PyDict.Of(
			"id", "hello-plugin",
			"version", "0.1.0",
			"download", PyDict.Of("url", "https://example.com/p.zip", "sha256", new string('a', 64)));
		var index = PyDict.Of("schema", 1L, "name", "m", "plugins", new object[] { entry });
		// 同一索引经多个镜像地址重复出现，按 id 合并后只能剩一条
		var merged = PluginMarket.MergeIndexes(new (string, PyDict)[] { ("u1", index), ("u2", index) });
		var ids = merged.Select(m => Py.S(m.Get("id"))).ToArray();
		Assert.Equal(new[] { "hello-plugin" }, ids);
		Assert.Equal("m", Py.S(merged[0].Get("marketName")));
	}
}

public class PluginMarketMirrorExtraTests
{
	[Theory]
	[InlineData("false")]
	[InlineData("true")]
	[InlineData(1)]
	[InlineData(false)]
	public void StoredPackMirrorsRequireBooleanOptIn(object value)
	{
		var stored = new List<object>
		{
			PyDict.Of("id", PluginMarket.PackGitHub, "raw_prefix", "https://example.org", "download_prefix", "https://example.org", "enabled", value),
			PyDict.Of("id", PluginMarket.PackCnb, "raw_prefix", "https://cnb.cool/team/repo", "download_prefix", "https://cnb.cool", "enabled", value)
		};
		Assert.Empty(PluginMarket.EnabledMirrors(stored));
		Assert.All(PluginMarket.SettingsMirrors(stored).Where(m => m.Id != "github"), m => Assert.False(m.Enabled));
	}

	[Fact]
	public void OlderSettingsGainOnlyDisabledPackMirrorsAndRetainPriority()
	{
		var rows = PluginMarket.SettingsMirrors(new List<object>
		{
			PyDict.Of("id", "b", "raw_prefix", "https://b.example", "download_prefix", "https://b.example", "enabled", false, "priority", 22L),
			PyDict.Of("id", "a", "raw_prefix", "https://a.example", "download_prefix", "https://a.example", "enabled", true, "priority", 4L),
		});
		Assert.Equal(new[] { "github", "a", "b", PluginMarket.PackGitHub, PluginMarket.PackCnb }, rows.Select(m => m.Id));
		Assert.Equal(new[] { true, true, false, false, false }, rows.Select(m => m.Enabled));
	}

	[Fact]
	public void DownloadCandidates_CustomMirrorParticipates()
	{
		var mirrors = new List<PluginMarket.GhMirror>
		{
			new() { Id = "custom-x", Label = "我的镜像", RawPrefix = "https://gh.example.com/https://raw.githubusercontent.com", DownloadPrefix = "https://gh.example.com/https://github.com", Enabled = true, Priority = 1 },
			new() { Id = "github", Label = "GitHub 官方源", RawPrefix = "https://raw.githubusercontent.com", DownloadPrefix = "https://github.com", Enabled = true, Priority = 2 },
		};
		const string url = "https://github.com/wfwwq/TipCL-market/releases/download/v/p.zip";
		Assert.Equal(new[] { url, "https://gh.example.com/" + url }, PluginMarket.DownloadCandidates(url, mirrors));
		foreach (var foreign in new[] { "https://github.com/a/b/releases/download/v/p.zip",
			url + "?private=1", url + "#token", "https://raw.githubusercontent.com/wfwwq/TipCL-market/main/index.json" })
			Assert.Equal(new[] { foreign }, PluginMarket.DownloadCandidates(foreign, mirrors));
	}

	[Fact]
	public void DownloadCandidates_DisabledMirrorExcluded()
	{
		var mirrors = PluginMarket.EnabledMirrors(new List<object>
		{
			PyDict.Of("id", "github", "name", "GitHub 官方源", "raw_prefix", "https://raw.githubusercontent.com", "download_prefix", "https://github.com", "enabled", true, "priority", 1L),
			PyDict.Of("id", "gh-proxy", "name", "gh-proxy.com 镜像", "raw_prefix", "https://gh-proxy.com/https://raw.githubusercontent.com", "download_prefix", "https://gh-proxy.com/https://github.com", "enabled", false, "priority", 2L),
		});
		var list = PluginMarket.DownloadCandidates("https://github.com/a/b/releases/download/v/p.zip", mirrors);
		Assert.Single(list);
		Assert.Equal("https://github.com/a/b/releases/download/v/p.zip", list[0]);
	}

	[Fact]
	public void EnabledMirrors_InvalidPrefixDropped()
	{
		// 前缀不是 https:// 的条目丢弃，不能让拼接出 http:// 明文或坏地址
		var mirrors = PluginMarket.EnabledMirrors(new List<object>
		{
			PyDict.Of("id", "bad", "name", "坏镜像", "raw_prefix", "http://evil.example.com", "download_prefix", "http://evil.example.com", "enabled", true, "priority", 1L),
			PyDict.Of("id", "github", "name", "GitHub 官方源", "raw_prefix", "https://raw.githubusercontent.com", "download_prefix", "https://github.com", "enabled", true, "priority", 2L),
		});
		Assert.Equal(new[] { "github" }, mirrors.Select(m => m.Id));
	}
}
