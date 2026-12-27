using System;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using Xunit;

namespace TipCL.Tests;

public class SnapshotPublicationTests
{
    [Fact]
    public void ManualSnapshotCannotPublishManifestForAnObjectThatCouldNotBeStored()
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-object-publication-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            string level = Path.Combine(world, "level.dat");
            byte[] before = { 10, 0, 0, 0 }, after = { 10, 0, 0, 1 };
            File.WriteAllBytes(level, before);
            string first = SaveManager.SnapshotNow(game, "World");
            var store = RollbackService.StoreFor(game, "World");
            File.WriteAllBytes(level, after);
            string target = store.ObjectPath(SnapshotStore.Sha256File(level));
            Directory.CreateDirectory(target);

            var failure = Record.Exception(() => SaveManager.SnapshotNow(game, "World"));
            Assert.True(failure is IOException || failure is UnauthorizedAccessException);
            Assert.Equal(new[] { first }, store.ListManifests().Select(m => m.Id));
            Assert.Equal(before, File.ReadAllBytes(store.ResolveObjectPath(store.LoadManifest(first)!.Files["level.dat"].Sha)));
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(target)!, "*.tmp*"));
            Assert.Equal(after, File.ReadAllBytes(level));

            Directory.Delete(target);
            string retry = SaveManager.SnapshotNow(game, "World");
            Assert.Equal(after, File.ReadAllBytes(store.ResolveObjectPath(store.LoadManifest(retry)!.Files["level.dat"].Sha)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", previousHome);
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(game, true);
        }
    }
}
