using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class CurseForgeLoaderSelectionTests
{
    [Theory]
    [InlineData("fOrGe", "Forge")]
    [InlineData("neoforge", "NeoForge")]
    public void InstallPicksExactLoaderForModAndRequiredDependency(string requested, string expected)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-cf-loader-").FullName;
        try
        {
            var instance = new Instance("audit") { path = root };
            string mods = Path.Combine(root, "mods");
            using var net = TestNetworkIsolation.Fake(request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/mods/101") || path.EndsWith("/mods/102"))
                {
                    bool top = path.EndsWith("/101");
                    int project = top ? 101 : 102;
                    object FileRow(string label, int id) => new
                    {
                        id, fileName = $"{project}-{label}.jar",
                        gameVersions = new[] { "1.20.1", label },
                        downloadUrl = $"https://fixture.invalid/{project}-{label}.jar",
                        dependencies = top ? new[] { new { modId = 102, relationType = 3 } } : Array.Empty<object>()
                    };
                    object detail = new { data = new { id = project, name = $"mod{project}",
                        latestFiles = new[] { FileRow("NeoForge", project * 100 + 1), FileRow("Forge", project * 100 + 2) } } };
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(detail)) };
                }
                if (!path.EndsWith(".jar", StringComparison.Ordinal)) return new(HttpStatusCode.NotFound);
                using var buffer = new MemoryStream();
                using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
                using (var writer = new StreamWriter(archive.CreateEntry("fixture.txt").Open())) writer.Write(path);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(buffer.ToArray()) };
            });
            Mods.InstallCurseforgeMod(new DownloadManager(1), 101L, instance, "1.20.1", requested, mods_dir: mods);
            string[] jars = Directory.GetFiles(mods, "*.jar");
            Assert.Equal(2, jars.Length);
            foreach (int project in new[] { 101, 102 })
            {
                string filename = $"{project}-{expected}.jar";
                using var archive = ZipFile.OpenRead(Path.Combine(mods, filename));
                using var reader = new StreamReader(archive.GetEntry("fixture.txt")!.Open());
                Assert.Equal("/" + filename, reader.ReadToEnd());
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
