using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Pages;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionGcTests
{
    [Theory]
    [InlineData("", "auto", "auto")]
    [InlineData("auto", "", "")]
    [InlineData("", "g1_tuned", "g1_tuned")]
    [InlineData("g1_tuned", "g1_tuned", null)]
    [InlineData("future-preset", "", null)]
    [InlineData("g1", "serial", "serial")]
    public void EditorOnlyWritesAnExplicitChange(string before, string choice, string expected)
    {
        Assert.Equal(expected, VersionSetupDialog.GcEdit(VersionSetupDialog.GcIndex(before), VersionSetupDialog.GcIndex(choice)));
    }

    [Fact]
    public void SerialPresetReachesGameWithoutOverridingManualCollector()
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var instance = new Instance("fixture");
            instance.Create();
            VersionSettings.Save(instance, "v1", PyDict.Of("isolation", "none", "gc", "serial", "jvm_args", "-Xss2m"));
            Assert.Equal("-XX:+UseSerialGC -Xss2m", LaunchFlow.Prepare(instance, "v1").Get("jvm_args"));
            VersionSettings.Save(instance, "v1", PyDict.Of("jvm_args", "-XX:+UseG1GC"));
            Assert.Equal("-XX:+UseG1GC", LaunchFlow.Prepare(instance, "v1").Get("jvm_args"));
        }
        finally { Config.Reset(); }
    }
}
