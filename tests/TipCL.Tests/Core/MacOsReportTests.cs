using System;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class MacOsReportTests
{
    [Fact]
    public void NativeMacDiagnosticsReportItsProductAndDarwinKernel()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var os = Py.D(Sysinfo.Collect(force: true, scan_system_java: false)["os"]);
        Assert.Equal("Darwin", os["system"]);
        Assert.StartsWith("macOS-", Py.S(os["platform"]));
        Assert.False(string.IsNullOrWhiteSpace(Py.S(os["release"])));
        Assert.Contains("Darwin", Py.S(os["version"]));
        Assert.DoesNotContain("Linux", Py.S(os["display"]));
    }
}
