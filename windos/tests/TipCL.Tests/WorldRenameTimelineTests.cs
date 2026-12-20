using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldRenameTimelineTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedHistoryMigrationKeepsOriginalNameAndAllowsRetry(bool blockIdentity)
    {
        using var home = new TestHome();
        string src = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "Original")).FullName;
        string dst = Path.Combine(home.Dir, "saves", "Renamed");
        File.WriteAllText(Path.Combine(src, "level.dat"), "world contents");
        string timelines = Directory.CreateDirectory(Path.Combine(home.Dir, "backups", "timemachine")).FullName;
        string legacy = Directory.CreateDirectory(Path.Combine(timelines, "Original", "sessions")).FullName;
        File.WriteAllText(Path.Combine(legacy, "session.json"), "saved history");
        string id = Guid.NewGuid().ToString("D");
        string blocked;
        if (blockIdentity) blocked = Path.Combine(src, "tipcl");
        else
        {
            Assert.True(WorldId.Write(src, id));
            blocked = Path.Combine(timelines, id);
        }
        File.WriteAllText(blocked, "existing item");

        Assert.Throws<IOException>(() => SaveManager.Rename(home.Dir, "Original", "Renamed"));
        Assert.True(Directory.Exists(src));
        Assert.False(Directory.Exists(dst));
        Assert.Equal("existing item", File.ReadAllText(blocked));
        Assert.Equal("saved history", File.ReadAllText(Path.Combine(legacy, "session.json")));

        File.Delete(blocked);
        Assert.Equal(dst, SaveManager.Rename(home.Dir, "Original", "Renamed"));
        string restoredId = WorldId.TryRead(dst)!;
        Assert.True(Guid.TryParse(restoredId, out _));
        if (!blockIdentity) Assert.Equal(id, restoredId);
        Assert.Equal("saved history", File.ReadAllText(Path.Combine(timelines, restoredId, "sessions", "session.json")));
        Assert.Equal("world contents", File.ReadAllText(Path.Combine(dst, "level.dat")));
    }
}
