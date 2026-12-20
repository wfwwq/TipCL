using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class AmbiguousWorldImportTests
{
    private static void Write(ZipArchive zip, string path, string value)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open());
        writer.Write(value);
    }

    [Fact]
    public void AnArchiveWithTwoWorldsDoesNotSilentlyImportOnlyOne()
    {
        using var home = new TestHome();
        string saves = Directory.CreateDirectory(Path.Combine(home.Dir, "saves")).FullName;
        string existing = Directory.CreateDirectory(Path.Combine(saves, "Existing")).FullName;
        File.WriteAllText(Path.Combine(existing, "level.dat"), "existing world");
        string source = Path.Combine(home.Dir, "Collection.zip");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            Write(zip, "Collection/Forest/level.dat", "forest");
            Write(zip, "Collection/Lake/level.dat", "lake");
        }
        var error = Record.Exception(() => SaveManager.Import(source, saves));
        Assert.Equal(new[] { existing }, Directory.GetDirectories(saves));
        Assert.IsType<InvalidDataException>(error);
        Assert.Equal("existing world", File.ReadAllText(Path.Combine(existing, "level.dat")));

        string single = Path.Combine(home.Dir, "Forest.zip");
        using (var zip = ZipFile.Open(single, ZipArchiveMode.Create))
            Write(zip, "Collection/Forest/level.dat", "forest");
        string imported = SaveManager.Import(single, saves);
        Assert.Equal(Path.Combine(saves, "Forest"), imported);
        Assert.Equal("forest", File.ReadAllText(Path.Combine(imported, "level.dat")));
    }
}
