using System.IO;
using System.IO.Compression;
using TipCL.App.Common;
using Xunit;

namespace TipCL.Tests.App;

public sealed class LocalModpackClassificationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CurseForgeOverridesDoNotRequireAnExactFolderEntry(bool directoryEntry)
    {
        using var fixture = new Fixtures();
        string path = fixture.CurseForge(directoryEntry);
        var verdict = FileKinds.Identify(path);
        Assert.True(verdict.Sure, verdict.Detail);
        Assert.Equal(FileKinds.Modpack, Assert.Single(verdict.Kinds));
    }

    [Fact]
    public void OtherOrdinaryArchivesKeepTheirClassification()
    {
        using var fixture = new Fixtures();
        string modrinth = fixture.Archive("modrinth.zip", ("modrinth.index.json",
            """{"formatVersion":1,"game":"minecraft","versionId":"1.0","name":"Fixture","files":[],"dependencies":{"minecraft":"1.20.1"}}"""));
        string resources = fixture.Archive("resources.zip", ("pack.mcmeta", """{"pack":{"pack_format":15,"description":"Fixture"}}"""),
            ("assets/minecraft/lang/en_us.json", "{}"));
        string generic = fixture.Archive("ordinary.zip", ("manifest.json", """{"name":"ordinary files"}"""), ("notes.txt", "fixture"));

        string jar = fixture.Archive("ordinary-mod.jar",
            ("fabric.mod.json", """{"schemaVersion":1,"id":"fixture","version":"1.0.0"}"""),
            ("manifest.json", """{"name":"ordinary notes"}"""), ("overrides/config/note.txt", "fixture"));
        var mod = FileKinds.Identify(jar);
        Assert.True(mod.Sure);
        Assert.Equal(FileKinds.Mod, Assert.Single(mod.Kinds));

        Assert.Equal(FileKinds.Modpack, Assert.Single(FileKinds.Identify(modrinth).Kinds));
        Assert.Equal(FileKinds.ResourcePack, Assert.Single(FileKinds.Identify(resources).Kinds));
        Assert.False(FileKinds.Identify(generic).Sure);
    }

    internal sealed class Fixtures : System.IDisposable
    {
        private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("tipcl-local-modpack-");

        internal string CurseForge(bool directoryEntry)
        {
            const string manifest = """
                {"manifestType":"minecraftModpack","manifestVersion":1,"name":"Fixture","version":"1.0",
                 "minecraft":{"version":"1.20.1","modLoaders":[{"id":"forge-47.2.0","primary":true}]},
                 "files":[],"overrides":"overrides"}
                """;
            return directoryEntry
                ? Archive("curse-pack.zip", ("manifest.json", manifest), ("overrides/", ""), ("overrides/config/note.txt", "fixture"))
                : Archive("curse-pack.zip", ("manifest.json", manifest), ("overrides/config/note.txt", "fixture"));
        }

        internal string Archive(string name, params (string Name, string Text)[] members)
        {
            string path = Path.Combine(_temp.FullName, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (member, text) in members)
            {
                var entry = zip.CreateEntry(member);
                if (text.Length == 0) continue;
                using var writer = new StreamWriter(entry.Open());
                writer.Write(text);
            }
            return path;
        }

        public void Dispose() => _temp.Delete(true);
    }
}
