using System;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests;
public class MissingCopyOwnerTests
{
    [Fact]
    public void LostRegistryCannotGiveDuplicateWorldHistoryToTheFirstClickedFolder()
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-ambiguous-copy-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            string original = Directory.CreateDirectory(Path.Combine(game, "saves", "Original")).FullName;
            File.WriteAllBytes(Path.Combine(original, "level.dat"), new byte[] { 10, 0, 0, 0 });
            string first = SaveManager.SnapshotNow(game, "Original");
            string id = WorldId.TryRead(original)!;
            string copy = Directory.CreateDirectory(Path.Combine(game, "saves", "Copy")).FullName;
            File.Copy(Path.Combine(original, "level.dat"), Path.Combine(copy, "level.dat"));
            Assert.True(WorldId.Write(copy, id));
            string registry = WorldId.RegistryPath;
            File.Move(registry, registry + ".backup");


            Assert.Throws<IOException>(() => SaveManager.SnapshotNow(game, "Copy"));
            Assert.Equal(id, WorldId.TryRead(copy));
            Assert.Equal(id, WorldId.TryRead(original));
            Assert.Equal(new[] { first }, RollbackService.StoreFor(game, "Original").ListManifests().Select(m => m.Id));

            File.Move(registry + ".backup", registry);
            string next = SaveManager.SnapshotNow(game, "Copy");
            Assert.NotEqual(id, WorldId.TryRead(copy));
            Assert.Equal(new[] { next }, RollbackService.StoreFor(game, "Copy").ListManifests().Select(m => m.Id));
            Assert.Equal(new[] { first }, RollbackService.StoreFor(game, "Original").ListManifests().Select(m => m.Id));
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
