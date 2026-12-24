using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class DirectLinkReplacementTests
{
    [Theory]
    [InlineData("mod", false)]
    [InlineData("mod", true)]
    [InlineData("content", false)]
    [InlineData("content", true)]
    public void ExplicitDirectLinkWithSameFilenameDoesNotReuseAnUnrelatedDownload(string kind, bool unavailable)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-direct-replacement-").FullName;
        try
        {
            var inst = new Instance("test") { path = root };
            string name = kind == "mod" ? "choice.jar" : "choice.zip";
            byte[] FileFor(string value)
            {
                using var data = new MemoryStream();
                using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
                using (var w = new StreamWriter(zip.CreateEntry("choice.txt").Open())) w.Write(value);
                return data.ToArray();
            }
            byte[] first = FileFor("A"), second = FileFor("B");
            Assert.Equal(first.Length, second.Length);
            int secondRequests = 0;
            using var http = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path == "/a/" + name) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(first) };
                if (path == "/b/" + name)
                {
                    secondRequests++;
                    if (!unavailable) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(second) };
                }
                return new(HttpStatusCode.NotFound);
            });
            var dm = new DownloadManager(1);
            void Install(string project)
            {
                string url = "https://fixture.invalid/" + project + "/" + name;
                if (kind == "mod") Mods.InstallModFromSource(dm, url, inst);
                else Mods.InstallContentFromSource(dm, inst, "resourcepacks", PyDict.Of("url", url));
            }
            string dest = Path.Combine(root, kind == "mod" ? "mods" : "resourcepacks", name);
            Install("a");
            Assert.Equal(first, File.ReadAllBytes(dest));
            if (unavailable)
            {
                Assert.Throws<DownloadError>(() => Install("b"));
                Assert.Equal(first, File.ReadAllBytes(dest));
            }
            else
            {
                Install("b");
                Assert.Equal(second, File.ReadAllBytes(dest));
            }
            Assert.True(secondRequests > 0);
        }
        finally { Directory.Delete(root, true); }
    }
}
