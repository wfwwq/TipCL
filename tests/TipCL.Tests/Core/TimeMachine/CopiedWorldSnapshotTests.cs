using System;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public class CopiedWorldSnapshotTests
{
    [Fact]
    public void SnapshotCannotUseTheOriginalTimelineWhenTheCopyCannotPublishItsOwnId()
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-copy-snapshot-").FullName;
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
            var owner = RollbackService.StoreFor(game, "Original");

            string copy = Directory.CreateDirectory(Path.Combine(game, "saves", "Copy")).FullName;
            File.Copy(Path.Combine(original, "level.dat"), Path.Combine(copy, "level.dat"));
            string identity = WorldId.FilePath(copy);
            // The valid legacy ID is readable, but a directory obstructs publication of its replacement.
            Directory.CreateDirectory(identity);
            File.WriteAllText(identity + ".tmp", id);
            Assert.Equal(id, WorldId.TryRead(copy));

            var failure = Record.Exception(() => SaveManager.SnapshotNow(game, "Copy"));
            Assert.Equal(new[] { first }, owner.ListManifests().Select(m => m.Id));
            Assert.IsType<IOException>(failure);
            Assert.False(File.Exists(WorldId.ConflictPath(copy)));
            Assert.Equal(id, WorldId.TryRead(copy));

            Directory.Delete(identity);
            string second = SaveManager.SnapshotNow(game, "Copy");
            Assert.NotEqual(id, WorldId.TryRead(copy));
            Assert.Equal(id, WorldId.TryRead(original));
            Assert.Equal(new[] { first }, owner.ListManifests().Select(m => m.Id));
            Assert.Equal(new[] { second }, RollbackService.StoreFor(game, "Copy").ListManifests().Select(m => m.Id));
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
