using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class ModrinthVersionLinkTests
{
    [Theory]
    [InlineData("/version/vOld0123", null, "old")]
    [InlineData("/version/1.0%2Bbuild.1?ref=list#files", null, "old")]
    [InlineData("/version/removed", null, "missing")]
    [InlineData("", null, "new")]
    [InlineData("/versions", null, "new")]
    [InlineData("/version/vOld0123", "vNew4567", "new")]
    public void InstallingAPastedReleaseLinkUsesThatProjectRelease(string suffix, string? explicitId, string expected)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-release-link-").FullName;
        try
        {
            var inst = new Instance("test") { path = root };
            int files = 0;
            byte[] Jar(string name)
            {
                using var stream = new MemoryStream();
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                using (var w = new StreamWriter(zip.CreateEntry("release.txt").Open())) w.Write(name);
                return stream.ToArray();
            }
            PyDict Version(string name) => PyDict.Of("id", name == "old" ? "vOld0123" : "vNew4567", "project_id", "project",
                "version_number", name == "old" ? "1.0+build.1" : "2.0", "files",
                Py.L(PyDict.Of("primary", true, "filename", name + ".jar", "size", (long)Jar(name).Length, "url", "https://fixture.invalid/" + name + ".jar")));
            using var network = TestNetworkIsolation.Fake(req =>
            {
                string path = Uri.UnescapeDataString(req.RequestUri!.AbsolutePath);
                if (path == "/old.jar" || path == "/new.jar")
                {
                    files++;
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Jar(Path.GetFileNameWithoutExtension(path))) };
                }
                object? body = path.EndsWith("/project/spring/version", StringComparison.Ordinal) ? Py.L(Version("new"), Version("old"))
                    : path.EndsWith("/project/spring/version/vOld0123", StringComparison.Ordinal) || path.EndsWith("/project/spring/version/1.0+build.1", StringComparison.Ordinal)
                        ? Version("old") : path.EndsWith("/version/vNew4567", StringComparison.Ordinal) ? Version("new") : null;
                return body == null ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(body)) };
            });
            string url = "https://modrinth.com/mod/spring" + suffix;
            PyDict Install() => Mods.InstallModFromSource(new DownloadManager(1), url, inst, "1.20.1", "fabric", version_id: explicitId);
            if (expected == "missing")
            {
                Assert.Throws<ModError>(() => Install());
                Assert.Equal(0, files);
                Assert.Empty(Directory.GetFiles(Path.Combine(inst.path, "mods"), "*.jar"));
            }
            else
            {
                Assert.Equal(expected + ".jar", Assert.Single(Py.ListOr(Install()["files"])));
                string file = Assert.Single(Directory.GetFiles(Path.Combine(inst.path, "mods"), "*.jar"));
                using var archive = ZipFile.OpenRead(file);
                using var reader = new StreamReader(archive.GetEntry("release.txt")!.Open());
                Assert.Equal(expected, reader.ReadToEnd());
            }
        }
        finally { Directory.Delete(root, true); }
    }
}
