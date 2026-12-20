using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class ModUpdateTransferTests
{
    private static byte[] Jar(string version)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("version", CompressionLevel.NoCompression).Open()))
            writer.Write(version);
        return data.ToArray();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void SameFilenameAndSizeAreNotProofOfAnUpdate(bool verifiedCacheHit, bool offline)
    {
        string root = Directory.CreateTempSubdirectory("tipcl-mod-transfer-").FullName;
        try
        {
            var instance = new Instance("audit") { path = root };
            string file = Path.Combine(root, "current.jar");
            byte[] before = Jar("old");
            byte[] after = Jar("new");
            Assert.Equal(before.Length, after.Length);
            File.WriteAllBytes(file, before);
            File.WriteAllBytes(file + ".part", before.Take(before.Length / 2).ToArray());
            int requests = 0;
            bool ranged = false;
            using var net = TestNetworkIsolation.Fake(req =>
            {
                requests++;
                ranged |= req.Headers.Range != null;
                return new(offline ? HttpStatusCode.NotFound : HttpStatusCode.OK)
                    { Content = new ByteArrayContent(after) };
            });
            var row = PyDict.Of("url", "https://fixture.invalid/current.jar", "filename", "current.jar",
                "filename_new", "current.jar", "size", (long)after.Length,
                "sha1", verifiedCacheHit ? Utils.Sha1File(file) : "");
            var dm = new DownloadManager(1);
            if (offline)
                Assert.Throws<DownloadError>(() => ModUpdate.ApplyUpdate(instance, row, dm, root));
            else
                Assert.Equal("current.jar", ModUpdate.ApplyUpdate(instance, row, dm, root));
            Assert.Equal(!verifiedCacheHit, requests > 0);
            Assert.False(ranged);
            Assert.Equal(verifiedCacheHit || offline ? before : after, File.ReadAllBytes(file));
        }
        finally { Directory.Delete(root, true); }
    }
}
