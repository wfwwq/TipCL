using System;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MacSystemMemoryTests
{
    private const long Total = 32L << 30;
    private static string Snapshot(int pageSize) =>
        $"Mach Virtual Memory Statistics: (page size of {pageSize} bytes)\n" +
        "Pages free: 65536.\nPages active: 88888.\nPages inactive: 196608.\n" +
        "Pages speculative: 262144.\nFile-backed pages: 123456.\nPages purgeable: 22222.\n";

    [Theory]
    [InlineData(4096, 2, 94)]
    [InlineData(16384, 8, 75)]
    public void DistinctReclaimablePagesUseReportedPageSize(int pageSize, int availableGb, long load)
        => Assert.Equal((Total, (long)availableGb << 30, load),
            Sysinfo.MacMemorySample(Total.ToString(), Snapshot(pageSize)));

    [Fact]
    public void UnavailableOrInconsistentStatisticsKeepKnownPhysicalTotal()
    {
        Assert.Equal((Total, 0L, 0L), Sysinfo.MacMemorySample(Total.ToString(), ""));
        Assert.Equal((Total, 0L, 0L), Sysinfo.MacMemorySample(Total.ToString(),
            Snapshot(16384).Replace("65536.", "999999999999999999.")));
        Assert.Equal((0L, 0L, 0L), Sysinfo.MacMemorySample("not available", Snapshot(4096)));
    }

    [Fact]
    public void MacSmartRecommendationUsesDetectedRam()
    {
        if (!OperatingSystem.IsMacOS()) return;
        long bytes = Py.Int(Sysinfo.MemoryInfo()["total_bytes"]);
        Assert.True(bytes > 0);
        Assert.Equal(Math.Round(bytes / (1024d * 1024 * 1024), 1),
            Py.Float(Sysinfo.GetSmartRecommendation()["total_ram_gb"]));
    }
}
