// P2「镜像前缀配置被逐字符拆开」:Mirrors.Prefixes 以前把字符串配置当 char 序列遍历,
// 一条 "https://ghproxy.vip/" 会变成 21 条单字符前缀,候选 URL 全是 "hhttps://github.com/…" 这种废地址 ——
// 手改过 config.json(或旧版本写进字符串)的用户等于镜像全关。
// 现在字符串按逗号/分号/空白分隔解析,一条也能用;空表回落到内置默认。
//
// 改的是进程级 Config.CONFIG,故挂在串行集合里,用完还原。
using System.Collections.Generic;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class MirrorsConfigTests
{
    private const string Target = "https://github.com/wfwwq/TipCL/releases/download/v1/a.zip";

    [Fact]
    public void StringConfig_IsSplitBySeparators_NotByCharacter()
    {
        object? saved = Config.CONFIG.Get("github_proxy_prefixes");
        try
        {
            Config.CONFIG.Set("github_proxy_prefixes", "https://mirror-a.example/, https://mirror-b.example/\nhttps://mirror-c.example/");

            List<string> got = Mirrors.GithubCandidates(Target);

            Assert.Equal(new[]
            {
                "https://mirror-a.example/" + Target,
                "https://mirror-b.example/" + Target,
                "https://mirror-c.example/" + Target,
                Target,
            }, got);
        }
        finally
        {
            Config.CONFIG.Set("github_proxy_prefixes", saved!);
        }
    }

    [Fact]
    public void SingleStringPrefix_IsKeptWhole()
    {
        object? saved = Config.CONFIG.Get("github_proxy_prefixes");
        try
        {
            Config.CONFIG.Set("github_proxy_prefixes", "https://only-mirror.example/");

            List<string> got = Mirrors.GithubCandidates(Target);

            Assert.Equal(new[] { "https://only-mirror.example/" + Target, Target }, got);
        }
        finally
        {
            Config.CONFIG.Set("github_proxy_prefixes", saved!);
        }
    }
}
