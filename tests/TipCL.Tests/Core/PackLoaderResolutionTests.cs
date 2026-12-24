using System;
using System.IO;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class PackLoaderResolutionTests
{
    [Theory]
    [InlineData("plain", "fabric", "newer")]
    [InlineData("plain", "quilt", "none")]
    [InlineData("mrpack", "quilt", "newer")]
    [InlineData("curseforge", "fabric", "newer")]
    [InlineData("mrpack", "fabric", "exact")]
    [InlineData("curseforge", "quilt", "exact")]
    public void InstalledPackMetadataReflectsTheLoaderThatActuallyFinished(string format, string family, string outcome)
    {
        const string mc = "1.20.1", requested = "0.16.1", newer = "0.17.0-beta.1";
        string home = Directory.CreateTempSubdirectory("tipcl-loader-state-").FullName;
        string oldRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(Path.Combine(home, "home"));
            var inst = new Instance("target") { path = Path.Combine(home, "game") };
            string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
            File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert");
            string cache = Directory.CreateDirectory(Path.Combine(Utils.ROOT, "cache", "versions")).FullName;
            var game = PyDict.Of("id", mc, "jar", "seed", "libraries", Py.L(), "__tipcl_cached_at", Py.Time());
            Utils.WriteJson(Path.Combine(cache, mc + ".json"), game);
            Utils.WriteJson(Path.Combine(Utils.ROOT, "cache", "version_manifest.json"), PyDict.Of("versions", Py.L(PyDict.Of("id", mc, "type", "release"))));
            Utils.WriteJson(Path.Combine(Utils.ROOT, "cache", "version_manifest.meta"), PyDict.Of("fetched_at", Py.Time()));
            string pack = Directory.CreateDirectory(Path.Combine(home, "pack")).FullName;
            string familyId = family + "-loader";
            string ProfileId(string v) => familyId + "-" + v + "-" + mc;
            PyDict Profile(string v) => PyDict.Of("id", ProfileId(v), "inheritsFrom", mc, "jar", "seed", "libraries", Py.L());
            if (format == "plain")
            {
                string d = Directory.CreateDirectory(Path.Combine(pack, "versions", ProfileId(requested))).FullName;
                Utils.WriteJson(Path.Combine(d, ProfileId(requested) + ".json"), Profile(requested));
            }
            else if (format == "mrpack")
                Utils.WriteJson(Path.Combine(pack, "modrinth.index.json"), PyDict.Of("dependencies", PyDict.Of("minecraft", mc, familyId, requested), "files", Py.L()));
            else
                Utils.WriteJson(Path.Combine(pack, "manifest.json"), PyDict.Of("manifestType", "minecraftModpack", "overrides", "overrides",
                    "minecraft", PyDict.Of("version", mc, "modLoaders", Py.L(PyDict.Of("id", family + "-" + requested, "primary", true))), "files", Py.L()));
            string config = Directory.CreateDirectory(Path.Combine(format == "plain" ? pack : Path.Combine(pack, "overrides"), "config")).FullName;
            File.WriteAllText(Path.Combine(config, "loaded.txt"), "applied");
            string available = outcome == "exact" ? requested : newer;
            using var http = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                object? response = path.EndsWith("/versions/loader/" + mc, StringComparison.Ordinal)
                    ? outcome == "none" ? Py.L() : Py.L(PyDict.Of("loader", PyDict.Of("version", available, "stable", true)))
                    : path.EndsWith("/" + mc + "/" + available + "/profile/json", StringComparison.Ordinal) ? Profile(available) : null;
                return response == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(response)) };
            });
            var res = Modpack.InstallAuto(new DownloadManager(1), pack, inst);
            string expectedId = outcome == "none" ? mc : ProfileId(available);
            string expectedLoader = outcome == "none" ? "vanilla" : (format == "curseforge" ? family : familyId) + "-" + available;
            Assert.Equal(expectedId, res["version_id"]);
            Assert.Equal(expectedLoader, res["loader"]);
            Assert.Equal(expectedLoader, Py.D(inst.Meta()["modpack"])["loader"]);
            Assert.Equal("applied", File.ReadAllText(Path.Combine(inst.path, "config", "loaded.txt")));
        }
        finally { Utils.SetRoot(oldRoot); Directory.Delete(home, true); }
    }
}
