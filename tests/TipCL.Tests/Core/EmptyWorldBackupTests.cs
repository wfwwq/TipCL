using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class EmptyWorldBackupTests
{
    [Fact]
    public void EmptyWorldCannotPublishAnUnrestorableArchiveAndRetryRoundTrips()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("backup-test") { path = home };
            string world = Directory.CreateDirectory(Path.Combine(home, "saves", "World")).FullName;
            string export = Path.Combine(home, "old.zip");
            File.WriteAllText(export, "previous export");

            Assert.Throws<SaveError>(() => Saves.BackupSave(instance, "World"));
            Assert.Empty(Directory.GetFiles(Saves.BackupsDir(instance)));
            Assert.Throws<SaveError>(() => Saves.ExportSave(instance, "World", export));
            Assert.Equal("previous export", File.ReadAllText(export));

            File.WriteAllText(Path.Combine(world, "level.dat"), "world data");
            var backup = Saves.BackupSave(instance, "World");
            var restored = Saves.RestoreBackup(instance, backup["name"], target_name: "Copy");
            Assert.Equal("world data", File.ReadAllText(Path.Combine((string)restored["path"], "level.dat")));
        }
        finally { Directory.Delete(home, true); }
    }
}
