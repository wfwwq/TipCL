using System;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

[Collection(GlobalStateCollection.Name)]
public class RenamedCopyOwnerTests
{
    [Fact]
    public void RenamingADuplicateDoesNotGiveItTheOriginalWorldsHistory()
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-renamed-world-copy-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            Config.Reset();
            using var pack = ExtensionScope.Use(typeof(SnapshotStore).Assembly);
            var original = Directory.CreateDirectory(Path.Combine(game, "saves", "Original")).FullName;
            File.WriteAllBytes(Path.Combine(original, "level.dat"), new byte[] { 10, 0, 0, 0 });
            string first = SaveManager.SnapshotNow(game, "Original");
            string id = WorldId.TryRead(original)!;
            var copy = Directory.CreateDirectory(Path.Combine(game, "saves", "Copy")).FullName;
            File.Copy(Path.Combine(original, "level.dat"), Path.Combine(copy, "level.dat"));
            Assert.True(WorldId.Write(copy, id));

            string renamed = SaveManager.Rename(game, "Copy", "RenamedCopy");
            string second = SaveManager.SnapshotNow(game, "Original");
            string third = SaveManager.SnapshotNow(game, "RenamedCopy");

            Assert.Equal(id, WorldId.TryRead(original));
            Assert.NotEqual(id, WorldId.TryRead(renamed));
            var history = RollbackService.StoreFor(game, "Original").ListManifests().Select(m => m.Id).ToList();
            Assert.Equal(2, history.Count);
            Assert.Contains(first, history);
            Assert.Contains(second, history);
            Assert.Equal(new[] { third }, RollbackService.StoreFor(game, "RenamedCopy").ListManifests().Select(m => m.Id));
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
