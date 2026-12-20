using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldDatapackDestinationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleWorldSelectionDoesNotRecreateTheRenamedFolder(bool isolated)
    {
        using var home = new TestHome();
        var instance = new Instance("datapack-test") { path = home.Dir };
        const string version = "test-version";
        string source = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir, "datapacks")).FullName, "trees.zip");
        File.WriteAllText(source, "current pack");
        string game = home.Dir;
        if (isolated)
        {
            game = Directory.CreateDirectory(Path.Combine(home.Dir, "versions", version)).FullName;
            File.WriteAllText(Path.Combine(game, version + ".json"), "{\"id\":\"test-version\"}");
            VersionSettings.Save(instance, version, PyDict.Of("isolation", "all"));
        }
        string old = Directory.CreateDirectory(Path.Combine(game, "saves", "OldName")).FullName;
        File.WriteAllText(Path.Combine(old, "level.dat"), "world metadata");
        string renamed = Path.Combine(game, "saves", "NewName");
        Directory.Move(old, renamed);
        string selectedVersion = isolated ? version : "";
        Assert.Throws<SaveError>(() => Saves.InstallDatapackIntoSave(instance, "trees.zip", "OldName", selectedVersion));
        Assert.False(Directory.Exists(old));
        Assert.Equal("world metadata", File.ReadAllText(Path.Combine(renamed, "level.dat")));

        string dest = Saves.InstallDatapackIntoSave(instance, "trees.zip", "NewName", selectedVersion);
        Assert.Equal(Path.Combine(renamed, "datapacks", "trees.zip"), dest);
        Assert.Equal("current pack", File.ReadAllText(dest));
        File.WriteAllText(source, "updated pack");
        Assert.Equal(dest, Saves.InstallDatapackIntoSave(instance, "trees.zip", "NewName", selectedVersion));
        Assert.Equal("updated pack", File.ReadAllText(dest));
    }
}
