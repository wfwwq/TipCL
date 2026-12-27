using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CurseForgeModFileLinkTests
{
    [Theory]
    [InlineData("normal-page")]
    [InlineData("download-page")]
    [InlineData("download-file")]
    [InlineData("old-page")]
    [InlineData("wrong-result")]
    public void ExactCurseForgeFileLinksDoNotRequireAnHtmlProjectId(string mode)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-cf-file-link-").FullName;
        try
        {
            var inst = new Instance("test") { path = root };
            using var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry("release.txt").Open())) writer.Write("selected");
            byte[] archive = data.ToArray();
            var project = PyDict.Of("slug", mode == "wrong-result" ? "other" : "spring", "id", 101L, "classId", 6L);
            var file = PyDict.Of("id", 9001L, "modId", 101L, "fileName", "spring.jar",
                "fileLength", archive.LongLength, "downloadUrl", "https://fixture.invalid/spring.jar");
            var latest = file.Copy();
            latest["id"] = 9999L;
            latest["fileName"] = "latest.jar";
            string link = "https://www.curseforge.com/minecraft/mc-mods/spring/" + (mode.StartsWith("download", StringComparison.Ordinal)
                ? "download/9001" + (mode == "download-file" ? "/file" : "") : "files/9001");
            int transfers = 0, pageReads = 0;
            using var network = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path == "/minecraft/mc-mods/spring/files/9001")
                {
                    pageReads++;
                    return new(HttpStatusCode.OK) { Content = new StringContent(mode == "old-page" ? "<html>projectID=101</html>" : "<html>Spring file 9001</html>") };
                }
                if (path.EndsWith("/spring.jar", StringComparison.Ordinal) || path.EndsWith("/mods/101/files/9001/download", StringComparison.Ordinal))
                {
                    transfers++;
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
                }
                object? body = path.EndsWith("/mods/search", StringComparison.Ordinal)
                    ? PyDict.Of("data", mode == "old-page" ? Py.L() : Py.L(project))
                    : path.EndsWith("/mods/101", StringComparison.Ordinal) ? PyDict.Of("data", PyDict.Of("id", 101L, "latestFiles", Py.L(latest)))
                    : path.EndsWith("/mods/101/files/9001", StringComparison.Ordinal) ? PyDict.Of("data", file) : null;
                return body == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(body)) };
            });
            PyDict Install() => Mods.InstallModFromSource(new DownloadManager(1), link, inst);
            if (mode == "wrong-result")
            {
                Assert.Throws<ModError>(() => Install());
                Assert.Equal(0, transfers);
                return;
            }
            string name = mode == "old-page" ? "mod-101-9001.jar" : "spring.jar";
            Assert.Equal(name, Assert.Single(Py.ListOr(Install()["files"])));
            Assert.Equal(archive, File.ReadAllBytes(Path.Combine(root, "mods", name)));
            if (mode == "old-page") Assert.True(pageReads > 0);
            else Assert.Equal(0, pageReads);
        }
        finally { Directory.Delete(root, true); }
    }
}
