using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class WorldBundleLayoutTests
{
    [Theory]
    [InlineData("", "release")]
    [InlineData("Moon/", "Moon")]
    [InlineData("Creator Pack/Moon/", "Moon")]
    [InlineData("Creator Pack/v2/Moon/", "Moon")]
    public void InstallPointsAtThePlayableWorldDirectory(string prefix, string expected)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("world-layout") { path = Path.Combine(home, "instance") };
            string archive = Path.Combine(home, "release.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                void Add(string name, string bytes)
                {
                    using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                    writer.Write(bytes);
                }
                Add(prefix + "level.dat", "new world");
                Add(prefix + "region/r.0.0.mca", "map");
                if (prefix.Count(c => c == '/') > 1) Add("Creator Pack/readme.txt", "release notes");
            }
            var result = Worlds.InstallWorld(null!, PyDict.Of("path", archive), instance);
            Assert.Equal(expected, Assert.Single(Py.ListOr(result.Get("files"))));
            string saves = Path.Combine(instance.path, "saves");
            string playable = Assert.Single(Directory.GetDirectories(saves));
            Assert.Equal(expected, Path.GetFileName(playable));
            Assert.True(SaveManager.LooksLikeWorld(playable));
            Assert.Equal("map", File.ReadAllText(Path.Combine(playable, "region", "r.0.0.mca")));
            Assert.False(File.Exists(Path.Combine(playable, "readme.txt")));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void UnrelatedReleaseExtrasAreNotInstalledOverOtherSaves()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("world-extras") { path = Path.Combine(home, "instance") };
            string saves = Path.Combine(instance.path, "saves");
            string neighbor = Directory.CreateDirectory(Path.Combine(saves, "Screenshots")).FullName;
            string original = Path.Combine(neighbor, "level.dat");
            File.WriteAllText(original, "my unrelated world");
            string archive = Path.Combine(home, "release.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("Moon/level.dat").Open())) writer.Write("map");
                using (var writer = new StreamWriter(zip.CreateEntry("Screenshots/preview.png").Open())) writer.Write("preview");
                using (var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open())) writer.Write("notes");
            }
            var installed = Worlds.InstallWorld(null!, PyDict.Of("path", archive), instance);
            Assert.Equal("my unrelated world", File.ReadAllText(original));
            Assert.False(File.Exists(Path.Combine(neighbor, "preview.png")));
            Assert.False(File.Exists(Path.Combine(saves, "readme.txt")));
            Assert.Equal("map", File.ReadAllText(Path.Combine(saves, "Moon", "level.dat")));
            Assert.Equal("Moon", Assert.Single(Py.ListOr(installed.Get("files"))));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void NonWorldZipFailsBeforeChangingAnExistingWorld()
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("zip-kind") { path = Path.Combine(home, "instance") };
            string saves = Path.Combine(instance.path, "saves");
            string existing = Directory.CreateDirectory(Path.Combine(saves, "assets")).FullName;
            string original = Path.Combine(existing, "level.dat");
            File.WriteAllText(original, "my world");
            string archive = Path.Combine(home, "resourcepack.zip");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("pack.mcmeta").Open())) w.Write("{}");
                using (var w = new StreamWriter(zip.CreateEntry("assets/preview.txt").Open())) w.Write("pack content");
            }
            Assert.Throws<WorldError>(() => Worlds.InstallWorld(null!, PyDict.Of("path", archive), instance));
            Assert.Equal("my world", File.ReadAllText(original));
            Assert.False(File.Exists(Path.Combine(existing, "preview.txt")));
            Assert.False(File.Exists(Path.Combine(saves, "pack.mcmeta")));
            Assert.Empty(Directory.GetDirectories(saves, "*.bak-*"));
        }
        finally { Directory.Delete(home, true); }
    }
}
