using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

public class PluginMarketTests
{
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
