using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class DownloadedPackDetectionTests
{
    [Theory]
    [InlineData("remote-wrapper")]
    [InlineData("extensionless-wrapper")]
    [InlineData("local-wrapper")]
    [InlineData("catalog-wrapper")]
    [InlineData("catalog-plain")]
    [InlineData("ordinary-index")]
    [InlineData("ordinary-plain")]
    [InlineData("invalid")]
    public void DownloadedArchivesUseTheSamePackageDetectionAsLocalArchives(string mode)
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-download-pack-").FullName;
        string oldRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(Path.Combine(dir, "home"));
            var inst = new Instance("target") { path = Path.Combine(dir, "game") };
            const string id = "offline-inner-fixture";
            string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
            File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert");
            var version = PyDict.Of("id", id, "jar", "seed", "libraries", Py.L(), "__tipcl_cached_at", Py.Time());
            string cache = Directory.CreateDirectory(Path.Combine(Utils.ROOT, "cache", "versions")).FullName;
            Utils.WriteJson(Path.Combine(cache, id + ".json"), version);
            byte[] Zip(params (string Name, byte[] Bytes)[] entries)
            {
                using var data = new MemoryStream();
                using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
                    foreach (var e in entries) { using var stream = zip.CreateEntry(e.Name).Open(); stream.Write(e.Bytes, 0, e.Bytes.Length); }
                return data.ToArray();
            }
            byte[] Text(string value) => Encoding.UTF8.GetBytes(value);
            byte[] inner = Zip(("modrinth.index.json", Text(PyJson.Dumps(PyDict.Of("name", "inner", "dependencies", PyDict.Of("minecraft", id), "files", Py.L())))),
                ("overrides/versions/" + id + "/" + id + ".json", Text(PyJson.Dumps(version))), ("overrides/config/chosen.txt", Text("inner")));
            byte[] package = mode switch
            {
                "ordinary-index" => inner,
                "ordinary-plain" or "catalog-plain" => Zip(("config/chosen.txt", Text("plain"))),
                "invalid" => Zip(("readme.txt", Text("not a pack"))),
                _ => Zip(("PCL/Setup.ini", Text("fixture")), ("modpack.mrpack", inner)),
            };
            int fullGets = 0;
            using var transport = TestNetworkIsolation.Fake(req =>
            {
                var uri = req.RequestUri!;
                if (uri.Host != "fixture.invalid")
                {
                    var file = PyDict.Of("id", 9001L, "modId", 101L, "fileName", "package.zip", "downloadUrl", "https://fixture.invalid/package.zip");
                    object? candidate = uri.AbsolutePath.EndsWith("/mods/101/files/9001", StringComparison.Ordinal) ? file
                        : uri.AbsolutePath.EndsWith("/mods/101/files", StringComparison.Ordinal) ? Py.L(file) : null;
                    return candidate == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK)
                        { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", candidate))) };
                }
                if (req.Method == HttpMethod.Get && req.Headers.Range == null) fullGets++;
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(package) };
            });
            string source = mode == "extensionless-wrapper" || mode == "ordinary-index" ? "https://fixture.invalid/download?selected=1" : "https://fixture.invalid/package.zip";
            if (mode == "local-wrapper") { source = Path.Combine(dir, "wrapper.zip"); File.WriteAllBytes(source, package); }
            string chosen = Path.Combine(inst.path, "config", "chosen.txt");
            if (mode == "invalid")
            {
                Assert.Throws<ModpackError>(() => Modpack.InstallAuto(new DownloadManager(1), source, inst));
                Assert.False(File.Exists(chosen));
            }
            else
            {
                var dm = new DownloadManager(1);
                var result = mode.StartsWith("catalog-", StringComparison.Ordinal)
                    ? Modpack.InstallCfModpack(dm, 101L, inst, file_id: 9001L) : Modpack.InstallAuto(dm, source, inst);
                Assert.Equal(mode.EndsWith("-plain", StringComparison.Ordinal) ? "plain-zip" : "modrinth", result["source"]);
                Assert.Equal(mode.EndsWith("-plain", StringComparison.Ordinal) ? "plain" : "inner", File.ReadAllText(chosen));
            }
            Assert.Equal(mode == "local-wrapper" ? 0 : 1, fullGets);
        }
        finally { Utils.SetRoot(oldRoot); Directory.Delete(dir, true); }
    }
}
