using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests.Core;

public class RenameLegacyCopyTests
{
    [Fact]
    public void RenameMovesLegacyHistoryOnlyToTheVerifiedOwner()
    {
        string previous = Utils.ROOT;
        string? previousHome = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-rename-legacy-owner-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            string original = Directory.CreateDirectory(Path.Combine(game, "saves", "Original")).FullName;
            string copy = Directory.CreateDirectory(Path.Combine(game, "saves", "Copy")).FullName;
            string owner = WorldId.Ensure(original);
            Assert.True(WorldId.Write(copy, owner));
            const string originalSession = "{\"id\":\"original\",\"world\":\"Original\",\"files\":{}}";
            const string copiedSession = "{\"id\":\"copied\",\"world\":\"Copy\",\"files\":{}}";
            string timelines = Path.Combine(game, "backups", "timemachine");
            string own = Directory.CreateDirectory(Path.Combine(timelines, owner, "sessions")).FullName;
            File.WriteAllText(Path.Combine(own, "original.json"), originalSession);
            string legacy = Directory.CreateDirectory(Path.Combine(timelines, "Copy", "sessions")).FullName;
            File.WriteAllText(Path.Combine(legacy, "copied.json"), copiedSession);

            string renamed = SaveManager.Rename(game, "Copy", "Renamed");
            Assert.False(File.Exists(Path.Combine(own, "copied.json")));
            Assert.Equal(originalSession, File.ReadAllText(Path.Combine(own, "original.json")));
            string? id = WorldId.TryRead(renamed);
            Assert.NotNull(id);
            Assert.NotEqual(owner, id);
            Assert.Equal(owner, WorldId.TryRead(original));
            Assert.Equal(copiedSession, File.ReadAllText(Path.Combine(timelines, id!, "sessions", "copied.json")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", previousHome);
            Utils.SetRoot(previous);
            Directory.Delete(game, true);
        }
    }
}
