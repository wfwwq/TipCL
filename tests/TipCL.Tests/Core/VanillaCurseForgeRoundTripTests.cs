using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class VanillaCurseForgeRoundTripTests
{
    [Theory]
    [InlineData("vanilla")]
    [InlineData("fabric")]
    [InlineData("bundled-mod")]
    [InlineData("linked-mod")]
    [InlineData("missing-loaders")]
    [InlineData("invalid-loader")]
    public void ContentOnlyVanillaExportCanBeImportedWithoutInventingALoader(string mode)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-vanilla-roundtrip-").FullName;
        string oldRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(Path.Combine(home, "home"));
            const string mc = "1.20.1";
            string cache = Path.Combine(Utils.ROOT, "cache");
            Directory.CreateDirectory(Path.Combine(cache, "versions"));
            var parent = PyDict.Of("id", mc, "jar", "seed", "libraries", Py.L(), "__tipcl_cached_at", Py.Time());
            Utils.WriteJson(Path.Combine(cache, "versions", mc + ".json"), parent);
            Utils.WriteJson(Path.Combine(cache, "version_manifest.json"), PyDict.Of("versions", Py.L(PyDict.Of("id", mc, "type", "release"))));
            Utils.WriteJson(Path.Combine(cache, "version_manifest.meta"), PyDict.Of("fetched_at", Py.Time()));
            const string fabric = "fabric-loader-0.16.9-1.20.1";
            using var offline = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                object? body = path.EndsWith("/versions/loader/" + mc, StringComparison.Ordinal)
                    ? Py.L(PyDict.Of("loader", PyDict.Of("version", "0.16.9", "stable", true)))
                    : path.EndsWith("/" + mc + "/0.16.9/profile/json", StringComparison.Ordinal)
                        ? PyDict.Of("id", fabric, "inheritsFrom", mc, "jar", "seed", "libraries", Py.L()) : null;
                return body == null ? new(HttpStatusCode.ServiceUnavailable) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(body)) };
            });
            var from = new Instance("source") { path = Path.Combine(home, "source") };
            string profile = Directory.CreateDirectory(Path.Combine(from.VersionsDir(), mc)).FullName;
            Utils.WriteJson(Path.Combine(profile, mc + ".json"), parent);
            Directory.CreateDirectory(Path.Combine(from.path, "config"));
            File.WriteAllText(Path.Combine(from.path, "config", "example.txt"), "exported");
            string zipPath = Path.Combine(home, "vanilla.zip");
            ModpackExport.Export(from, zipPath, new ModpackExportOptions { Format = "curseforge", Source = new MpFakeSource() });
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update))
            {
                var entry = zip.GetEntry("manifest.json")!;
                PyDict manifest;
                using (var r = new StreamReader(entry.Open())) manifest = Py.D(PyJson.Loads(r.ReadToEnd()));
                var game = Py.D(manifest["minecraft"]);
                Assert.Equal(mc, game["version"]);
                Assert.Empty(Py.ListOr(game["modLoaders"]));
                Assert.NotNull(zip.GetEntry("overrides/config/example.txt"));
                if (mode == "bundled-mod")
                {
                    using var w = new StreamWriter(zip.CreateEntry("overrides/mods/needs-loader.jar").Open());
                    w.Write("inert");
                }
                if (mode == "fabric") game["modLoaders"] = Py.L(PyDict.Of("id", "fabric-0.16.9", "primary", true));
                if (mode == "linked-mod") manifest["files"] = Py.L(PyDict.Of("projectID", 101L, "fileID", 102L, "required", true));
                if (mode == "missing-loaders") game.Remove("modLoaders");
                if (mode == "invalid-loader") game["modLoaders"] = Py.L(PyDict.Of("id", "broken", "primary", true));
                entry.Delete();
                using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
                writer.Write(PyJson.Dumps(manifest));
            }
            var target = new Instance("target") { path = Path.Combine(home, "target") };
            string seed = Directory.CreateDirectory(Path.Combine(target.VersionsDir(), "seed")).FullName;
            File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert");
            string output = Path.Combine(target.path, "config", "example.txt");
            if (mode == "vanilla" || mode == "fabric")
            {
                var result = Modpack.InstallAuto(new DownloadManager(1), zipPath, target);
                Assert.Equal(mode == "fabric" ? fabric : mc, result["version_id"]);
                Assert.Equal(mc, result["mc_version"]);
                Assert.Equal("curseforge", result["source"]);
                Assert.Equal("exported", File.ReadAllText(output));
            }
            else
            {
                Assert.Throws<ModpackError>(() => Modpack.InstallAuto(new DownloadManager(1), zipPath, target));
                Assert.False(File.Exists(output));
                Assert.Null(target.Meta()["modpack"]);
            }
        }
        finally { Utils.SetRoot(oldRoot); Directory.Delete(home, true); }
    }
}
