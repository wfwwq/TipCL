using System;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MacCpuInfoTests
{
    [Theory]
    [InlineData("Apple M2 Pro", 10, 10)]
    [InlineData("Intel(R) Core(TM) i7", 12, 6)]
    public void MacCpuCountsUseNamedFields(string name, int logical, int physical)
    {
        var cpu = Sysinfo.MacCpuSample($"hw.logicalcpu: {logical}\nmachdep.cpu.brand_string: {name}\nhw.physicalcpu: {physical}");
        Assert.Equal(name, cpu["name"]);
        Assert.Equal((long)logical, cpu["cores_logical"]);
        Assert.Equal((long)physical, cpu["cores_physical"]);
    }

    [Fact]
    public void MissingBrandOrBadCountsAreNotSubstitutedForEachOther()
    {
        var cpu = Sysinfo.MacCpuSample("sysctl: unknown oid 'machdep.cpu.brand_string'\nhw.logicalcpu: 4\nhw.physicalcpu: 40");
        Assert.False(string.IsNullOrWhiteSpace(Py.S(cpu["name"])));
        Assert.Equal(4L, cpu["cores_logical"]);
        Assert.Equal(0L, cpu["cores_physical"]);
    }
    [Fact]
    public void NativeMacReportsTheEnabledPhysicalCoreCount()
    {
        if (!OperatingSystem.IsMacOS()) return;
        string count = Sysinfo._run(new[] { "/usr/sbin/sysctl", "-n", "hw.physicalcpu" }, 3);
        Assert.True(long.TryParse(count, out long expected) && expected > 0);
        Assert.Equal(expected, SystemInfo.Cpu()["cores_physical"]);
        Assert.Equal(expected, Sysinfo.CpuCountPhysical());
    }
}
