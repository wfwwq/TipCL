using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests.Core;

public class LegacyStateTableMergeTests
{
    [Theory]
    [InlineData("minecraft:stone\nminecraft:water\n", false)]
    [InlineData("minecraft:stone\n", false)]
    [InlineData("minecraft:stone\nminecraft:dirt\nminecraft:water\n", true)]
    public void RenameChecksTheBlockIdsBeforePublishingLegacyChanges(string targetStates, bool compatible)
    {
        string old = Utils.ROOT;
        string? home = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string game = Directory.CreateTempSubdirectory("tipcl-states-merge-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", game);
            Utils.SetRoot(game);
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "World")).FullName;
            string id = WorldId.Ensure(world);
            string root = Path.Combine(game, "backups", "timemachine");
            string byId = Directory.CreateDirectory(Path.Combine(root, id)).FullName;
            string legacy = Directory.CreateDirectory(Path.Combine(root, "World")).FullName;
            const string oldStates = "minecraft:stone\nminecraft:dirt\n";
            File.WriteAllText(Path.Combine(legacy, "states.idx"), oldStates);
            File.WriteAllText(Path.Combine(byId, "states.idx"), targetStates);
            string changeDir = Directory.CreateDirectory(Path.Combine(legacy, "changes")).FullName;
            File.WriteAllText(Path.Combine(changeDir, "old.json"), "{\"natural\":[]}");
            string migrated = Path.Combine(byId, "changes", "old.json");
            string renamed = Path.Combine(game, "saves", "Renamed");
            if (compatible)
            {
                Assert.Equal(renamed, SaveManager.Rename(game, "World", "Renamed"));
                Assert.True(File.Exists(migrated));
            }
            else
            {
                Assert.Throws<IOException>(() => SaveManager.Rename(game, "World", "Renamed"));
                Assert.True(Directory.Exists(world));
                Assert.False(Directory.Exists(renamed));
                Assert.False(File.Exists(migrated));
                Assert.Equal(oldStates, File.ReadAllText(Path.Combine(legacy, "states.idx")));
            }
            Assert.Equal(targetStates, File.ReadAllText(Path.Combine(byId, "states.idx")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", home);
            Utils.SetRoot(old);
            Directory.Delete(game, true);
        }
    }
}
