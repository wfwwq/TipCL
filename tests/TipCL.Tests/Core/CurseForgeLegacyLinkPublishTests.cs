using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CurseForgeLegacyLinkPublishTests
{
    [Theory]
    [InlineData("folder")]
    [InlineData("cancel")]
    [InlineData("offline")]
    [InlineData("cache")]
    [InlineData("fresh")]
    public void LegacyMirrorsNeverDeleteAnExistingDestination(string mode)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-cf-legacy-").FullName;
        try
        {
            var inst = new Instance("test") { path = root };
            string mods = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string dest = Path.Combine(mods, "mod-101-9101.jar");
            using var archive = new MemoryStream();
            using (var jar = new ZipArchive(archive, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(jar.CreateEntry("fixture").Open())) writer.Write("archive");
            byte[] bytes = archive.ToArray();
            if (mode == "folder") { Directory.CreateDirectory(dest); File.WriteAllText(Path.Combine(dest, "notes.txt"), "keep"); }
            if (mode == "cancel" || mode == "cache") File.WriteAllBytes(dest, bytes);
            if (mode == "offline") File.WriteAllText(dest, "partial");
            bool cancel = false;
            int gets = 0;
            using var network = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith("/mods/search", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[]}") };
                if (path == "/minecraft/mc-mods/spring/files/9101")
                    return new(HttpStatusCode.OK) { Content = new StringContent("<html>projectID=101</html>") };
                if (path.EndsWith("/files/9101/download", StringComparison.Ordinal))
                {
                    gets++;
                    return mode == "offline" ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
                }
                return new(HttpStatusCode.NotFound);
            });
            var dm = new DownloadManager(1, cancel: () => cancel);
            PyDict Install() => Mods.InstallModFromSource(dm, "https://www.curseforge.com/minecraft/mc-mods/spring/files/9101", inst,
                on_progress: (_, _, _) => cancel = mode == "cancel");
            if (mode == "cache" || mode == "fresh")
            {
                Install();
                Assert.Equal(bytes, File.ReadAllBytes(dest));
                Assert.Equal(mode == "fresh", gets > 0);
            }
            else
            {
                Assert.NotNull(Record.Exception(() => Install()));
                if (mode == "folder") Assert.Equal("keep", File.ReadAllText(Path.Combine(dest, "notes.txt")));
                if (mode == "cancel") Assert.Equal(bytes, File.ReadAllBytes(dest));
                if (mode == "offline") Assert.Equal("partial", File.ReadAllText(dest));
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
