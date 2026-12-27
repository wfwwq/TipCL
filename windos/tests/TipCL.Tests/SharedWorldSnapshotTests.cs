using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests;

public class SharedWorldSnapshotTests
{
    [Fact]
    public void CapturingThroughModsOnlySharedSavesKeepsOriginalWorldIdentityAndHistory()
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string root = Directory.CreateTempSubdirectory("tipcl-shared-world-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", root);
            Utils.SetRoot(root);
            Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            var game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            var instance = new Instance("world-link") { path = game };
            var version = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), "loader")).FullName;
            Utils.WriteJson(Path.Combine(version, "loader.json"), PyDict.Of("id", "loader"));
            string original = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            File.WriteAllBytes(Path.Combine(original, "level.dat"), new byte[] { 10, 0, 0, 0 });
            VersionSettings.SetIsolation(instance, "loader", "mods");
            string linked = Path.Combine(version, "saves");
            // The WPF host creates a junction on Windows; give the Linux managed runner an OS symlink.
            if (!OperatingSystem.IsWindows() && !SingleRoot.IsLink(linked))
                Directory.CreateSymbolicLink(linked, Path.Combine(game, "saves"));
            Assert.True(SingleRoot.IsLink(linked));

            string first = SaveManager.SnapshotNow(game, "World");
            string id = WorldId.TryRead(original)!;
            string second = SaveManager.SnapshotNow(version, "World");
            Assert.Equal(id, WorldId.TryRead(original));
            Assert.False(File.Exists(WorldId.ConflictPath(original)));
            Assert.Contains(first, RollbackService.StoreFor(game, "World").ListManifests().Select(m => m.Id));
            Assert.Contains(second, RollbackService.StoreFor(version, "World").ListManifests().Select(m => m.Id));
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
