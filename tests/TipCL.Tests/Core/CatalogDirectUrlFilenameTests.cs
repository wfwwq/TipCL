using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CatalogDirectUrlFilenameTests
{
    [Theory]
    [InlineData("mod", "spring.jar?ref=campaign/season", "spring.jar")]
    [InlineData("mod", "spring.jar#download", "spring.jar")]
    [InlineData("mod", "spring.jar?download=1", "spring.jar")]
    [InlineData("content", "spring.zip?ref=campaign/season", "spring.zip")]
    [InlineData("content", "spring.zip#download", "spring.zip")]
    [InlineData("content", "spring.zip?download=1", "spring.zip")]
    [InlineData("content", "?download=1", "pack.zip")]
    [InlineData("content", "download?release=123", "download.zip")]
    [InlineData("content", "pack.v1.2", "pack.v1.2.zip")]
    [InlineData("content", "pack.ZIP", "pack.ZIP")]
    [InlineData("content", "pack.JAR", "pack.JAR")]
    public void DirectInstallNamesTheFileFromItsUrlPath(string kind, string suffix, string filename)
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-direct-name-").FullName;
        try
        {
            var inst = new Instance("test") { path = dir };
            var dm = new DownloadManager(1);
            string url = "https://fixture.invalid/files/" + suffix;
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry("fixture.txt").Open())) writer.Write("spring");
            byte[] bytes = stream.ToArray();
            using var http = TestNetworkIsolation.Fake(req => req.RequestUri!.Host == "fixture.invalid"
                ? new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) } : new(HttpStatusCode.NotFound));
            var result = kind == "mod" ? Mods.InstallModFromSource(dm, url, inst)
                : Mods.InstallContentFromSource(dm, inst, "resourcepacks", PyDict.Of("url", url));
            Assert.Equal(filename, Assert.Single(Py.ListOr(result["files"])));
            string dest = kind == "mod" ? Path.Combine(dir, "mods") : Mods.ContentDir(inst, "resourcepacks");
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(dest, filename)));
            Assert.Single(Directory.GetFiles(dest));
            if (kind == "content") Assert.Equal(filename, Path.GetFileName(Assert.Single(Mods.ListContentFiles(inst, "resourcepacks"))));
        }
        finally { Directory.Delete(dir, true); }
    }
}
