using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class CurseForgeUpdateSelectionTests
{
    [Theory]
    [InlineData("fOrGe", "forge.jar")]
    [InlineData("NeoForge", "neoforge.jar")]
    [InlineData("", "neoforge.jar")]
    public void CheckUpdatesUsesTheInstanceLoaderForCurseForgeFiles(string loader, string expected)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-cf-check-").FullName;
        try
        {
            var inst = new Instance("fixture") { path = root };
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            using (var jar = ZipFile.Open(Path.Combine(mods, "installed.jar"), ZipArchiveMode.Create))
                jar.CreateEntry("fixture.txt");
            using var fake = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                object data;
                if (path.EndsWith("/fingerprints")) data = new { exactMatches = new[] { new { id = 789, file = new { id = 100, modId = 789, fileName = "installed.jar" } } } };
                else if (path.EndsWith("/mods/789/files"))
                {
                    var forge = new { id = 200, fileName = "forge.jar", gameVersions = new[] { "1.20.1", "Forge" } };
                    var neo = new { id = 300, fileName = "neoforge.jar", gameVersions = new[] { "1.20.1", "NeoForge" } };
                    string query = req.RequestUri.Query;
                    data = query.Contains("modLoaderType=1") ? new[] { forge } :
                        query.Contains("modLoaderType=6") ? new[] { neo } : new[] { neo, forge };
                }
                else return new(HttpStatusCode.NotFound);
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data })) };
            });
            var updates = ModUpdate.CheckUpdates(inst, new DownloadManager(1), mods_path: mods, mc_version: "1.20.1", loader: loader);
            var result = Assert.IsType<PyDict>(Assert.Single(updates));
            Assert.Equal(expected, Py.S(result["filename_new"]));
        }
        finally { Directory.Delete(root, true); }
    }
}
