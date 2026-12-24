using System;
using System.Collections.Generic;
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
public sealed class PlainPackKnotProfileTests
{
    [Theory]
    [InlineData("quilt", "0.26.4-beta.1", "1.20.1")]
    [InlineData("fabric", "0.16.0-beta.4", "1.21.1")]
    [InlineData("fabric", "0.16.9", "1.21.2-pre1")]
    public void ImportRequestsTheExactLoaderAndItsInheritedMinecraft(string family, string version, string mc)
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-knot-import-").FullName;
        string oldRoot = Utils.ROOT;
        try
        {
            Utils.SetRoot(Path.Combine(dir, "home"));
            var inst = new Instance("test") { path = Path.Combine(dir, "instance") };
            Directory.CreateDirectory(inst.path);
            string id = family + "-loader-" + version + "-" + mc;
            PyDict parent = PyDict.Of("id", mc, "jar", "seed", "libraries", Py.L(), "__tipcl_cached_at", Py.Time());
            PyDict child = PyDict.Of("id", id, "inheritsFrom", mc, "jar", "seed", "libraries", Py.L());
            string cache = Path.Combine(Utils.ROOT, "cache");
            Directory.CreateDirectory(Path.Combine(cache, "versions"));
            Utils.WriteJson(Path.Combine(cache, "versions", mc + ".json"), parent);
            Utils.WriteJson(Path.Combine(cache, "version_manifest.json"), PyDict.Of("versions", Py.L(PyDict.Of("id", mc, "type", "release"))));
            Utils.WriteJson(Path.Combine(cache, "version_manifest.meta"), PyDict.Of("fetched_at", Py.Time()));
            string mcDir = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), mc)).FullName;
            File.WriteAllText(Path.Combine(mcDir, mc + ".json"), PyJson.Dumps(parent));
            string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
            File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert fixture");
            File.WriteAllText(Path.Combine(mcDir, mc + ".jar"), "inert fixture");
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                using (var w = new StreamWriter(zip.CreateEntry("versions/" + id + "/" + id + ".json").Open())) w.Write(PyJson.Dumps(child));
                using (var w = new StreamWriter(zip.CreateEntry("config/imported.txt").Open())) w.Write("loaded");
            }
            var requested = new List<string>();
            using var http = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith("/client.zip", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes.ToArray()) };
                requested.Add(path);
                object? body = path.EndsWith("/versions/loader/" + mc, StringComparison.Ordinal)
                    ? Py.L(PyDict.Of("loader", PyDict.Of("version", version, "stable", false)))
                    : path.EndsWith("/" + mc + "/" + version + "/profile/json", StringComparison.Ordinal) ? child : null;
                return body == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(body)) };
            });
            var result = Modpack.InstallAuto(new DownloadManager(1), "https://fixture.invalid/client.zip", inst);
            Assert.Equal("plain-zip", result["source"]);
            Assert.Equal(mc, result["mc_version"]);
            Assert.Equal(family + "-loader-" + version, result["loader"]);
            Assert.Equal(id, result["version_id"]);
            Assert.Contains(requested, p => p.EndsWith("/" + mc + "/" + version + "/profile/json", StringComparison.Ordinal));
            Assert.Equal("loaded", File.ReadAllText(Path.Combine(inst.path, "config", "imported.txt")));
        }
        finally { Utils.SetRoot(oldRoot); Directory.Delete(dir, true); }
    }
}
