using System;
using System.IO;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class SnapshotSpaceEstimateTests
{
    [Fact]
    public void DiskPreflightRecognizesCompleteSplitRegionsWithoutMaterializingThem()
    {
        string game = Directory.CreateTempSubdirectory("tipcl-region-space-").FullName;
        try
        {
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            string region = Directory.CreateDirectory(Path.Combine(world, "region")).FullName;
            byte[] bytes = new byte[16 * 4096];
            File.WriteAllBytes(Path.Combine(region, "r.0.0.mca"), bytes);
            var store = new SnapshotStore(game, "World", world);
            var prior = store.TakeSnapshot(world, "first", null);
            string raw = store.ObjectPath(prior.Files["region/r.0.0.mca"].Sha);
            Assert.False(File.Exists(raw));
            Assert.True(File.Exists(raw + ".parts"));
            Assert.Equal(0, store.EstimateCopyBytes(world, prior));
            string piece = System.Linq.Enumerable.First(Directory.EnumerateFiles(store.ObjectsDir, "*.blk", SearchOption.AllDirectories));
            File.Delete(piece);
            Assert.Equal((long)bytes.Length, store.EstimateCopyBytes(world, prior));
        }
        finally { Directory.Delete(game, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DiskPreflightCountsFilesWhichTheSnapshotCannotReuse(bool oldManifest)
    {
        string game = Directory.CreateTempSubdirectory("tipcl-rollback-estimate-").FullName;
        try
        {
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            string level = Path.Combine(world, "level.dat");
            byte[] a = { 10, 0, 0, 1, 0, 1, 110, 1, 0 };
            byte[] b = { 10, 0, 0, 1, 0, 1, 110, 2, 0 };
            var second = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.WriteAllBytes(level, a);
            File.SetLastWriteTimeUtc(level, second.AddMilliseconds(100));
            var store = new SnapshotStore(game, "World", world);
            var first = store.TakeSnapshot(world, "first", null);
            Assert.Equal(0, store.EstimateCopyBytes(world, first));
            File.WriteAllBytes(level, b);
            File.SetLastWriteTimeUtc(level, second.AddMilliseconds(800));
            if (oldManifest) first.Files["level.dat"].MTimeTicks = 0;
            Assert.Equal((long)b.Length, store.EstimateCopyBytes(world, first));
            var captured = store.TakeSnapshot(world, "second", first);
            Assert.Equal(b, File.ReadAllBytes(store.ResolveObjectPath(captured.Files["level.dat"].Sha)));
        }
        finally { Directory.Delete(game, true); }
    }
}
