using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MacGpuInfoTests
{
    [Fact]
    public void AppleUnifiedMemoryAndDisplayInventoryAreNotPublishedAsGpuFields()
    {
        var rows = SystemInfo.ParseMacGpus("""
            {"SPDisplaysDataType":[{"sppci_model":"Apple M2 Pro","spdisplays_vendor":"sppci_vendor_Apple",
            "spdisplays_vram_shared":"16 GB","spdisplays_ndrvs":[{"_name":"Fixture display","serial":"ignored"}]}]}
            """);
        var gpu = Py.D(Assert.Single(rows));
        Assert.Equal(4, gpu.Count);
        Assert.Equal("Apple M2 Pro", gpu["name"]);
        Assert.Equal("Apple", gpu["vendor"]);
        Assert.Equal("", gpu["driver"]);
        Assert.Equal(0L, gpu["vram_mb"]);
    }

    [Fact]
    public void ReportsBothIntelAndDiscreteGpuWithoutConfusingSharedAndDedicatedMemory()
    {
        var rows = SystemInfo.ParseMacGpus("""
            {"SPDisplaysDataType":[{"sppci_model":"Intel UHD Graphics 630","spdisplays_vram_shared":"1536 MB"},
            {"sppci_model":"AMD Radeon Pro 5500M","spdisplays_vram":"4 GB"}]}
            """);
        Assert.Equal(2, rows.Count);
        Assert.Equal(0L, Py.D(rows[0])["vram_mb"]);
        Assert.Equal("AMD", Py.D(rows[1])["vendor"]);
        Assert.Equal(4096L, Py.D(rows[1])["vram_mb"]);
    }

    [Fact]
    public void MissingHardwareReportIsNotMistakenForADisplay()
    {
        Assert.Empty(SystemInfo.ParseMacGpus("unavailable"));
        Assert.Empty(SystemInfo.ParseMacGpus("""{"SPDisplaysDataType":[{"_name":"Display"}]}"""));
    }
}
