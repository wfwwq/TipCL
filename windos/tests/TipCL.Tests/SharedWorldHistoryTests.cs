using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests;

public class SharedWorldHistoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothViewsContinueOneTimelineWithoutMovingAnyExistingHistory(bool historicalVersionStore)
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string root = Directory.CreateTempSubdirectory("tipcl-shared-history-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", root);
            Utils.SetRoot(root);
            Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            var instance = new Instance("shared-history") { path = game };
            string version = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), "loader")).FullName;
            Utils.WriteJson(Path.Combine(version, "loader.json"), PyDict.Of("id", "loader"));
            var original = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            File.WriteAllBytes(Path.Combine(original, "level.dat"), new byte[] { 10, 0, 0, 0 });
            VersionSettings.SetIsolation(instance, "loader", "mods");
            string link = Path.Combine(version, "saves");
            if (!OperatingSystem.IsWindows() && !SingleRoot.IsLink(link))
                Directory.CreateSymbolicLink(link, Path.Combine(game, "saves"));
            Assert.True(SingleRoot.IsLink(link));

            string first = SaveManager.SnapshotNow(game, "World");
            string id = WorldId.TryRead(original)!;
            string canonical = Path.Combine(game, "backups", "timemachine", id);
            string old = Path.Combine(version, "backups", "timemachine", id);
            if (historicalVersionStore)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                Directory.Move(canonical, old);
            }
            string second = SaveManager.SnapshotNow(version, "World");
            foreach (string view in new[] { game, version })
            {
                var store = RollbackService.StoreFor(view, "World");
                Assert.Equal(historicalVersionStore ? old : canonical, store.Root);
                Assert.Contains(first, store.ListManifests().Select(m => m.Id));
                Assert.Contains(second, store.ListManifests().Select(m => m.Id));
                Assert.True(File.Exists(store.ResolveObjectPath(store.LoadManifest(first)!.Files["level.dat"].Sha)));
            }
            Assert.False(Directory.Exists(historicalVersionStore ? canonical : old));

            // Private saves, even with an identically named world, never adopt the shared store.
            string privateGame = Path.Combine(instance.VersionsDir(), "private");
            string own = Directory.CreateDirectory(Path.Combine(privateGame, "saves", "World")).FullName;
            File.Copy(Path.Combine(original, "level.dat"), Path.Combine(own, "level.dat"));
            string privateSnap = SaveManager.SnapshotNow(privateGame, "World");
            Assert.Equal(new[] { privateSnap }, RollbackService.StoreFor(privateGame, "World").ListManifests().Select(m => m.Id));

            // Pre-existing split state dictionaries can disagree. Keep both addressable at their old entries.
            Directory.CreateDirectory(historicalVersionStore ? canonical : old);
            Assert.Equal(canonical, RollbackService.StoreFor(game, "World").Root);
            Assert.Equal(old, RollbackService.StoreFor(version, "World").Root);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", previousHome);
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(root, true);
        }
    }
}
