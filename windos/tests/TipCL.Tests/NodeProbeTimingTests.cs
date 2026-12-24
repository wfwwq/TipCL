using System;
using System.Diagnostics;
using System.IO;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public class NodeProbeTimingTests
{
    [Fact]
    public void VersionProbesRejectLateAndFailedResponses()
    {
        using var home = new TestHome();
        string exe = Path.Combine(home.Dir, OperatingSystem.IsWindows() ? "probe.exe" : "probe");
        if (OperatingSystem.IsWindows())
        {
            // Build a tiny inert fixture with the .NET Framework compiler supplied by Windows.
            var csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "Microsoft.NET", "Framework", "v4.0.30319", "csc.exe");
            var source = Path.Combine(home.Dir, "probe.cs");
            File.WriteAllText(source, """
                class Probe { static int Main() {
                    string mode = System.IO.File.ReadAllText(System.Reflection.Assembly.GetExecutingAssembly().Location + ".mode");
                    if (mode == "slow") System.Threading.Thread.Sleep(3000);
                    System.Console.WriteLine("v24.0.0"); return mode == "failed" ? 7 : 0;
                }}
                """);
            var args = new ProcessStartInfo(csc) { UseShellExecute = false, CreateNoWindow = true };
            args.ArgumentList.Add("/nologo"); args.ArgumentList.Add("/out:" + exe); args.ArgumentList.Add(source);
            using var compile = Process.Start(args)!;
            Assert.True(compile.WaitForExit(15000));
            Assert.Equal(0, compile.ExitCode);
        }
        else
        {
            File.WriteAllText(exe, "#!/bin/sh\nmode=$(cat \"$0.mode\")\n[ \"$mode\" != slow ] || sleep 3\necho v24.0.0\n[ \"$mode\" != failed ]\n");
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.UserWrite);
        }
        File.WriteAllText(exe + ".mode", "ok");
        Assert.Equal("24.0.0", NodeRuntime.ProbeVersion(exe));
        File.WriteAllText(exe + ".mode", "failed");
        Assert.Null(NodeRuntime.ProbeVersion(exe));
        File.WriteAllText(exe + ".mode", "slow");
        var watch = Stopwatch.StartNew();
        Assert.Null(NodeRuntime.ProbeVersion(exe, 150));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2.5), "Deadline ignored: " + watch.Elapsed);
    }
}
