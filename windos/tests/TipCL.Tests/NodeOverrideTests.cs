using System;
using System.IO;
using System.Runtime.InteropServices;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public class NodeOverrideTests
{
    [Fact]
    public void OldOverrideDoesNotHideASupportedFallback()
    {
        // An installed SDK is an ordinary executable whose --version is a valid,
        // below-minimum semver. No old Node distribution or network is needed.
        string sdk = Path.Combine(new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory()).Parent!.Parent!.Parent!.FullName,
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        var probe = SemVer.TryParse(NodeRuntime.ProbeVersion(sdk));
        if (probe == null || probe.Major >= NodeRuntime.MinMajor) return;

        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        string previous = Environment.GetEnvironmentVariable("TIPCL_NODE");
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_NODE", null);
            var expected = NodeRuntime.Locate(dirs);
            Environment.SetEnvironmentVariable("TIPCL_NODE", sdk);
            var actual = NodeRuntime.Locate(dirs);
            Assert.Equal(expected?.Path, actual?.Path);
            Assert.Equal(expected?.Source, actual?.Source);
            if (expected != null)
            {
                Environment.SetEnvironmentVariable("TIPCL_NODE", expected.Path);
                Assert.Equal("env", NodeRuntime.Locate(dirs)?.Source);
            }
        }
        finally { Environment.SetEnvironmentVariable("TIPCL_NODE", previous); }
    }
}
