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

public class ModrinthRequiredProjectTests
{
    [Theory]
    [InlineData("project", "library.jar,main.jar", 1)]
    [InlineData("pinned", "main.jar,pinned.jar", 0)]
    [InlineData("optional", "main.jar", 0)]
    [InlineData("incompatible", "main.jar", 1)]
    public void InstallHandlesProjectOnlyDependenciesWithoutChoosingAnotherLoader(string scenario, string expected, int queries)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-project-dep-").FullName;
        try
        {
            var instance = new Instance("fixture") { path = root };
            string mods = Path.Combine(root, "mods");
            byte[] bytes;
            using (var buf = new MemoryStream())
            {
                using (var zip = new ZipArchive(buf, ZipArchiveMode.Create, true))
                    zip.CreateEntry("fixture.txt");
                bytes = buf.ToArray();
            }
            PyDict Version(string id) => PyDict.Of("id", id, "version_number", "1", "loaders", Py.L("fabric"),
                "files", Py.L(PyDict.Of("url", "https://fixture.invalid/" + id + ".jar", "filename", id + ".jar",
                    "size", (long)bytes.Length, "hashes", new PyDict())));
            int projectRequests = 0;
            using var net = TestNetworkIsolation.Fake(request =>
            {
                string target = request.RequestUri!.AbsolutePath;
                if (target.EndsWith(".jar")) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                object data;
                if (target.EndsWith("/version/main"))
                {
                    var main = Version("main");
                    main["dependencies"] = Py.L(PyDict.Of("dependency_type", scenario == "optional" ? "optional" : "required",
                        "project_id", "library-project", "version_id", scenario == "pinned" ? "pinned" : null));
                    data = main;
                }
                else if (target.EndsWith("/version/pinned")) data = Version("pinned");
                else if (target.EndsWith("/project/library-project/version"))
                {
                    projectRequests++;
                    string q = Uri.UnescapeDataString(request.RequestUri.Query);
                    bool compatibleQuery = q.Contains("game_versions=[\"1.20.1\"]") && q.Contains("loaders=[\"fabric\"]");
                    data = compatibleQuery ? (scenario == "incompatible" ? Py.L() : Py.L(Version("library"))) : Py.L(Version("other-loader"));
                }
                else return new(HttpStatusCode.NotFound);
                return new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(data)) };
            });
            var result = Mods.InstallModrinthMod(new DownloadManager(1), "fixture", instance, "1.20.1", "fabric",
                version_id: "main", mods_dir: mods);
            Assert.Equal(queries, projectRequests);
            Assert.Equal(expected.Split(','), Py.ListOr(result.Get("files")).Select(Py.S).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(expected.Split(','), Directory.GetFiles(mods, "*.jar").Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }
        finally { Directory.Delete(root, true); }
    }
}
