using System;
using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Companion;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldMutationResultTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACopyOrZipImportAssignsAnIdentityEvenWhenTheSourceHasNone(bool zip)
    {
        using var home = new TestHome();
        string original = Directory.CreateDirectory(Path.Combine(home.Dir, "Original")).FullName;
        File.WriteAllText(Path.Combine(original, "level.dat"), "synthetic level");
        string saves = Path.Combine(home.Dir, "saves");
        string archive = Path.Combine(home.Dir, "Original.zip");
        if (zip) ZipFile.CreateFromDirectory(original, archive);
        string first = zip ? SaveManager.Import(archive, saves) : SaveManager.Copy(original, saves);
        string second = zip ? SaveManager.Import(archive, saves) : SaveManager.Copy(original, saves);
        Assert.True(Guid.TryParse(WorldId.TryRead(first), out var firstId));
        Assert.True(Guid.TryParse(WorldId.TryRead(second), out var secondId));
        Assert.NotEqual(firstId, secondId);
        Assert.Null(WorldId.TryRead(original));
        Assert.Equal("synthetic level", File.ReadAllText(Path.Combine(first, "level.dat")));
    }

    [Fact]
    public void ARequestedDisplayNameIsPartOfTheCopyNotABestEffortAfterward()
    {
        using var home = new TestHome();
        string src = Directory.CreateDirectory(Path.Combine(home.Dir, "Original")).FullName;
        string saves = Directory.CreateDirectory(Path.Combine(home.Dir, "saves")).FullName;
        File.WriteAllBytes(Path.Combine(src, "level.dat"), NbtIo.WriteGzip(new NbtCompound()));
        Assert.Throws<InvalidDataException>(() => SaveManager.Copy(src, saves, "Clone", "Named Clone"));
        Assert.Empty(Directory.GetFileSystemEntries(saves));

        var root = new NbtCompound();
        root.Set("Data", new NbtCompound());
        File.WriteAllBytes(Path.Combine(src, "level.dat"), NbtIo.WriteGzip(root));
        string copy = SaveManager.Copy(src, saves, "Clone", "Named Clone");
        var copied = (NbtCompound)NbtIo.ReadGzip(File.ReadAllBytes(Path.Combine(copy, "level.dat")));
        Assert.Equal("Named Clone", copied.GetCompound("Data")!.GetString("LevelName"));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaseOnlyRenameKeepsTheVisibleSourceAndAnyDistinctTarget(bool targetIsFile)
    {
        using var home = new TestHome();
        string saves = Directory.CreateDirectory(Path.Combine(home.Dir, "saves")).FullName;
        string source = Directory.CreateDirectory(Path.Combine(saves, "WorldA")).FullName;
        string target = Path.Combine(saves, "worlda");
        File.WriteAllText(Path.Combine(source, "level.dat"), "original");
        if (!Directory.Exists(target))
        {
            if (targetIsFile) File.WriteAllText(target, "other");
            else File.WriteAllText(Path.Combine(Directory.CreateDirectory(target).FullName, "level.dat"), "other");
            Assert.Throws<IOException>(() => SaveManager.Rename(home.Dir, "WorldA", "worlda"));
            Assert.Equal("original", File.ReadAllText(Path.Combine(source, "level.dat")));
            Assert.Equal("other", File.ReadAllText(targetIsFile ? target : Path.Combine(target, "level.dat")));
            Assert.False(Directory.Exists(Path.Combine(source, "tipcl")));
            if (targetIsFile) File.Delete(target); else Directory.Delete(target, recursive: true);
        }
        Assert.Equal(target, SaveManager.Rename(home.Dir, "WorldA", "worlda"));
        Assert.Equal(target, Assert.Single(Directory.GetDirectories(saves)));
        Assert.Equal("original", File.ReadAllText(Path.Combine(target, "level.dat")));
    }

    [Fact]
    public void FailedDisplayNameChangeRestoresTheOriginalFolderAndCanBeRetried()
    {
        using var home = new TestHome();
        string saves = Directory.CreateDirectory(Path.Combine(home.Dir, "saves")).FullName;
        string src = Directory.CreateDirectory(Path.Combine(saves, "Original")).FullName;
        string dst = Path.Combine(saves, "Renamed");
        byte[] broken = NbtIo.WriteGzip(new NbtCompound());
        File.WriteAllBytes(Path.Combine(src, "level.dat"), broken);
        Assert.Throws<InvalidDataException>(() => SaveManager.Rename(home.Dir, "Original", "Renamed", "Updated"));
        Assert.Equal(new[] { src }, Directory.GetDirectories(saves));
        Assert.Equal(broken, File.ReadAllBytes(Path.Combine(src, "level.dat")));

        var root = new NbtCompound();
        root.Set("Data", new NbtCompound());
        File.WriteAllBytes(Path.Combine(src, "level.dat"), NbtIo.WriteGzip(root));
        Assert.Equal(dst, SaveManager.Rename(home.Dir, "Original", "Renamed", "Updated"));
        var level = (NbtCompound)NbtIo.ReadGzip(File.ReadAllBytes(Path.Combine(dst, "level.dat")));
        Assert.Equal("Updated", level.GetCompound("Data")!.GetString("LevelName"));
    }
}
