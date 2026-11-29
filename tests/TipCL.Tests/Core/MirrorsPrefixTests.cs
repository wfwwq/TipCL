// 镜像前缀解析回归(audit: Net/镜像配置缺陷)。
//
// 为什么补:旧实现把 `github_proxy_prefixes` 里的字符串当 char 序列逐字符拆开,
// Prefixes() 返回 ["h","t","t","p",...] → GithubCandidates 拼出 "hhttps://github.com/…" 这种
// 死地址;而数组/空值虽然能走通,却没有用例钉住。这里把「字符串 / 数组 / 空」三种输入的
// 归一结果钉死,并额外守住「官方 URL 排第一、第三方镜像只作回退」这条自更新默认策略。
//
// 纯解析 + 内存里的 Config,不发网络请求。
using System;
using System.Collections.Generic;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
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
    public void Prefixes_NormalizesStringArrayAndEmpty(object? raw, string[] expected)
    {
        WithPrefixConfig(raw, () => Assert.Equal(expected, Mirrors.Prefixes()));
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
    public void GithubCandidates_OfficialUrlFirst_ThenConfiguredMirror()
    {
        const string url = "https://github.com/wfwwq/TipCL/releases/download/v1/TipCL.AppImage";
        WithPrefixConfig(new List<object> { "https://mirror.example/" }, () =>
        {
            List<string> candidates = Mirrors.GithubCandidates(url);

            Assert.Equal(new[]
            {
                url,
                "https://mirror.example/" + url,
            }, candidates);
        });
    }
}
