using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class ModUpdateLocationTests
{
    [Theory]
    [InlineData("isolated")]
    [InlineData("shared")]
    [InlineData("override")]
    public void CheckAndApplyUseSameModsFolder(string mode)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-mod-update-").FullName;
        try
        {
            var instance = new Instance("audit") { path = root };
            string version = Path.Combine(root, "versions", "fabric-test");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, "fabric-test.json"), "{}");
            File.WriteAllText(Path.Combine(version, "tipcl.json"),
                mode == "shared" ? """{"isolation":"none"}""" : """{"isolation":"all"}""");
            string shared = Directory.CreateDirectory(Path.Combine(root, "mods")).FullName;
            string isolated = Directory.CreateDirectory(Path.Combine(version, "mods")).FullName;
            string? explicitDir = mode == "override" ? Directory.CreateDirectory(Path.Combine(root, "custom")).FullName : null;
            string active = explicitDir ?? (mode == "isolated" ? isolated : shared);
            string other = mode == "shared" ? isolated : shared;
            string old = Path.Combine(active, "old.jar"), untouched = Path.Combine(other, "old.jar");
            File.WriteAllBytes(old, Encoding.ASCII.GetBytes("PK-old-version-active"));
            File.WriteAllText(untouched, "other-version");
            byte[] replacement = Encoding.ASCII.GetBytes("PK-updated-version-contents");
            string expectedLookup = "/version_file/" + Utils.Sha1File(old);
            using var net = TestNetworkIsolation.Fake(request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith(expectedLookup, StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent("""{"id":"old","project_id":"mod"}""") };
                if (path.EndsWith("/project/mod/version", StringComparison.Ordinal))
                    return new(HttpStatusCode.OK) { Content = new StringContent("""[{"id":"new","files":[{"filename":"new.jar","url":"https://fixture.invalid/new.jar","size":27}]}]""") };
                if (path == "/new.jar")
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(replacement) };
                return new(HttpStatusCode.NotFound);
            });
            var dm = new DownloadManager(1);
            var row = Assert.IsType<PyDict>(Assert.Single(ModUpdate.CheckUpdates(instance, dm, explicitDir, "1.20", "fabric")));
            Assert.Equal("new.jar", ModUpdate.ApplyUpdate(instance, row, dm, explicitDir));
            Assert.Equal(replacement, File.ReadAllBytes(Path.Combine(active, "new.jar")));
            Assert.False(File.Exists(old));
            Assert.Equal("other-version", File.ReadAllText(untouched));
            Assert.False(File.Exists(Path.Combine(other, "new.jar")));
        }
        finally { Directory.Delete(root, true); }
    }
}
