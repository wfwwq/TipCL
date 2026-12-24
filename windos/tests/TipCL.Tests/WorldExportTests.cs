using System;
using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldExportTests
{
    [Fact]
    public void CancelledExportLeavesThePreviousArchiveUntouchedAndCanBeRetried()
    {
        using var home = new TestHome();
        var instance = new Instance("export-test") { path = home.Dir };
        string world = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "World")).FullName;
        string level = Path.Combine(world, "level.dat");
        string exports = Directory.CreateDirectory(Path.Combine(home.Dir, "exports")).FullName;
        string output = Path.Combine(exports, "copy.zip");

        File.WriteAllText(level, "first");
        Assert.Equal(output, Saves.ExportSave(instance, "World", output));
        byte[] first = File.ReadAllBytes(output);
        File.WriteAllText(level, "second");

        Assert.Throws<OperationCanceledException>(() => Saves.ExportSave(instance, "World", output,
            on_progress: (_, _, _) => throw new OperationCanceledException()));
        Assert.Equal(first, File.ReadAllBytes(output));
        Assert.Equal(new[] { output }, Directory.GetFiles(exports));

        Assert.Equal(output, Saves.ExportSave(instance, "World", output));
        using var archive = ZipFile.OpenRead(output);
        using var reader = new StreamReader(Assert.Single(archive.Entries).Open());
        Assert.Equal("second", reader.ReadToEnd());
    }

    [Fact]
    public void CannotExportAnArchiveIntoTheWorldBeingArchived()
    {
        using var home = new TestHome();
        var instance = new Instance("export-test") { path = home.Dir };
        string world = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "World")).FullName;
        File.WriteAllText(Path.Combine(world, "level.dat"), "level");
        string output = Path.Combine(world, "inside.zip");
        Assert.Throws<SaveError>(() => Saves.ExportSave(instance, "World", output));
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveArchiveClampsFileTimeBeyondZipRange(bool backup)
    {
        using var home = new TestHome();
        var instance = new Instance("dated-map") { path = home.Dir };
        string world = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "World")).FullName;
        string level = Path.Combine(world, "level.dat");
        File.WriteAllText(level, "preserved content");
        File.SetLastWriteTime(level, new DateTime(2110, 2, 3, 12, 0, 0));
        Assert.True(File.GetLastWriteTime(level).Year > 2107);
        string zip = backup ? (string)Saves.BackupSave(instance, "World")["path"]
            : Saves.ExportSave(instance, "World", Path.Combine(home.Dir, "world.zip"));
        using var archive = ZipFile.OpenRead(zip);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(2107, entry.LastWriteTime.Year);
        using var reader = new StreamReader(entry.Open());
        Assert.Equal("preserved content", reader.ReadToEnd());
        Assert.Equal(2110, File.GetLastWriteTime(level).Year);
    }

    [Theory]
    [InlineData("Moon-20251231-120000.tm-rollback.zip")]
    [InlineData("Moon-20251231-120000-1.tm-rollback.zip")]
    [InlineData("Moon-20251231-120000-1.zip")]
    public void PortableBackupIsListedAndRestoredUnderItsOriginalWorldName(string name)
    {
        using var home = new TestHome();
        var instance = new Instance("portable-backup") { path = home.Dir };
        string backups = Directory.CreateDirectory(Saves.BackupsDir(instance)).FullName;
        using (var archive = ZipFile.Open(Path.Combine(backups, name), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("Moon/level.dat").Open()))
            writer.Write("world snapshot");
        Assert.Single(Saves.ListBackups(instance, "Moon"));
        var restored = Saves.RestoreBackup(instance, name);
        Assert.Equal("Moon", (string)restored["name"]);
        Assert.Equal("world snapshot", File.ReadAllText(Path.Combine(home.Dir, "saves", "Moon", "level.dat")));
    }
}
