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

[Collection(GlobalStateCollection.Name)]
public sealed class CatalogModLinkVersionTests
{
    [Theory]
    [InlineData("1.20", "older.jar")]
    [InlineData("1.21", "selected.jar")]
    public async Task PasteLinkInstallsTheVersionSelectedInTheCatalog(string gameVersion, string expected)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-mod-url-").FullName;
        string savedRoot = Utils.ROOT;
        var savedConfig = Config.CONFIG.data.Copy();
        try
        {
            Utils.SetRoot(Path.Combine(root, "home"));
            Config.CONFIG.Set("instances_dir", Path.Combine(root, "game"));
            var instance = Instances.CreateUniqueInstance("chosen");
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true)) zip.CreateEntry("fixture");
            byte[] jar = stream.ToArray();
            PyDict FileRow(long id, string version, string name) => PyDict.Of("id", id, "fileName", name,
                "fileLength", jar.LongLength, "downloadUrl", "https://fixture.invalid/" + name, "gameVersions", Py.L(version));
            var project = PyDict.Of("id", 100L, "name", "Fixture", "slug", "fixture", "classId", 6L,
                "latestFiles", Py.L(FileRow(201L, "1.20", "older.jar"), FileRow(202L, "1.21", "selected.jar")));
            using var transport = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith(".jar", StringComparison.Ordinal)) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(jar) };
                object? data = path.EndsWith("/mods/search", StringComparison.Ordinal) ? Py.L(project)
                    : path.EndsWith("/mods/100", StringComparison.Ordinal) ? project : null;
                return data == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
            });
            const string url = "https://www.curseforge.com/minecraft/mc-mods/fixture";
            var extra = PyDict.Of("url", url, "game_version", gameVersion);
            string? id = await InProcessApi.Instance.CallAsync<string>("install_mod", PyDict.Of("name", url, "instance", instance.name, "extra", extra));
            for (int i = 0; i < 300 && TaskStore.Get(id!)?.Finished != true; ++i) await Task.Delay(20);
            var task = TaskStore.Get(id!);
            Assert.NotNull(task);
            Assert.True(task!.Finished && task.Success, task.Log.ToString());
            Assert.Equal(expected, Path.GetFileName(Assert.Single(Directory.GetFiles(Mods.InstanceModsDir(instance), "*.jar"))));
        }
        finally { Utils.SetRoot(savedRoot); Config.CONFIG.Update(savedConfig); Directory.Delete(root, true); }
    }
}
