using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class ModLinkKindTests
{
    [Theory]
    [InlineData("")]
    [InlineData("/files/9101")]
    public void PastingPackIntoModInstallerLeavesModsAlone(string suffix)
    {
        string dir = Directory.CreateTempSubdirectory("tipcl-link-kind-").FullName;
        try
        {
            var inst = new Instance("fixture") { path = dir };
            string mods = Directory.CreateDirectory(Path.Combine(dir, "mods")).FullName;
            string existing = Path.Combine(mods, "previous.jar");
            File.WriteAllText(existing, "unchanged");
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true)) zip.CreateEntry("manifest.json");
            byte[] pack = stream.ToArray();
            var file = PyDict.Of("id", 9101L, "fileName", "unrelated.jar", "fileLength", pack.LongLength, "downloadUrl", "https://fixture.invalid/mod.jar");
            var mod = PyDict.Of("id", 101L, "name", "Different project", "slug", "same", "classId", 6L, "latestFiles", Py.L(file));
            int requests = 0;
            using var transport = TestNetworkIsolation.Fake(req =>
            {
                ++requests;
                string path = req.RequestUri!.AbsolutePath;
                if (path.EndsWith("/modpacks/same/files/9101")) return new(HttpStatusCode.OK) { Content = new StringContent("projectID=101") };
                object? data = path.EndsWith("/mods/search") ? Py.L(mod) : path.EndsWith("/mods/101") ? mod : null;
                return new(HttpStatusCode.OK) { Content = data == null ? new ByteArrayContent(pack) : new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
            });
            Assert.Throws<ModError>(() => Mods.InstallModFromSource(new DownloadManager(1),
                "https://www.curseforge.com/minecraft/modpacks/same" + suffix, inst, mods_dir: mods));
            Assert.Equal(0, requests);
            Assert.Equal(existing, Assert.Single(Directory.GetFiles(mods)));
            Assert.Equal("unchanged", File.ReadAllText(existing));
        }
        finally { Directory.Delete(dir, true); }
    }
}
