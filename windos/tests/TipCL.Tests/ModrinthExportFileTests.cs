using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ModrinthExportFileTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ExportLinksOnlyTheInstalledArtifact(bool catalogHasLocalFile, bool localIsPrimary)
    {
        using var home = new TestHome();
        var inst = new Instance("export-fixture") { path = home.Dir };
        string jar = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir, "mods")).FullName, "variant.jar");
        using (var zip = ZipFile.Open(jar, ZipArchiveMode.Create)) zip.CreateEntry("selected.txt");
        string sha1 = Utils.Sha1File(jar), sha512 = Utils.Sha512File(jar);
        const string correct = "https://cdn.modrinth.com/data/demo/selected.jar";
        var other = PyDict.Of("url", "https://cdn.modrinth.com/data/demo/other.jar", "primary", !localIsPrimary,
            "size", 111L, "hashes", PyDict.Of("sha1", new string('0', 40), "sha512", new string('0', 128)));
        var files = Py.L(other);
        if (catalogHasLocalFile) files.Add(PyDict.Of("url", correct, "primary", localIsPrimary,
            "size", new FileInfo(jar).Length, "hashes", PyDict.Of("sha1", sha1.ToUpperInvariant(), "sha512", sha512)));
        await using var replay = new CatalogHttpReplay(_ => Encoding.UTF8.GetBytes(PyJson.Dumps(PyDict.Of("files", files))));
        string output = ExportPack.ExportMrpack(inst, Path.Combine(home.Dir, "result.mrpack"));
        using var pack = ZipFile.OpenRead(output);
        using var index = new StreamReader(pack.GetEntry("modrinth.index.json")!.Open());
        var linked = Py.ListOr(Py.D(PyJson.Loads(index.ReadToEnd())).Get("files"));
        if (catalogHasLocalFile)
        {
            var file = Py.D(Assert.Single(linked));
            Assert.Equal(correct, Py.S(Assert.Single(Py.ListOr(file.Get("downloads")))));
            Assert.Equal(sha1, Py.S(Py.D(file.Get("hashes")).Get("sha1")));
            Assert.Equal(sha512, Py.S(Py.D(file.Get("hashes")).Get("sha512")));
            Assert.Equal(new FileInfo(jar).Length, Py.Int(file.Get("fileSize")));
            Assert.Null(pack.GetEntry("overrides/mods/variant.jar"));
        }
        else
        {
            Assert.Empty(linked);
            using var bundled = pack.GetEntry("overrides/mods/variant.jar")!.Open();
            using var bytes = new MemoryStream();
            bundled.CopyTo(bytes);
            Assert.Equal(File.ReadAllBytes(jar), bytes.ToArray());
        }
    }
}
