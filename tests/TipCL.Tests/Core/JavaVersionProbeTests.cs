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
}
