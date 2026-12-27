using System;
using System.Diagnostics;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class DiagnosticCommandOutputTests
{
    [Fact]
    public void DiagnosticsDoNotAppendStderrToHardwareData()
    {
        bool win = OperatingSystem.IsWindows();
        var dir = Directory.CreateTempSubdirectory("tipcl-probe-output-");
        try
        {
            string path = Path.Combine(dir.FullName, win ? "sample.cmd" : "sample.sh");
            File.WriteAllText(path, win ? "@echo off\r\necho {\u0022label\u0022:\u0022fixture\u0022}\r\necho optional field missing 1>&2\r\n"
                : "printf '%s\\n' '{\"label\":\"fixture\"}'\nprintf '%s\\n' 'optional field missing' >&2\n");
            string[] cmd = win ? new[] { "cmd.exe", "/d", "/c", path } : new[] { "/bin/sh", path };
            Assert.Equal("{\"label\":\"fixture\"}", Sysinfo._run(cmd, 5));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void AnInheritedOutputPipeCannotReturnAnIncompleteProbeAsSuccess()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("tipcl-probe-deadline-");
        try
        {
            string path = Path.Combine(dir.FullName, "sample.sh");
            File.WriteAllText(path, "/bin/sleep 3 &\necho incomplete\n");
            var timer = Stopwatch.StartNew();
            Assert.Equal("", Sysinfo._run(new[] { "/bin/sh", path }, 0.20));
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2.5), "A helper held the pipe beyond the requested probe deadline");
        }
        finally { dir.Delete(true); }
    }
}
