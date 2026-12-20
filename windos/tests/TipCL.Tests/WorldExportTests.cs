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
}
