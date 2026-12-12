using System;
using System.IO;
using TipCL.Extensions;
using Xunit;

namespace TipCL.Tests;

public sealed class InstanceIconWpfTests
{
    [Fact]
    public void LegacyPackRefusesUrlsAndOversizedFilesBeforeAnyDesktopDecoderRuns()
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-icons-wpf-").FullName;
        try
        {
            string path = Path.Combine(dir, "photo.png");
            File.WriteAllBytes(path, new byte[InstanceIconImage.MaxBytes + 1]);
            Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(path));
            File.WriteAllBytes(path, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(path));
            Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(@"\\not-local\share\logo.png"));
            Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import("https://invalid.example/image.jpg"));
            Assert.Throws<InvalidDataException>(() => InstanceIconImage.Import(Path.Combine(dir, "..", "escaped.png")));
            Assert.Throws<InvalidDataException>(() => InstanceIconStore.ReadBounded(path, 3));
            Assert.Throws<InvalidDataException>(() => InstanceIconStore.ReadBounded(path, 8, true));
            Assert.Equal(4, InstanceIconStore.ReadBounded(path, 4, true).Length);
        }
        finally { Directory.Delete(dir, true); }
    }
}
