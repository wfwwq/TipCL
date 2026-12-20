using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldRestoreLayoutTests
{
    private static void Add(ZipArchive zip, string name, string data)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(data);
    }

    [Fact]
    public void FinderArchiveRestoresTheActualWorldNotTheWrapper()
    {
        using var home = new TestHome();
        var inst = new Instance("restore") { path = home.Dir };
        string backups = Directory.CreateDirectory(Saves.BackupsDir(inst)).FullName;
        using (var zip = ZipFile.Open(Path.Combine(backups, "Finder.zip"), ZipArchiveMode.Create))
        {
            Add(zip, "Collection/Meadow/level.dat", "world data");
            Add(zip, "Collection/Meadow/region/sample.mca", "region data");
            Add(zip, "__MACOSX/Collection/Meadow/._level.dat", "Finder metadata");
            Add(zip, ".DS_Store", "Finder index");
        }
        string path = (string)Saves.RestoreBackup(inst, "Finder.zip", target_name: "Restored")["path"];
        Assert.Equal("world data", File.ReadAllText(Path.Combine(path, "level.dat")));
        Assert.Equal("region data", File.ReadAllText(Path.Combine(path, "region", "sample.mca")));
        Assert.False(Directory.Exists(Path.Combine(path, "__MACOSX")));
    }

    [Fact]
    public void AmbiguousArchiveCannotReplaceAnExistingWorld()
    {
        using var home = new TestHome();
        var inst = new Instance("restore") { path = home.Dir };
        string backups = Directory.CreateDirectory(Saves.BackupsDir(inst)).FullName;
        string world = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "Current")).FullName;
        File.WriteAllText(Path.Combine(world, "level.dat"), "original");
        using (var zip = ZipFile.Open(Path.Combine(backups, "Both.zip"), ZipArchiveMode.Create))
        {
            Add(zip, "One/level.dat", "one");
            Add(zip, "Two/level.dat", "two");
        }
        Assert.Throws<SaveError>(() => Saves.RestoreBackup(inst, "Both.zip", target_name: "Current", overwrite: true));
        Assert.Equal("original", File.ReadAllText(Path.Combine(world, "level.dat")));
        Assert.Single(Directory.GetDirectories(Path.Combine(home.Dir, "saves")));
    }

    [Fact]
    public void LevelLessSingleFolderBackupStillRestores()
    {
        using var home = new TestHome();
        var inst = new Instance("restore") { path = home.Dir };
        string backups = Directory.CreateDirectory(Saves.BackupsDir(inst)).FullName;
        using (var zip = ZipFile.Open(Path.Combine(backups, "Legacy.zip"), ZipArchiveMode.Create))
            Add(zip, "World/db/sample.ldb", "legacy data");
        string path = (string)Saves.RestoreBackup(inst, "Legacy.zip", target_name: "Legacy")["path"];
        Assert.Equal("legacy data", File.ReadAllText(Path.Combine(path, "db", "sample.ldb")));
    }
}
