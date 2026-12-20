using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionCopyPublishTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedCopyDoesNotPublishAPartialVersionAndCanBeRetried(bool lockedFile)
    {
        using var home = new TestHome();
        var instance = new Instance("copy-instance");
        instance.Create();
        string versions = instance.VersionsDir();
        string source = Directory.CreateDirectory(Path.Combine(versions, "source")).FullName;
        string original = Path.Combine(source, "source.json");
        string extra = Path.Combine(source, lockedFile ? "data.txt" : "copy.json");
        File.WriteAllText(original, "{\"id\":\"source\"}");
        File.WriteAllText(extra, "independent file");
        using (var held = lockedFile ? new FileStream(extra, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
            Assert.ThrowsAny<IOException>(() => VersionOps.CopyVersion(instance, "source", "copy"));
        Assert.Equal("independent file", File.ReadAllText(extra));
        Assert.Equal("{\"id\":\"source\"}", File.ReadAllText(original));
        Assert.Equal(new[] { source }, Directory.GetDirectories(versions));
        File.Delete(extra);
        Assert.Equal("copy", VersionOps.CopyVersion(instance, "source", "copy"));
        Assert.Equal("copy", Assert.IsType<PyDict>(instance.VersionJson("copy"))["id"]);
        Assert.Equal("source", Assert.IsType<PyDict>(instance.VersionJson("source"))["id"]);
    }
}
