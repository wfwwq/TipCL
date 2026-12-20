using System;
using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Companion;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldRestoreIdentityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoreAsAnotherWorldDoesNotShareTheOriginalTimeline(bool markedSource)
    {
        using var home = new TestHome();
        var inst = new Instance("restore") { path = home.Dir };
        string world = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "Meadow")).FullName;
        File.WriteAllText(Path.Combine(world, "level.dat"), "snapshot");
        string originalId = Guid.NewGuid().ToString("D");
        if (markedSource) Assert.True(WorldId.Write(world, originalId));
        string name = (string)Saves.BackupSave(inst, "Meadow")["name"];
        string first = (string)Saves.RestoreBackup(inst, name)["path"];
        string second = (string)Saves.RestoreBackup(inst, name)["path"];
        Assert.True(Guid.TryParse(WorldId.TryRead(first), out var firstId));
        Assert.True(Guid.TryParse(WorldId.TryRead(second), out var secondId));
        Assert.NotEqual(firstId, secondId);
        Assert.NotEqual(originalId, WorldId.TryRead(first));
        Assert.Equal(markedSource ? originalId : null, WorldId.TryRead(world));
        Assert.Equal("snapshot", File.ReadAllText(Path.Combine(first, "level.dat")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverwriteKeepsTheTargetsIdentityAndTimeMachinePreference(bool targetHasPreference)
    {
        using var home = new TestHome();
        var inst = new Instance("restore") { path = home.Dir };
        string saves = Directory.CreateDirectory(Path.Combine(home.Dir, "saves")).FullName;
        string source = Directory.CreateDirectory(Path.Combine(saves, "Source")).FullName;
        string current = Directory.CreateDirectory(Path.Combine(saves, "Current")).FullName;
        string sourceId = Guid.NewGuid().ToString("D");
        string currentId = Guid.NewGuid().ToString("D");
        Assert.True(WorldId.Write(source, sourceId));
        Assert.True(WorldId.Write(current, currentId));
        File.WriteAllText(Path.Combine(source, "level.dat"), "snapshot");
        File.WriteAllText(Path.Combine(current, "level.dat"), "current");
        File.WriteAllText(Path.Combine(source, "tipcl", "timemachine.json"), "{\"enabled\":true}");
        string pref = Path.Combine(current, "tipcl", "timemachine.json");
        if (targetHasPreference) File.WriteAllText(pref, "{\"enabled\":false}");

        string name = (string)Saves.BackupSave(inst, "Source")["name"];
        Saves.RestoreBackup(inst, name, target_name: "Current", overwrite: true);
        Assert.Equal("snapshot", File.ReadAllText(Path.Combine(current, "level.dat")));
        Assert.Equal(currentId, WorldId.TryRead(current));
        Assert.Equal(sourceId, WorldId.TryRead(source));
        Assert.Equal(targetHasPreference, File.Exists(pref));
        if (targetHasPreference) Assert.Equal("{\"enabled\":false}", File.ReadAllText(pref));
    }
}
