using SkiaSharp;
using TipCL.Core.Launcher;
using TipCL.Extensions;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class InstanceIconTests
{
    internal static Instance Add(ImportFixture f, string name)
    {
        ImportFixture.Write(f.Game, name + "/.instance.json", "{}");
        var instance = new Instance(name);
        Assert.False(instance.is_root);
        return instance;
    }

    internal static InstanceIconStore Store(Instance i) => InstanceIconStore.For(i.name, i.path);

    internal static string Raster(ImportFixture f, bool jpeg = false)
    {
        using var bitmap = new SKBitmap(32, 16);
        bitmap.Erase(SKColors.Red);
        for (int y = 0; y < 16; ++y)
            for (int x = 8; x < 24; ++x) bitmap.SetPixel(x, y, SKColors.Blue);
        using var data = bitmap.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 95);
        string path = Path.Combine(f.Dir, jpeg ? "private-source.JPG" : "private-source.png");
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlySanitizedCroppedPixelsSurviveRenameAndReopen(bool jpeg)
    {
        using var f = new ImportFixture();
        var first = Add(f, "red");
        var second = Add(f, "other");
        string image = Raster(f, jpeg);
        var bytes = InstanceIconImage.Import(image);
        Assert.Equal(InstanceIconStore.PixelBytes, bytes.Length);
        // 1/8 into the output is blue only when the red sidebars were cropped.
        // The very first column can bleed red from JPEG chroma subsampling.
        int sample = InstanceIconStore.Side / 8 * 4;
        Assert.True(bytes[sample] > 180 && bytes[sample + 2] < 80 && bytes[sample + 3] == 255);
        Store(first).Write(bytes);
        File.Delete(image);
        Assert.Null(Store(second).Read());
        Assert.Null(Store(new Instance(Instances.RootName())).Read());
        Assert.False(File.Exists(Path.Combine(second.path, InstanceIconStore.MarkerName)));
        string blob = Assert.Single(Directory.GetFiles(Path.Combine(f.Dir, "instance-icons")));
        Assert.Equal(InstanceIconStore.PixelBytes + 32, new FileInfo(blob).Length);
        Assert.DoesNotContain("private-source", blob);
        first.Rename("renamed");
        var reopened = new Instance("renamed");
        Assert.Equal(bytes, Store(reopened).Read());
        Assert.Null(Store(Add(f, "red")).Read());
        Store(reopened).Reset();
        Assert.Null(Store(reopened).Read());
        Assert.False(File.Exists(blob));
    }

    [Fact]
    public void ClonedMarkerIsSplitOnEditAndReset()
    {
        using var f = new ImportFixture();
        var a = Add(f, "original");
        var b = Add(f, "clone");
        var c = Add(f, "reset");
        var blue = InstanceIconImage.Import(Raster(f));
        var empty = new byte[InstanceIconStore.PixelBytes];
        Store(a).Write(blue);
        foreach (var other in new[] { b, c })
            File.Copy(Path.Combine(a.path, InstanceIconStore.MarkerName), Path.Combine(other.path, InstanceIconStore.MarkerName));
        Store(b).Write(empty);
        Store(c).Reset();
        Assert.Equal(blue, Store(a).Read());
        Assert.Equal(empty, Store(b).Read());
        Assert.Null(Store(c).Read());
    }

    [Fact]
    public void ExternalUsesLinkIdWithoutWritingTheSource()
    {
        using var f = new ImportFixture();
        f.Pcl();
        var candidate = LauncherDiscovery.Scan([f.Isolated]).Candidates.Single(c => c.Version == ImportFixture.Selected);
        var before = Directory.GetFiles(f.Source, "*", SearchOption.AllDirectories).Order().ToArray();
        var link = new Instance(ExternalInstances.Attach(candidate));
        Assert.True(link.IsExternal);
        var bytes = InstanceIconImage.Import(Raster(f));
        Store(link).Write(bytes);
        link.Rename("changed");
        Assert.Equal(bytes, Store(new Instance("changed")).Read());
        Assert.Equal(before, Directory.GetFiles(f.Source, "*", SearchOption.AllDirectories).Order());
        Store(link).Reset();
        Assert.Null(Store(link).Read());
    }

    [Fact]
    public void InvalidMissingOversizedAndUnsupportedInputsDoNotReplaceGoodData()
    {
        using var f = new ImportFixture();
        var row = Add(f, "valid");
        string path = Raster(f);
        var pixels = InstanceIconImage.Import(path);
        Store(row).Write(pixels);
        byte[] png = File.ReadAllBytes(path);
        void Reject(byte[] invalid)
        {
            File.WriteAllBytes(path, invalid);
            Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(path));
            Assert.Equal(pixels, Store(row).Read());
        }
        Reject("not an image"u8.ToArray());
        Reject(png[..^12]);
        Reject(new byte[InstanceIconImage.MaxBytes + 1]);
        png[18] = 0x10; png[19] = 1;
        Reject(png); // 4097 on one axis
        png[18] = 0x08; png[22] = 0x08;
        Reject(png); // > 4,194,304 total pixels
        Reject(File.ReadAllBytes(Raster(f, true))); // PNG extension, JPEG magic
        File.Delete(path);
        Assert.Throws<FileNotFoundException>(() => InstanceIconImage.Import(path));
        Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import("file:///outside.png"));
        Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(@"\\server\share\pic.jpg"));
        Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(Path.Combine(f.Dir, "image.svg")));
        Assert.Throws<InvalidDataException>(() => Store(row).Write(new byte[1]));
        Assert.Equal(pixels, Store(row).Read());
    }

    [Fact]
    public void MalformedMarkerOrBlobAndPathEscapeAreRejected()
    {
        using var f = new ImportFixture();
        var row = Add(f, "managed-a");
        var other = Add(f, "managed-b");
        var pixels = InstanceIconImage.Import(Raster(f));
        Store(row).Write(pixels);
        Assert.Throws<InvalidDataException>(() => InstanceIconStore.For("..", row.path));
        Assert.Throws<InvalidDataException>(() => InstanceIconStore.For(row.name, other.path));
        string blob = Assert.Single(Directory.GetFiles(Path.Combine(f.Dir, "instance-icons")));
        var broken = File.ReadAllBytes(blob);
        broken[0] ^= 1;
        File.WriteAllBytes(blob, broken);
        Assert.Null(Store(row).Read());
        File.Delete(blob);
        Assert.Null(Store(row).Read());
        string marker = Path.Combine(row.path, InstanceIconStore.MarkerName);
        File.WriteAllText(marker, "../../outside");
        Assert.Throws<InvalidDataException>(() => Store(row).Write(pixels));
        Assert.Equal("../../outside", File.ReadAllText(marker));
    }

    [Fact]
    public void SymlinkedSourceMarkerAndStorageAreRejected()
    {
        if (OperatingSystem.IsWindows()) return; // symlink creation may need Developer Mode
        using var f = new ImportFixture();
        var row = Add(f, "instance");
        string original = Raster(f);
        var pixels = InstanceIconImage.Import(original);
        string link = Path.Combine(f.Dir, "link.png");
        File.CreateSymbolicLink(link, original);
        Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(link));
        string marker = Path.Combine(row.path, InstanceIconStore.MarkerName);
        File.CreateSymbolicLink(marker, original);
        Assert.Throws<InvalidDataException>(() => Store(row).Write(pixels));
        File.Delete(marker);
        string target = Directory.CreateDirectory(Path.Combine(f.Dir, "other")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(f.Dir, "instance-icons"), target);
        Assert.Throws<InvalidDataException>(() => Store(row).Write(pixels));
        Assert.Empty(Directory.GetFiles(target));
        Assert.Equal(pixels, InstanceIconImage.Import(original));
    }
}
