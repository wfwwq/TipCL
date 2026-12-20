using System;
using System.IO;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class WorldDeleteResultTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedPermanentDeleteIsNotReportedAsSuccess(bool legacyEntry)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("delete-test") { path = root };
            string saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
            string world = Directory.CreateDirectory(Path.Combine(saves, "World")).FullName;
            void Delete()
            {
                if (legacyEntry) Saves.DeleteSave(instance, "World");
                else Assert.True(SaveManager.Delete(world, permanent: true));
            }
            if (OperatingSystem.IsWindows())
            {
                using var locked = new FileStream(Path.Combine(world, "level.dat"), FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
                Assert.Throws<IOException>(Delete);
                Assert.True(Directory.Exists(world));
            }
            else
            {
                var mode = File.GetUnixFileMode(saves);
                try
                {
                    File.SetUnixFileMode(saves, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                    // An elevated test process may still write here; no permission failure to test.
                    string probe = Path.Combine(saves, "permission-check");
                    try { File.WriteAllText(probe, ""); File.Delete(probe); return; }
                    catch (UnauthorizedAccessException) { }
                    Assert.Throws<IOException>(Delete);
                    Assert.True(Directory.Exists(world));
                }
                finally { File.SetUnixFileMode(saves, mode); }
            }
            Delete();
            Assert.False(Directory.Exists(world));
        }
        finally { Directory.Delete(root, true); }
    }
}
