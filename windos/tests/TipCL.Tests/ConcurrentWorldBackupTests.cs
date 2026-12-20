using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ConcurrentWorldBackupTests
{
    [Fact]
    public async Task OverlappingBackupsKeepBothCompleteSnapshots()
    {
        using var home = new TestHome();
        var instance = new Instance("backup-test") { path = home.Dir };
        string world = Directory.CreateDirectory(Path.Combine(home.Dir, "saves", "World")).FullName;
        string level = Path.Combine(world, "level.dat");
        File.WriteAllText(level, "first snapshot");
        using var ready = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        Task<PyDict> first = Task.Run(() => Saves.BackupSave(instance, "World", on_progress: (_, _, _) =>
        {
            ready.Set();
            if (!finish.Wait(TimeSpan.FromSeconds(20))) throw new TimeoutException("Second backup did not finish");
        }));
        PyDict second, original;
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(20)));
            File.WriteAllText(level, "second snapshot");
            second = Saves.BackupSave(instance, "World");
        }
        finally { finish.Set(); original = await first; }
        Assert.NotEqual(original["path"], second["path"]);
        Assert.Equal("first snapshot", Read((string)original["path"]));
        Assert.Equal("second snapshot", Read((string)second["path"]));
        Assert.Empty(Directory.GetFiles(Saves.BackupsDir(instance), "*.part"));
    }

    private static string Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry("World/level.dat")!.Open());
        return reader.ReadToEnd();
    }
}
