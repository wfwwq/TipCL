using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Sync;
using Xunit;

namespace TipCL.Tests;

public sealed class ActiveWorldRestoreTests
{
    [Fact]
    public void RestoreAlongsideAnActiveWorldIsAllowedButOverwriteMustWait()
    {
        using var home = new TestHome();
        var instance = new Instance("restore-test") { path = home.Dir };
        string saves = Directory.CreateDirectory(Path.Combine(home.Dir, "saves")).FullName;
        string current = Directory.CreateDirectory(Path.Combine(saves, "Current")).FullName;
        string level = Path.Combine(current, "level.dat");
        File.WriteAllText(level, "active world");
        string backups = Directory.CreateDirectory(Saves.BackupsDir(instance)).FullName;
        using (var zip = ZipFile.Open(Path.Combine(backups, "Source.zip"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("World/level.dat").Open()))
            writer.Write("archive world");
        string session = Path.Combine(current, WorldSessionLock.LockFile);
        File.WriteAllText(session, "session");
        using (File.Open(session, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            Assert.True(WorldSessionLock.IsLocked(current));
            string other = (string)Saves.RestoreBackup(instance, "Source.zip", target_name: "Current")["path"];
            Assert.NotEqual(current, other);
            Assert.Equal("archive world", File.ReadAllText(Path.Combine(other, "level.dat")));
            Assert.Equal("active world", File.ReadAllText(level));
            var error = Record.Exception(() => Saves.RestoreBackup(instance, "Source.zip", target_name: "Current", overwrite: true));
            Assert.Equal("active world", File.ReadAllText(level));
            Assert.IsType<IOException>(error);
        }
        Saves.RestoreBackup(instance, "Source.zip", target_name: "Current", overwrite: true);
        Assert.Equal("archive world", File.ReadAllText(level));
    }
}
