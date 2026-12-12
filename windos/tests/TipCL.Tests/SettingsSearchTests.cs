using TipCL.Pages;
using Xunit;

namespace TipCL.Tests;

public class SettingsSearchTests
{
    [Theory]
    [InlineData("proxy", "跟随系统代理", "network proxy 系统代理", "下载与网络")]
    [InlineData(" 游戏  RAM ", "Default memory", "默认内存 ram", "游戏 Game")]
    [InlineData("JVM 参数", "JVM arguments", "默认 JVM 参数", "游戏")]
    [InlineData("Java.exe", "自定义路径", "java path java.exe", "Java")]
    public void SharedMatchingUsesBothLanguagesAndSectionWords(string query, string name, string aliases, string group)
    {
        Assert.True(SettingsSearchMatch.Score(query, name, aliases, group) >= 0);
        Assert.Equal(-1, SettingsSearchMatch.Score("unmatched", name, aliases, group));
    }

    [Fact]
    public void ExactLabelPrecedesGroupMatchesAndEmptyQueriesHaveNoHits()
    {
        int label = SettingsSearchMatch.Score("Language", "language", "", "Launcher");
        int group = SettingsSearchMatch.Score("Language", "Default", "", "Language");
        Assert.True(label >= 0 && label < group);
        Assert.Equal(-1, SettingsSearchMatch.Score("  ", "language", "locale", "Launcher"));
    }
}
