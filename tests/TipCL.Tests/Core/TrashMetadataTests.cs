using System;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class TrashMetadataTests
{
    [Fact]
    public void ReservedTrashMetadataSurvivesAnotherWorldWithTheSameName()
    {
        if (!OperatingSystem.IsLinux()) return;
        WithTrash((home, info, files) =>
        {
            string prior = Path.Combine(info, "World.trashinfo");
            File.WriteAllText(prior, "prior metadata");
            string source = Directory.CreateDirectory(Path.Combine(home, "my games", "World")).FullName;
            File.WriteAllText(Path.Combine(source, "level.dat"), "new world");
            Assert.True(SaveManager.MoveToTrash(source));
            Assert.Equal("prior metadata", File.ReadAllText(prior));
            string moved = Assert.Single(Directory.GetDirectories(files));
            Assert.Equal("new world", File.ReadAllText(Path.Combine(moved, "level.dat")));
            string metadata = File.ReadAllText(Path.Combine(info, Path.GetFileName(moved) + ".trashinfo"));
            Assert.Contains("Path=" + string.Join("/", source.Split('/').Select(Uri.EscapeDataString)) + "\n", metadata);
        });
    }

    [Fact]
    public void FailedTrashMoveDoesNotLeaveARestorationRecord()
    {
        if (!OperatingSystem.IsLinux()) return;
        WithTrash((home, info, files) =>
        {
            Assert.False(SaveManager.MoveToTrash(Path.Combine(home, "no-longer-present")));
            Assert.Empty(Directory.GetFiles(info));
            Assert.Empty(Directory.GetFileSystemEntries(files));
        });
    }

    private static void WithTrash(Action<string, string, string> check)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        string? previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        try
        {
            string data = Path.Combine(home, "data");
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", data);
            string info = Directory.CreateDirectory(Path.Combine(data, "Trash", "info")).FullName;
            string files = Directory.CreateDirectory(Path.Combine(data, "Trash", "files")).FullName;
            check(home, info, files);
        }
        finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous); Directory.Delete(home, true); }
    }
}
