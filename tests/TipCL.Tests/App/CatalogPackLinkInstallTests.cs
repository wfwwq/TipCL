using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CatalogPackLinkInstallTests
{
    [Theory]
    [InlineData("zip")]
    [InlineData("download")]
    [InlineData("mrpack")]
    [InlineData("mr-project")]
    [InlineData("mr-pinned")]
    [InlineData("cf-file")]
    [InlineData("mr-gone")]
    [InlineData("cf-gone")]
    [InlineData("local")]
    public async Task PastedPackLinkReachesTheRequestedInstanceWithoutSearchingItsUrl(string mode)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-pasted-pack-").FullName;
        string oldRoot = Utils.ROOT;
        var original = Config.CONFIG.data.Copy();
        try
        {
            Utils.SetRoot(Path.Combine(home, "home"));
            Config.CONFIG.Set("instances_dir", Path.Combine(home, "game"));
            var inst = Instances.CreateUniqueInstance("link-target");
            const string mc = "offline-link-fixture";
            var profile = PyDict.Of("id", mc, "jar", "seed", "libraries", Py.L(), "__tipcl_cached_at", Py.Time());
            string cache = Directory.CreateDirectory(Path.Combine(Utils.ROOT, "cache", "versions")).FullName;
            Utils.WriteJson(Path.Combine(cache, mc + ".json"), profile);
            string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
            File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert");
            byte[] Archive(string name, bool mr)
            {
                using var data = new MemoryStream();
                using (var z = new ZipArchive(data, ZipArchiveMode.Create, true))
                {
                    void Add(string path, string value) { using var w = new StreamWriter(z.CreateEntry(path).Open()); w.Write(value); }
                    if (mr)
                    {
                        Add("modrinth.index.json", PyJson.Dumps(PyDict.Of("name", name, "versionId", name, "dependencies", PyDict.Of("minecraft", mc), "files", Py.L())));
                        Add("overrides/versions/" + mc + "/" + mc + ".json", PyJson.Dumps(profile));
                    }
                    Add((mr ? "overrides/" : "") + "config/chosen.txt", name);
                }
                return data.ToArray();
            }
            string url = mode switch
            {
                "mr-project" => "https://modrinth.com/modpack/project",
                "mr-pinned" => "https://modrinth.com/modpack/project/version/1.0%2Bold",
                "mr-gone" => "https://modrinth.com/modpack/project/version/withdrawn",
                "cf-gone" => "https://www.curseforge.com/minecraft/modpacks/project/files/9002",
                "cf-file" => "https://www.curseforge.com/minecraft/modpacks/project/files/9001",
                "mrpack" => "https://fixture.invalid/direct.mrpack",
                "download" => "https://fixture.invalid/download?ref=mail",
                _ => "https://fixture.invalid/direct.zip?ref=mail",
            };
            PyDict Release(string name) => PyDict.Of("id", name + "-id", "version_number", name, "files",
                Py.L(PyDict.Of("filename", name + ".mrpack", "url", "https://fixture.invalid/" + name + ".mrpack", "primary", true)));
            var cf = PyDict.Of("id", 9001L, "modId", 101L, "fileName", "old.zip", "downloadUrl", "https://fixture.invalid/past.zip");
            int unwantedSearches = 0;
            using var http = TestNetworkIsolation.Fake(req =>
            {
                var uri = req.RequestUri!;
                string path = Uri.UnescapeDataString(uri.AbsolutePath);
                if (uri.Host == "fixture.invalid")
                {
                    string name = path.StartsWith("/old.") ? "old" : path.StartsWith("/latest.") ? "latest" : path == "/past.zip" ? "past" : "direct";
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Archive(name, path.EndsWith(".mrpack", StringComparison.Ordinal))) };
                }
                if (path.EndsWith("/search", StringComparison.Ordinal) && !uri.Query.Contains("slug=project")) unwantedSearches++;
                object? json = path.EndsWith("/project/project/version/1.0+old", StringComparison.Ordinal) ? Release("old")
                    : path.EndsWith("/project/project/version", StringComparison.Ordinal) ? Py.L(Release("latest"), Release("old"))
                    : path.EndsWith("/project/project", StringComparison.Ordinal) ? PyDict.Of("title", "fixture", "project_type", "modpack")
                    : path.EndsWith("/mods/search", StringComparison.Ordinal) && uri.Query.Contains("slug=project")
                        ? PyDict.Of("data", Py.L(PyDict.Of("id", 101L, "slug", "project")))
                    : path.EndsWith("/mods/101/files/9001", StringComparison.Ordinal) ? PyDict.Of("data", cf)
                    : path.EndsWith("/mods/101/files", StringComparison.Ordinal) ? PyDict.Of("data", Py.L(cf)) : null;
                return json == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(json)) };
            });
            string source = "Modrinth", nameArg = url;
            var extra = PyDict.Of("name", url, "url", url, "instance", inst.name);
            if (mode == "local")
            {
                nameArg = Path.Combine(home, "local.zip");
                File.WriteAllBytes(nameArg, Archive("local", false));
                source = "本地";
                extra = PyDict.Of("name", nameArg, "path", nameArg, "instance", inst.name);
            }
            string? taskId = await InProcessApi.Instance.CallAsync<string>("install_modpack", PyDict.Of("name", nameArg, "source", source, "instance", inst.name, "extra", extra));
            Assert.False(string.IsNullOrWhiteSpace(taskId));
            for (int i = 0; i < 300 && TaskStore.Get(taskId!)?.Finished != true; i++) await Task.Delay(20);
            var row = TaskStore.Get(taskId!);
            Assert.NotNull(row);
            Assert.True(row!.Finished, row.Log.ToString());
            if (mode.EndsWith("-gone", StringComparison.Ordinal))
            {
                Assert.False(row.Success);
                Assert.False(File.Exists(Path.Combine(inst.path, "config", "chosen.txt")));
                Assert.Equal(0, unwantedSearches);
                return;
            }
            Assert.True(row.Success, row.Log.ToString());
            string expected = mode switch { "cf-file" => "past", "mr-pinned" => "old", "mr-project" => "latest", "local" => "local", _ => "direct" };
            Assert.Equal(expected, File.ReadAllText(Path.Combine(inst.path, "config", "chosen.txt")));
            Assert.Equal(0, unwantedSearches);
        }
        finally { Utils.SetRoot(oldRoot); Config.CONFIG.Update(original); Directory.Delete(home, true); }
    }
}
