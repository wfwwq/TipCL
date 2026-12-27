using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class MountedDiskSpaceTests
{
    [Fact]
    public void MissingNestedDownloadUsesTheFilesystemOfItsDestination()
    {
        if (OperatingSystem.IsWindows()) return;
        foreach (var directory in new[] { Path.GetTempPath(), "/dev/shm", AppContext.BaseDirectory })
        {
            if (!Directory.Exists(directory)) continue;
            var drive = new DriveInfo(directory);
            long before = drive.AvailableFreeSpace;
            long? free = Downloader.FreeBytes(Path.Combine(directory, Guid.NewGuid().ToString("N"), "archives", "file.zip"));
            long after = drive.AvailableFreeSpace;
            Assert.NotNull(free);
            // Other jobs on the same filesystem can be writing while this runs.
            const long margin = 16L * 1024 * 1024;
            Assert.InRange(free.Value, Math.Min(before, after) - margin, Math.Max(before, after) + margin);
        }
    }
}
