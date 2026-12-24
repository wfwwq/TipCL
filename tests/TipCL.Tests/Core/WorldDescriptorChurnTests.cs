using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests.Core;

public class WorldDescriptorChurnTests
{
    [Fact]
    public async Task ReusedDescriptorForUnrelatedFileDoesNotBlockWorld()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("tipcl-world-fd-");
        using var stop = new CancellationTokenSource();
        try
        {
            var world = root.CreateSubdirectory("world");
            string outside = Path.Combine(root.FullName, "other-file");
            File.WriteAllText(outside, "");
            string proc = Path.Combine(root.FullName, "proc");
            string pid = Path.Combine(proc, "91734001");
            string fd = Directory.CreateDirectory(Path.Combine(pid, "fd")).FullName;
            File.WriteAllText(Path.Combine(pid, "comm"), "java");
            string entry = Path.Combine(fd, "8");
            using var ready = new ManualResetEventSlim();
            var churn = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    File.CreateSymbolicLink(entry, outside);
                    ready.Set();
                    File.Delete(entry);
                }
            });
            try
            {
                Assert.True(ready.Wait(TimeSpan.FromSeconds(5)));
                for (int i = 0; i < 512; i++)
                    Assert.False(WorldInUse.ScanProc(world.FullName, proc, out string reason), reason);
            }
            finally { stop.Cancel(); await churn; }
        }
        finally { root.Delete(true); }
    }
}
