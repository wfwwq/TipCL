using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public class JavaVersionProbeTests
{
    [Theory]
    [InlineData("25-ea", 25L)]
    [InlineData("25-ea+3", 25L)]
    [InlineData("25+3", 25L)]
    [InlineData("25", 25L)]
    [InlineData("21.0.2+13-LTS", 21L)]
    [InlineData("1.8.0_402-b06", 8L)]
    [InlineData("25oops", null)]
    [InlineData("25+oops", null)]
    [InlineData("ea", null)]
    public void SelectedRuntimeUsesFeatureVersion(string version, long? expected)
    {
        string exe = Path.GetTempFileName();
        var previous = Java.VersionOutputHook;
        try
        {
            Java.VersionOutputHook = _ => "openjdk version \"" + version + "\"";
            Assert.Equal(expected, Java.GetJavaMajor(exe));
            var metadata = PyDict.Of("javaVersion", PyDict.Of("majorVersion", 25L));
            Assert.Equal(expected >= 25, Java.JavaUsableFor(metadata, exe));
        }
        finally
        {
            Java.VersionOutputHook = previous;
            Java.ResetCaches();
            File.Delete(exe);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RuntimeReplacedAtSamePathIsReprobedBeforeLaunch(bool stableLauncher)
    {
        var dir = Directory.CreateTempSubdirectory("tipcl-java-cache-");
        var previous = Java.VersionOutputHook;
        try
        {
            string bin = Path.Combine(dir.FullName, "bin");
            Directory.CreateDirectory(bin);
            string exe = Path.Combine(bin, OperatingSystem.IsWindows() ? "java.exe" : "java");
            string release = Path.Combine(dir.FullName, "release");
            string source = stableLauncher ? release : exe;
            File.WriteAllText(exe, "loader");
            File.WriteAllText(source, "17");
            var stamp = DateTime.UtcNow.AddMinutes(-3);
            File.SetLastWriteTimeUtc(source, stamp);
            int probes = 0;
            Java.VersionOutputHook = _ => { probes++; return "openjdk version \"" + File.ReadAllText(source) + "\""; };
            var required = PyDict.Of("javaVersion", PyDict.Of("majorVersion", 21L));
            Assert.False(Java.JavaUsableFor(required, exe));
            Assert.Equal(17L, Java.GetJavaMajor(exe));
            Assert.Equal(1, probes); // An unchanged runtime does not start another version probe.

            File.WriteAllText(source, "21");
            File.SetLastWriteTimeUtc(source, stamp.AddMinutes(1));
            Assert.True(Java.JavaUsableFor(required, exe));
            Assert.Equal(21L, Java.GetJavaMajor(exe));
            Assert.Equal(2, probes);
            File.WriteAllText(source, "8");
            File.SetLastWriteTimeUtc(source, stamp.AddMinutes(2));
            Assert.False(Java.JavaUsableFor(required, exe));
            Assert.Equal(3, probes);
        }
        finally { Java.VersionOutputHook = previous; Java.ResetCaches(); dir.Delete(true); }
    }
}
