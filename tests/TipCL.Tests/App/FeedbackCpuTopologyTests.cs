using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

public class FeedbackCpuTopologyTests
{
    [Fact]
    public void LinuxFeedbackCpuSectionReportsCoresRatherThanProcessorPackages()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/proc/cpuinfo")) return;
        // Exercise only the CPU section displayed by local feedback diagnostics, without gathering a full report.
        var probe = typeof(Sysinfo).GetMethod("_probe_cpu", BindingFlags.Static | BindingFlags.NonPublic)!;
        var cpu = Assert.IsType<PyDict>(probe.Invoke(null, null));
        long physical = Py.Int(SystemInfo.Cpu().Get("cores_physical"));
        Assert.Equal(physical, Py.Int(cpu.Get("cores_physical")));
    }
}
