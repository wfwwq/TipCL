using System.IO;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldLevelEditTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisplayNameEditDoesNotConsumeExistingRecoveryFiles(bool gzip)
    {
        using var home = new TestHome();
        string world = Directory.CreateDirectory(Path.Combine(home.Dir, "World")).FullName;
        string level = Path.Combine(world, "level.dat");
        var data = new NbtCompound().Set("LevelName", new NbtString("Old")).Set("Fixture", new NbtString("untouched"));
        var root = new NbtCompound().Set("Data", data);
        File.WriteAllBytes(level, gzip ? NbtIo.WriteGzip(root) : NbtIo.Write(root));
        // Files from a previous interrupted edit do not belong to this update.
        File.WriteAllText(level + ".tipcl-tmp", "previous temporary copy");
        File.WriteAllText(level + ".tipcl-bak", "previous backup");

        SaveManager.SetLevelName(world, "New");
        Assert.Equal("previous temporary copy", File.ReadAllText(level + ".tipcl-tmp"));
        Assert.Equal("previous backup", File.ReadAllText(level + ".tipcl-bak"));
        byte[] saved = File.ReadAllBytes(level);
        var output = (NbtCompound)(gzip ? NbtIo.ReadGzip(saved) : NbtIo.Read(saved));
        Assert.Equal("New", output.GetCompound("Data")!.GetString("LevelName"));
        Assert.Equal("untouched", output.GetCompound("Data")!.GetString("Fixture"));
        Assert.Empty(Directory.GetFiles(world, ".tipcl-level-*.tmp"));
    }
}
