using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class DownloadBatchIdentityTests
{
    [Theory]
    [InlineData("size")]
    [InlineData("sha1")]
    [InlineData("sha512")]
    [InlineData("matching")]
    [InlineData("complementary")]
    [InlineData("empty-first")]
    public void SameDestinationOnlyMergesCompatibleDownloadRequirements(string mode)
    {
        var root = Directory.CreateTempSubdirectory("tipcl-batch-collision-");
        try
        {
            string dest = Path.Combine(root.FullName, "shared.bin");
            byte[] before = Encoding.UTF8.GetBytes("preserve previously installed file");
            byte[] first = Encoding.UTF8.GetBytes("first library release from manifest");
            byte[] second = Encoding.UTF8.GetBytes("other library release from manifest");
            if (mode == "empty-first") before = (byte[])second.Clone();
            File.WriteAllBytes(dest, before);
            string sha1 = Utils.Sha1Bytes(first);
            File.WriteAllBytes(Path.Combine(root.FullName, "sample"), first);
            string sha512 = Utils.Sha512File(Path.Combine(root.FullName, "sample"));
            File.WriteAllBytes(Path.Combine(root.FullName, "sample"), second);
            string other512 = Utils.Sha512File(Path.Combine(root.FullName, "sample"));
            int reads = 0;
            using var http = TestNetworkIsolation.Fake(req => {
                reads++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(first) };
            });
            var a = new DownloadTask("https://fixture.invalid/first", dest, mode == "complementary" ? null : mode == "empty-first" ? "" : sha1,
                first.LongLength, mode == "complementary" ? null : mode == "empty-first" ? "" : sha512);
            var b = new DownloadTask("https://fixture.invalid/second", dest, mode == "sha1" ? Utils.Sha1Bytes(second) : sha1.ToUpperInvariant(),
                mode == "size" ? first.LongLength + 1 : first.LongLength, mode == "sha512" ? other512 : sha512.ToUpperInvariant());
            var manager = new DownloadManager(1);
            if (mode is "matching" or "complementary" or "empty-first")
            {
                manager.DownloadAll(new[] { a, b });
                Assert.Equal(1, reads);
                Assert.Equal(first, File.ReadAllBytes(dest));
            }
            else
            {
                Assert.Throws<DownloadError>(() => manager.DownloadAll(new[] { a, b }));
                Assert.Equal(0, reads);
                Assert.Equal(before, File.ReadAllBytes(dest));
            }
        }
        finally { root.Delete(true); }
    }
}
