using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MojangRuntimePlatformTests
{
    [Theory]
    [InlineData("osx", "mac-os")]
    [InlineData("osx-arm64", "mac-os-arm64")]
    [InlineData("linux", "linux")]
    [InlineData("linux-i386", "linux-i386")]
    [InlineData("windows-arm64", "windows-arm64")]
    public void SelectsOfficialArchitectureWithoutChangingInstalledId(string installedId, string expected)
    {
        var index = new PyDict();
        foreach (string key in new[] { "mac-os", "mac-os-arm64", "linux", "linux-i386", "windows-arm64" })
            index[key] = PyDict.Of("fixture", key);
        Assert.Equal(expected, Java.RuntimePlatform(index, installedId)?.Get("fixture"));
    }

    [Fact]
    public void PrefersOfficialBucketButRetainsOlderCachedAlias()
    {
        var old = PyDict.Of("fixture", "cached Intel");
        var official = PyDict.Of("fixture", "published Intel");
        var index = PyDict.Of("osx", old);
        Assert.Same(old, Java.RuntimePlatform(index, "osx"));
        Assert.Null(Java.RuntimePlatform(index, "osx-arm64"));
        index["mac-os"] = official;
        Assert.Same(official, Java.RuntimePlatform(index, "osx"));
    }
}
