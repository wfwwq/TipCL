using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public class ModrinthContentTargetTests
{
    [Theory]
    [InlineData("resourcepacks", "all")]
    [InlineData("shaderpacks", "all")]
    [InlineData("datapacks", "all")]
    [InlineData("resourcepacks", "none")]
    public async Task CatalogInstallsIntoTheDirectoryUsedByTheSelectedVersion(string folder, string isolation)
    {
        using var home = new TestHome();
        var inst = new Instance("fixture") { path = Path.Combine(home.Dir, "instance") };
        const string selected = "my-profile", name = "selected.zip";
        string version = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), selected)).FullName;
        File.WriteAllText(Path.Combine(version, selected + ".json"), "{\"id\":\"my-profile\"}");
        VersionSettings.Save(inst, selected, PyDict.Of("isolation", isolation));
        string shared = Path.Combine(Directory.CreateDirectory(Path.Combine(inst.path, folder)).FullName, name);
        byte[] previous = Encoding.ASCII.GetBytes("existing shared copy");
        File.WriteAllBytes(shared, previous);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true)) zip.CreateEntry("chosen.txt");
        byte[] contents = buffer.ToArray();

        await using var replay = new CatalogHttpReplay(url => url.EndsWith("/version/picked", StringComparison.Ordinal)
            ? Encoding.UTF8.GetBytes(PyJson.Dumps(PyDict.Of("files", Py.L(PyDict.Of("filename", name,
                "url", "https://fixture.invalid/" + name, "size", (long)contents.Length)))))
            : contents);
        var extra = PyDict.Of("source", "modrinth", "slug", "demo", "version_id", "picked");
        var result = Mods.InstallContentFromSource(new DownloadManager(1), inst, folder, extra, version_id: selected);
        Assert.Equal(name, Py.S(Assert.Single(Py.ListOr(result.Get("files")))));
        Assert.Equal(name, Path.GetFileName(Assert.Single(Mods.ListContentFiles(inst, folder, selected))));
        Assert.Equal(contents, File.ReadAllBytes(Path.Combine(Mods.ContentDir(inst, folder, selected), name)));
        if (isolation == "all") Assert.Equal(previous, File.ReadAllBytes(shared));
    }
}
