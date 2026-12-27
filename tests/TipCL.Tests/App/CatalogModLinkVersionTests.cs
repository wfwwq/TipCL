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
    [InlineData("", "fabric.jar", "Named profile")]
    [InlineData("1.21", "fabric.jar", "Named profile")]
    [InlineData("1.20", "older-fabric.jar", "Named profile")]
    [InlineData("1.21", "fabric.jar", "Named profile", true)]
    [InlineData("", "fabric.jar", "Child profile", true)]
    public async Task PasteLinkInstallsTheVersionSelectedInTheCatalog(string gameVersion, string expected, string? installedProfile = null, bool catalogItem = false)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-mod-url-").FullName;
        string savedRoot = Utils.ROOT;
        var savedConfig = Config.CONFIG.data.Copy();
        try
        {
            Utils.SetRoot(Path.Combine(root, "home"));
            Config.CONFIG.Set("instances_dir", Path.Combine(root, "game"));
            var instance = Instances.CreateUniqueInstance("chosen");
            if (installedProfile != null)
            {
                instance.SetMeta("mc_version", "1.20");
                foreach (var (profileId, mc, loader) in new[] { ("00-forge", "1.20", "net.minecraftforge:forge:1.20-47"), ("Named profile", "1.21", "net.fabricmc:fabric-loader:0.16.9") })
                {
                    string folder = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), profileId)).FullName;
                    Utils.WriteJson(Path.Combine(folder, profileId + ".json"), PyDict.Of("id", profileId, "inheritsFrom", mc, "libraries", Py.L(PyDict.Of("name", loader))));
                }
                if (installedProfile == "Child profile")
                {
                    string folder = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), installedProfile)).FullName;
                    Utils.WriteJson(Path.Combine(folder, installedProfile + ".json"), PyDict.Of("id", installedProfile, "inheritsFrom", "Named profile"));
                }
                VersionSettings.Save(instance, installedProfile, PyDict.Of("isolation", "all"));
            }
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true)) zip.CreateEntry("fixture");
            byte[] jar = stream.ToArray();
            PyDict FileRow(long id, string version, string name, string loader = "Forge") => PyDict.Of("id", id, "fileName", name,
                "fileLength", jar.LongLength, "downloadUrl", "https://fixture.invalid/" + name, "gameVersions", Py.L(version, loader));
            var project = PyDict.Of("id", 100L, "name", "Fixture", "slug", "fixture", "classId", 6L,
                "latestFiles", Py.L(FileRow(201L, "1.20", "older.jar"), FileRow(202L, "1.21", "selected.jar"),
                    FileRow(203L, "1.21", "fabric.jar", "Fabric"), FileRow(204L, "1.20", "older-fabric.jar", "Fabric")));
            using var transport = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith(".jar", StringComparison.Ordinal)) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(jar) };
                object? data = path.EndsWith("/mods/search", StringComparison.Ordinal) ? Py.L(project)
                    : path.EndsWith("/mods/100", StringComparison.Ordinal) ? project : null;
                return data == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
            });
            const string url = "https://www.curseforge.com/minecraft/mc-mods/fixture";
            var extra = catalogItem ? PyDict.Of("source", "CurseForge", "slug", "fixture", "id", 100L) : PyDict.Of("url", url);
            extra["game_version"] = gameVersion;
            extra["version"] = installedProfile;
            string? id = await InProcessApi.Instance.CallAsync<string>("install_mod", PyDict.Of("name", catalogItem ? "Fixture" : url, "instance", instance.name, "extra", extra));
            for (int i = 0; i < 300 && TaskStore.Get(id!)?.Finished != true; ++i) await Task.Delay(20);
            var task = TaskStore.Get(id!);
            Assert.NotNull(task);
            Assert.True(task!.Finished && task.Success, task.Log.ToString());
            Assert.Equal(expected, Path.GetFileName(Assert.Single(Directory.GetFiles(installedProfile == null ? Mods.InstanceModsDir(instance) : VersionSettings.ModsDir(instance, installedProfile), "*.jar"))));
        }
        finally { Utils.SetRoot(savedRoot); Config.CONFIG.Update(savedConfig); Directory.Delete(root, true); }
    }
}
