using System;
using System.IO;
using System.Diagnostics;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public class NodeSystemDiscoveryTests
{
    [Fact]
    public void CompletedVersionShimMustNotWaitForBackgroundHelpers()
    {
        if (OperatingSystem.IsWindows()) return;
        var home = Directory.CreateTempSubdirectory("tipcl-node-timeout-");
        try
        {
            string exe = Path.Combine(home.FullName, "node");
            File.WriteAllText(exe, "#!/bin/sh\n/bin/sleep 3 &\necho v24.1.0\n");
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var timer = Stopwatch.StartNew();
            Assert.Null(NodeRuntime.ProbeVersion(exe, 150));
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2.5), "Helper held the probe past its deadline");
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public void EarlierUnusableNodeDoesNotHideSupportedSystemInstallation()
    {
        if (OperatingSystem.IsWindows()) return; // Fixture executables use sh, never a real Node install.
        var home = Directory.CreateTempSubdirectory("tipcl-node-path-");
        string? path = Environment.GetEnvironmentVariable("PATH"), forced = Environment.GetEnvironmentVariable("TIPCL_NODE");
        try
        {
            string MakeNode(string label, string version)
            {
                string directory = home.CreateSubdirectory(label).FullName;
                string exe = Path.Combine(directory, "node");
                File.WriteAllText(exe, "#!/bin/sh\n[ \"$1\" = --version ] || exit 1\nprintf '%s\\n' '" + version + "'\n");
                File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                return directory;
            }
            string old = MakeNode("old", "v18.1.0"), current = MakeNode("current", "v22.5.0");
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, old, current));
            Environment.SetEnvironmentVariable("TIPCL_NODE", null);
            var node = NodeRuntime.Locate(new PluginDirs(home.FullName));
            Assert.Equal(Path.Combine(current, "node"), node?.Path);
            Assert.Equal("system", node?.Source);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            Environment.SetEnvironmentVariable("TIPCL_NODE", forced);
            home.Delete(true);
        }
    }
}
