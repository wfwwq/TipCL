using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class VersionCopyPublishTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedCopyLeavesTheVersionNameFreeForRetry(bool lockedFile)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("copy-test") { path = home };
            string versions = instance.VersionsDir();
            string source = Directory.CreateDirectory(Path.Combine(versions, "source")).FullName;
            string manifest = Path.Combine(source, "source.json");
            string extra = Path.Combine(source, lockedFile ? "data.txt" : "copy.json");
            File.WriteAllText(manifest, "{\"id\":\"source\"}");
            File.WriteAllText(extra, "independent file");
            using (var held = lockedFile ? File.Open(extra, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
                Assert.ThrowsAny<IOException>(() => VersionOps.CopyVersion(instance, "source", "copy"));
            Assert.Equal("independent file", File.ReadAllText(extra));
            Assert.Equal("{\"id\":\"source\"}", File.ReadAllText(manifest));
            Assert.Equal(new[] { source }, Directory.GetDirectories(versions));
            File.Delete(extra);

            Assert.Equal("copy", VersionOps.CopyVersion(instance, "source", "copy"));
            Assert.Equal("copy", Assert.IsType<PyDict>(instance.VersionJson("copy"))["id"]);
            Assert.Equal("source", Assert.IsType<PyDict>(instance.VersionJson("source"))["id"]);
            Assert.Empty(Directory.GetDirectories(versions, ".tipcl-copy-*"));
        }
        finally { Directory.Delete(home, true); }
    }
}
