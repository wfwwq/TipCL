using System;
using System.IO;
using System.IO.Compression;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldRestoreSafetyBackupTests
{
    private static string PutWorld(string root, string name, string data)
    {
        string world = Directory.CreateDirectory(Path.Combine(root, "saves", name)).FullName;
        File.WriteAllText(Path.Combine(world, "level.dat"), data);
        return world;
    }

    [Fact]
    public void OverwriteBacksUpTheActualDestinationOnceAndReturnsItsRestorableArchive()
    {
        using var home = new TestHome();
        var inst = new Instance("restore-test") { path = home.Dir };
        PutWorld(home.Dir, "Source", "old snapshot");
        string current = PutWorld(home.Dir, "Current", "latest progress");
        string sourceZip = (string)Saves.BackupSave(inst, "Source")["name"];
        var result = Saves.RestoreBackup(inst, sourceZip, target_name: "Current", overwrite: true);
        Assert.Equal("old snapshot", File.ReadAllText(Path.Combine(current, "level.dat")));
        string dir = Saves.BackupsDir(inst);
        Assert.Equal(2, Directory.GetFiles(dir, "*.zip").Length);
        string safety = Assert.IsType<string>(result.Get("safety_backup"));
        string path = Assert.IsType<string>(result.Get("safety_backup_path"));
        Assert.StartsWith("Current-", safety);
        Assert.Equal(Path.Combine(dir, safety), path);
        using (var zip = ZipFile.OpenRead(path))
        using (var reader = new StreamReader(Assert.Single(zip.Entries).Open()))
            Assert.Equal("latest progress", reader.ReadToEnd());
        var recovered = Saves.RestoreBackup(inst, safety, target_name: "Recovered");
        Assert.Equal("latest progress", File.ReadAllText(Path.Combine((string)recovered["path"], "level.dat")));
        Assert.Equal(2, Directory.GetFiles(dir, "*.zip").Length);
    }

    [Fact]
    public void UnavailableSafetyBackupLeavesTheCurrentWorldAndSnapshotUntouchedForRetry()
    {
        using var home = new TestHome();
        var inst = new Instance("restore-test") { path = home.Dir };
        PutWorld(home.Dir, "Source", "snapshot");
        string existing = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "Current")).FullName;
        Directory.CreateDirectory(Path.Combine(existing, "region"));
        string sourceZip = (string)Saves.BackupSave(inst, "Source")["name"];
        string dir = Saves.BackupsDir(inst);
        byte[] input = File.ReadAllBytes(Path.Combine(dir, sourceZip));
        // The empty world cannot be backed up into an archive that TipCL can restore.
        Assert.Throws<SaveError>(() => Saves.RestoreBackup(inst, sourceZip, target_name: "Current", overwrite: true));
        Assert.True(Directory.Exists(Path.Combine(existing, "region")));
        Assert.False(File.Exists(Path.Combine(existing, "level.dat")));
        Assert.Equal(input, File.ReadAllBytes(Path.Combine(dir, sourceZip)));
        Assert.Single(Directory.GetFiles(dir));
        File.WriteAllText(Path.Combine(existing, "region", "current.bin"), "current");
        Saves.RestoreBackup(inst, sourceZip, target_name: "Current", overwrite: true);
        Assert.Equal("snapshot", File.ReadAllText(Path.Combine(existing, "level.dat")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FreshDestinationDoesNotCreateARedundantSafetyBackup(bool overwrite)
    {
        using var home = new TestHome();
        var inst = new Instance("restore-test") { path = home.Dir };
        PutWorld(home.Dir, "Source", "snapshot");
        string name = (string)Saves.BackupSave(inst, "Source")["name"];
        var copy = Saves.RestoreBackup(inst, name, target_name: overwrite ? "New" : "Source", overwrite: overwrite);
        Assert.Equal("snapshot", File.ReadAllText(Path.Combine((string)copy["path"], "level.dat")));
        Assert.Equal("", Py.S(copy.Get("safety_backup")));
        Assert.Single(Directory.GetFiles(Saves.BackupsDir(inst), "*.zip"));
    }
}
