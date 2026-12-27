using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class CurseForgeUpdateDigestTests
{
    [Theory]
    [InlineData("stale-mirror")]
    [InlineData("cached")]
    [InlineData("valid")]
    [InlineData("absent")]
    public void CheckAndApplyHonorPublishedFileIdentity(string mode)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-cf-update-");
        try
        {
            var inst = new Instance("fixture") { path = home.FullName };
            string dir = Directory.CreateDirectory(Path.Combine(home.FullName, "mods")).FullName;
            string old = Path.Combine(dir, "current.jar");
            byte[] good = Encoding.ASCII.GetBytes("PK-expected updated fixture bytes");
            byte[] stale = (byte[])good.Clone(); stale[4]++;
            File.WriteAllBytes(old, stale);
            string sha1 = Utils.Sha1Bytes(good);
            int gets = 0;
            using var net = TestNetworkIsolation.Fake(req =>
            {
                string path = req.RequestUri!.AbsolutePath;
                object data;
                if (path.EndsWith("/fingerprints", StringComparison.Ordinal))
                    data = PyDict.Of("exactMatches", Py.L(PyDict.Of("id", 101L, "file", PyDict.Of("id", 1000L, "modId", 101L))));
                else if (path.EndsWith("/mods/101/files", StringComparison.Ordinal))
                    data = Py.L(PyDict.Of("id", 2000L, "fileName", "new.jar", "downloadUrl", "https://fixture.invalid/new.jar",
                        "fileLength", good.LongLength, "hashes", mode == "absent" ? Py.L() : Py.L(PyDict.Of("algo", 1L, "value", sha1))));
                else if (path == "/new.jar")
                {
                    gets++;
                    if (mode == "cached") return new(HttpStatusCode.NotFound);
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(mode == "stale-mirror" ? stale : good) };
                }
                else return new(HttpStatusCode.NotFound);
                return new(HttpStatusCode.OK) { Content = new StringContent(PyJson.Dumps(PyDict.Of("data", data))) };
            });
            var dm = new DownloadManager(1);
            var row = Assert.IsType<PyDict>(Assert.Single(ModUpdate.CheckUpdates(inst, dm, dir, "1.20", "fabric")));
            string dest = Path.Combine(dir, "new.jar");
            if (mode == "cached") File.WriteAllBytes(dest, good);
            if (mode == "stale-mirror")
            {
                Assert.Throws<DownloadError>(() => ModUpdate.ApplyUpdate(inst, row, dm, dir));
                Assert.Equal(stale, File.ReadAllBytes(old));
                Assert.False(File.Exists(dest));
            }
            else
            {
                Assert.Equal("new.jar", ModUpdate.ApplyUpdate(inst, row, dm, dir));
                Assert.Equal(good, File.ReadAllBytes(dest));
                Assert.False(File.Exists(old));
                Assert.Equal(mode == "cached", gets == 0);
            }
        }
        finally { home.Delete(true); }
    }
}
