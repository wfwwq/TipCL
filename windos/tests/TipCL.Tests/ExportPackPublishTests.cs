using System.IO;
using System.IO.Compression;
using Xunit;
using TipCL.Core.Launcher;

namespace TipCL.Tests;

public class ExportPackPublishTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LockedOverrideDoesNotPublishAndCanBeRetried(bool existing)
    {
        using var home = new TestHome();
        var inst = new Instance("export-fixture") { path = home.Dir };
        string file = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir, "config")).FullName, "locked.txt");
        File.WriteAllText(file, "fixture");
        string outDir = Directory.CreateDirectory(Path.Combine(home.Dir, "exports")).FullName;
        string dest = Path.Combine(outDir, "test.mrpack");
        byte[] previous = { 1, 2, 3 };
        if (existing) File.WriteAllBytes(dest, previous);
        using (var locked = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => ExportPack.ExportMrpack(inst, dest));
        }
        Assert.Equal(existing, File.Exists(dest));
        if (existing) Assert.Equal(previous, File.ReadAllBytes(dest));
        Assert.Equal(existing ? 1 : 0, Directory.GetFiles(outDir).Length);

        ExportPack.ExportMrpack(inst, dest);
        Assert.Single(Directory.GetFiles(outDir));
        using var zip = ZipFile.OpenRead(dest);
        using var content = new StreamReader(zip.GetEntry("overrides/config/locked.txt")!.Open());
        Assert.Equal("fixture", content.ReadToEnd());
    }

    [Fact]
    public void ReexportToAnOverrideFolderKeepsOtherArchivesButNotItself()
    {
        using var home = new TestHome();
        var inst = new Instance("pack-export") { path = home.Dir };
        string config = Directory.CreateDirectory(Path.Combine(home.Dir, "config")).FullName;
        string sub = Directory.CreateDirectory(Path.Combine(config, "sub")).FullName;
        File.WriteAllText(Path.Combine(sub, "profile.mrpack"), "different source");
        string output = Path.Combine(config, "profile.mrpack");
        ExportPack.ExportMrpack(inst, output);
        ExportPack.ExportMrpack(inst, output);
        using var archive = ZipFile.OpenRead(output);
        Assert.Null(archive.GetEntry("overrides/config/profile.mrpack"));
        Assert.NotNull(archive.GetEntry("modrinth.index.json"));
        using var reader = new StreamReader(archive.GetEntry("overrides/config/sub/profile.mrpack")!.Open());
        Assert.Equal("different source", reader.ReadToEnd());
    }
}
