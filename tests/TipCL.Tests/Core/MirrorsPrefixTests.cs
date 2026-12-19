// 镜像前缀解析回归(audit: Net/镜像配置缺陷)。
//
// 为什么补:旧实现把 `github_proxy_prefixes` 里的字符串当 char 序列逐字符拆开,
// Prefixes() 返回 ["h","t","t","p",...] → GithubCandidates 拼出 "hhttps://github.com/…" 这种
// 死地址;而数组/空值虽然能走通,却没有用例钉住。这里把「字符串 / 数组 / 空」三种输入的
// 归一结果钉死；两宿主保持各自原有的镜像顺序，官方模式和明确关闭均只返回直连。
//
// 纯解析 + 内存里的 Config,不发网络请求。
using System;
using System.Collections.Generic;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
#endif
public class MirrorsPrefixTests
{
    /// <summary>改 Config.CONFIG 的用例一律还原:静态配置会漏给后面的用例。</summary>
    private static void WithPrefixConfig(object? value, Action body)
    {
        object? previous = Config.CONFIG.Get("github_proxy_prefixes");
        try
        {
            Config.CONFIG.Set("github_proxy_prefixes", value!);
            body();
        }
        finally
        {
            Config.CONFIG.Set("github_proxy_prefixes", previous!);
        }
    }

    [Theory]
    [MemberData(nameof(PrefixConfigs))]
    public void DownloadPlanNormalizesStringArrayAndEmpty(object? raw, string[] expected)
    {
        const string url = "https://github.com/example/fixture/releases/download/synthetic/test.zip";
        WithDownloadSource("auto", () => WithPrefixConfig(raw, () =>
            Assert.Equal(WithHostPriority(url, expected), Source.ExpandDownloadUrls(url))));
    }

    public static IEnumerable<object?[]> PrefixConfigs()
    {
        // 字符串 = 一个前缀,不是 char 序列;末尾漏写 '/' 时补齐,否则拼不出可用的候选地址
        yield return new object?[] { "https://mirror.example/gh", new[] { "https://mirror.example/gh/" } };

        // 数组 = 多个前缀:逐项 trim、补 '/'、去重,并保持配置顺序
        yield return new object?[]
        {
            new List<object> { " https://a.example/ ", "https://b.example", "https://a.example/" },
            new[] { "https://a.example/", "https://b.example/" },
        };

        // 空数组 / 空串 = 明确不要第三方镜像(直连 GitHub),不能悄悄回落成内置的 5 个镜像
        yield return new object?[] { new List<object>(), Array.Empty<string>() };
        yield return new object?[] { "", Array.Empty<string>() };

        // null = 未配置,回落到内置默认镜像
        yield return new object?[] { null, Mirrors.GITHUB_PROXY_PREFIXES };
    }

    [Fact]
    public void GithubCandidates_PreservesHostPriorityWithConfiguredMirror()
    {
        const string url = "https://github.com/wfwwq/TipCL/releases/download/v1/TipCL.AppImage";
        WithPrefixConfig(new List<object> { "https://mirror.example/" }, () =>
        {
            List<string> candidates = Mirrors.GithubCandidates(url);

            Assert.Equal(WithHostPriority(url, "https://mirror.example/"), candidates);
        });
    }

    private static List<string> WithHostPriority(string url, params string[] proxies)
    {
        var expected = new List<string>();
#if !WPF_CLIENT_TESTS
        expected.Add(url);
#endif
        foreach (string proxy in proxies) expected.Add(proxy + url);
#if WPF_CLIENT_TESTS
        expected.Add(url);
#endif
        return expected;
    }

    private static void WithDownloadSource(string source, Action body)
    {
        object? previous = Config.CONFIG.Get("download_source");
        var probe = Source.ProbeHook;
        try
        {
            // A regression must still fail offline if it accidentally tries to speed-probe GitHub.
            Source.ProbeHook = () => throw new InvalidOperationException("GitHub candidate planning must not probe.");
            Config.CONFIG.Set("download_source", source);
            body();
        }
        finally
        {
            Source.ProbeHook = probe;
            Config.CONFIG.Set("download_source", previous!);
        }
    }

    [Theory]
    [InlineData("official", true)]
    [InlineData("bmclapi", false)]
    [InlineData("auto", false)]
    public void DownloadPlanPreservesHostPriorityAndHonorsOfficialOnly(string source, bool officialOnly)
    {
        const string url = "https://github.com/example/fixture/releases/download/synthetic/test.zip";
        const string proxy = "https://fixture.invalid/mirror/";
        WithDownloadSource(source, () => WithPrefixConfig(new List<object> { proxy }, () =>
            Assert.Equal(officialOnly ? new List<string> { url } : WithHostPriority(url, proxy), Source.ExpandDownloadUrls(url))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DownloadPlanDoesNotRestoreDisabledGitHubProxies(bool array)
    {
        const string url = "https://github.com/example/fixture/releases/download/synthetic/test.zip";
        WithDownloadSource("auto", () => WithPrefixConfig(array ? new List<object>() : "", () =>
            Assert.Equal(new[] { url }, Mirrors.ExpandDownloadUrls(url))));
    }

    [Fact]
    public void DownloadPlanPreservesEachHostsBuiltInProxyOrder()
    {
        const string url = "https://github.com/example/fixture/releases/download/synthetic/test.zip";
        WithDownloadSource("auto", () => WithPrefixConfig(null, () =>
            Assert.Equal(WithHostPriority(url, Mirrors.GITHUB_PROXY_PREFIXES), Source.ExpandDownloadUrls(url))));
    }
}
