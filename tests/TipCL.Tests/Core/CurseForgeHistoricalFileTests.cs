using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CurseForgeHistoricalFileTests
{
    [Theory]
    [InlineData("mod", "historical")]
    [InlineData("resourcepack", "historical")]
    [InlineData("modpack", "historical")]
    [InlineData("mod", "latest")]
    [InlineData("resourcepack", "list-fallback")]
    [InlineData("mod", "wrong-id")]
    public void InstallUsesTheExactFileOfferedByTheFilteredCatalogue(string kind, string mode)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-cf-historical-").FullName;
        try
        {
            var inst = new Instance("fixture") { path = home };
            string name = kind == "mod" ? "chosen.jar" : "chosen.zip";
            var old = PyDict.Of("id", 9001L, "modId", 101L, "fileName", name, "gameVersions", Py.L("1.18.2"),
                "downloadUrl", "https://fixture.invalid/" + name);
            var recent = PyDict.Of("id", 9500L, "modId", 101L, "fileName", "latest.jar", "gameVersions", Py.L("1.21.1"));
            int transfers = 0, exactLookups = 0;
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry("config/chosen.txt").Open())) writer.Write("chosen");
            byte[] selected = buffer.ToArray();
            using var network = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith("/" + name, StringComparison.Ordinal))
                {
                    transfers++;
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(selected) };
                }
                if (path.EndsWith("/mods/101/files/9001", StringComparison.Ordinal)) exactLookups++;
                object? data = path.EndsWith("/mods/101", StringComparison.Ordinal)
                    ? PyDict.Of("id", 101L, "name", "fixture", "latestFiles", Py.L(mode == "latest" ? old : recent))
                    : path.EndsWith("/mods/101/files/9001", StringComparison.Ordinal)
                        ? mode == "wrong-id" || mode == "list-fallback" ? recent : old
                    : path.EndsWith("/mods/101/files", StringComparison.Ordinal)
                        ? req.RequestUri.Query.Contains("gameVersion=1.18.2") || mode == "list-fallback" ? Py.L(old) : Py.L(recent)
                    : null;
                return data == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK)
                    { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
            });
            var dm = new DownloadManager(1);
            var listing = CatalogFiles.ListProjectFiles(dm, PyDict.Of("id", 101L, "source", "curseforge", "kind", kind, "game_version", "1.18.2"));
            object id = Py.D(Assert.Single(listing)).Get("id");
            Assert.Equal(9001L, Py.Int(id));
            void Install()
            {
                if (kind == "mod") Mods.InstallCurseforgeMod(dm, 101L, inst, "1.18.2", "forge", file_id: id);
                else if (kind == "resourcepack") Mods.InstallCfContent(dm, 101L, inst, "resourcepacks", "1.18.2", file_id: id);
                else Modpack.InstallCfModpack(dm, 101L, inst, file_id: id);
            }
            if (mode == "wrong-id")
            {
                Assert.Throws<ModError>(Install);
                Assert.Equal(0, transfers);
            }
            else
            {
                Install();
                if (kind == "modpack") Assert.Equal("chosen", File.ReadAllText(Path.Combine(home, "config", "chosen.txt")));
                else Assert.Equal(selected, File.ReadAllBytes(Path.Combine(home, kind == "mod" ? "mods" : "resourcepacks", name)));
                Assert.True(transfers > 0);
                if (mode == "historical") Assert.True(exactLookups > 0);
                if (mode == "latest") Assert.Equal(0, exactLookups);
            }
        }
        finally { Directory.Delete(home, true); }
    }
}
