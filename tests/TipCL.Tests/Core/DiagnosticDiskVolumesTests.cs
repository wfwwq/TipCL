using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class DiagnosticDiskVolumesTests
{
    [Fact]
    public void UnixDiagnosticsIdentifyTheVolumeWhoseCapacityTheyShow()
    {
        if (OperatingSystem.IsWindows()) return;
        var volume = DriveInfo.GetDrives().FirstOrDefault(d => d.Name == "/dev/shm")
            ?? DriveInfo.GetDrives().FirstOrDefault(d => d.Name == "/tmp");
        if (volume == null) return; // No suitable second mounted filesystem on this host.
        var previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(volume.Name);
            var read = typeof(Sysinfo).GetMethod("_disk_info", BindingFlags.NonPublic | BindingFlags.Static)!;
            var disks = ((IEnumerable<object>)read.Invoke(null, null)!).Select(Py.D).ToList();
            Assert.Single(disks, row => Py.S(row["path"]) == "/");
            var mounted = Assert.Single(disks, row => Py.S(row["path"]) == volume.Name);
            Assert.Equal(Math.Round(volume.TotalSize / 1073741824d, 1), Convert.ToDouble(mounted["total_gb"]));
        }
        finally { Utils.SetRoot(previous); }
    }
}
