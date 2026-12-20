using System;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Pages;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionGcTests
{
    // The WPF host does not grant internals access to test assemblies.
    private static T PickerMethod<T>(string name) where T : Delegate =>
        typeof(VersionSetupDialog).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<T>();

    [Theory]
    [InlineData("", "auto", "auto")]
    [InlineData("auto", "", "")]
    [InlineData("", "g1_tuned", "g1_tuned")]
    [InlineData("g1_tuned", "g1_tuned", null)]
    [InlineData("future-preset", "", null)]
    [InlineData("g1", "serial", "serial")]
    public void EditorOnlyWritesAnExplicitChange(string before, string choice, string expected)
    {
        var index = PickerMethod<Func<string, int>>("GcIndex");
        var edit = PickerMethod<Func<int, int, string?>>("GcEdit");
        Assert.Equal(expected, edit(index(before), index(choice)));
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
