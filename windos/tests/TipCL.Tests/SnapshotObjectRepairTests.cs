using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests;

public class SnapshotObjectRepairTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureRepairsDamagedObjectsBeforeReferencingThemAgain(bool launch)
    {
        string old = Utils.ROOT;
        string? home = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-snapshot-object-repair-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            byte[] real = { 10, 0, 0, 1, 0, 1, 65, 1, 0 };
            string level = Path.Combine(world, "level.dat");
            File.WriteAllBytes(level, real);
            string first = SaveManager.SnapshotNow(game, "World");
            var store = RollbackService.StoreFor(game, "World");
            string sha = store.LoadManifest(first)!.Files["level.dat"].Sha;
            string obj = store.ObjectPath(sha);
            byte[] damaged = (byte[])real.Clone();
            damaged[7] = 99;
            File.WriteAllBytes(obj, damaged);
            if (launch) Assert.Equal(1, RollbackService.BeginSession(new Instance("repair") { path = game }, game));
            else SaveManager.SnapshotNow(game, "World");
            Assert.Equal(real, File.ReadAllBytes(obj));
            Assert.Equal(sha, SnapshotStore.Sha256File(obj));
            Assert.Equal(real, File.ReadAllBytes(level));
            Assert.Equal(2, store.ListManifests().Count);
            Assert.All(store.ListManifests(), m => Assert.Equal(sha, m.Files["level.dat"].Sha));
            Assert.Empty(Directory.EnumerateFiles(store.ObjectsDir, "*.tmp-*", SearchOption.AllDirectories));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", home);
            Utils.SetRoot(old);
            Config.Reset();
            Directory.Delete(game, true);
        }
    }
}
