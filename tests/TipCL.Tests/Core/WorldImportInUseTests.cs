using System;
using System.IO;
using System.IO.Compression;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Sync;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class WorldImportInUseTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportWaitsForExistingWorldToCloseBeforeChangingAnyDestination(bool multiple)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("world-import") { path = home };
            string saves = Path.Combine(home, "saves");
            string existing = Directory.CreateDirectory(Path.Combine(saves, "Current")).FullName;
            string level = Path.Combine(existing, "level.dat");
            File.WriteAllText(level, "existing world");
            string other = Path.Combine(saves, "Other");
            string archive = Path.Combine(home, "Current.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                if (multiple)
                {
                    using var neighbor = new StreamWriter(zip.CreateEntry("Other/level.dat").Open());
                    neighbor.Write("separate world");
                }
                using var data = new StreamWriter(zip.CreateEntry(multiple ? "Current/level.dat" : "level.dat").Open());
                data.Write("replacement");
            }
            var selection = PyDict.Of("path", archive);
            using (new FileStream(Path.Combine(existing, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(WorldSessionLock.IsLocked(existing));
                Assert.ThrowsAny<IOException>(() => Worlds.InstallWorld(null!, selection, instance));
                Assert.Equal("existing world", File.ReadAllText(level));
                Assert.False(Directory.Exists(other));
                Assert.Empty(Directory.GetDirectories(saves, "*.bak-*"));
            }
            Worlds.InstallWorld(null!, selection, instance);
            Assert.Equal("replacement", File.ReadAllText(level));
            if (multiple) Assert.Equal("separate world", File.ReadAllText(Path.Combine(other, "level.dat")));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void SingleFileImportAlsoLeavesTheOpenWorldAlone()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("world-import") { path = home };
            string world = Directory.CreateDirectory(Path.Combine(home, "saves", "Current")).FullName;
            string source = Path.Combine(home, "Current.dat");
            File.WriteAllText(source, "new data");
            string existing = Path.Combine(world, "Current.dat");
            File.WriteAllText(existing, "original");
            var selection = PyDict.Of("path", source);
            using (new FileStream(Path.Combine(world, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(WorldSessionLock.IsLocked(world));
                Assert.ThrowsAny<IOException>(() => Worlds.InstallWorld(null!, selection, instance));
                Assert.Equal("original", File.ReadAllText(existing));
            }
            Worlds.InstallWorld(null!, selection, instance);
            Assert.Equal("new data", File.ReadAllText(existing));
        }
        finally { Directory.Delete(home, true); }
    }
}
