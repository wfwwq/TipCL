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

public sealed class ModrinthSelectedPackTests
{
    [Theory]
    [InlineData("removed")]
    [InlineData("previous")]
    [InlineData("")]
    public void ExplicitPackVersionDoesNotFallBackToAnotherRelease(string choice)
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-mrpin-").FullName;
        string game = "fixture-" + Guid.NewGuid().ToString("N");
        string cache = Path.Combine(Utils.ROOT, "cache", "versions", game + ".json");
        try
        {
            var inst = new Instance("test") { path = dir };
            string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
            File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert");
            string version = PyJson.Dumps(PyDict.Of("id", game, "jar", "seed", "__tipcl_cached_at", Py.Time()));
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, version);
            string marker = Path.Combine(dir, "config", "choice.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, "original");
            byte[] Pack(string id)
            {
                using var bytes = new MemoryStream();
                using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                {
                    void Add(string path, string value)
                    {
                        using var w = new StreamWriter(zip.CreateEntry(path).Open());
                        w.Write(value);
                    }
                    Add("modrinth.index.json", PyJson.Dumps(PyDict.Of("name", "Fixture pack", "versionId", id,
                        "dependencies", PyDict.Of("minecraft", game), "files", Py.L())));
                    Add("overrides/versions/" + game + "/" + game + ".json", version);
                    Add("overrides/config/choice.txt", id);
                }
                return bytes.ToArray();
            }
            PyDict Release(string id) => PyDict.Of("id", id, "name", id, "version_number", id, "files",
                Py.L(PyDict.Of("filename", id + ".mrpack", "url", "https://fixture.invalid/" + id + ".mrpack", "primary", true)));
            int listings = 0, transfers = 0;
            using var http = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith(".mrpack", StringComparison.Ordinal))
                {
                    transfers++;
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Pack(Path.GetFileNameWithoutExtension(path))) };
                }
                object? data = path.EndsWith("/project/fixture", StringComparison.Ordinal)
                    ? PyDict.Of("title", "Fixture", "project_type", "modpack")
                    : path.EndsWith("/project/fixture/version", StringComparison.Ordinal)
                        ? ++listings == 1 ? Py.L(Release("newest"), Release("previous"), Release("removed"))
                            : Py.L(Release("newest"), Release("previous"))
                        : null;
                return data == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(data)) };
            });
            var dm = new DownloadManager(1);
            var available = Modpack.ModrinthVersions(dm, "fixture");
            string? selected = choice.Length == 0 ? null : available.Select(Py.D).Select(v => Py.S(v["id"])).Single(id => id == choice);
            if (choice == "removed")
            {
                var ex = Assert.Throws<ModpackError>(() => Modpack.InstallMrpackBySlug(dm, "fixture", inst, version_id: selected));
                Assert.Contains("removed", ex.Message);
                Assert.Equal(0, transfers);
                Assert.Equal("original", File.ReadAllText(marker));
                Assert.Null(inst.Meta()["modpack"]);
            }
            else
            {
                var result = Modpack.InstallMrpackBySlug(dm, "fixture", inst, version_id: selected);
                string expected = choice.Length == 0 ? "newest" : choice;
                Assert.Equal(expected, result["version"]);
                Assert.Equal(expected, File.ReadAllText(marker));
                Assert.True(transfers > 0);
            }
        }
        finally { File.Delete(cache); Directory.Delete(dir, true); }
    }
}
