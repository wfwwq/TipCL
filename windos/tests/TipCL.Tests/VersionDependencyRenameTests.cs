using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class VersionDependencyRenameTests
{
    private static void PutVersion(Instance instance, string id, PyDict manifest)
    {
        string dir = Path.Combine(instance.VersionsDir(), id);
        Directory.CreateDirectory(dir);
        manifest["id"] = id;
        Utils.WriteJson(Path.Combine(dir, id + ".json"), manifest);
        File.WriteAllText(Path.Combine(dir, id + ".jar"), id + " jar");
    }

    [Theory]
    [InlineData("inheritsFrom")]
    [InlineData("jar")]
    public void RenameRejectsARequiredParentAndPreservesBothVersions(string reference)
    {
        using var home = new TestHome();
        var instance = new Instance("dependency-rename");
        instance.Create();
        PutVersion(instance, "parent", new PyDict());
        PutVersion(instance, "child", PyDict.Of(reference, "parent"));
        string parentJson = Path.Combine(instance.VersionsDir(), "parent", "parent.json");
        string childJson = Path.Combine(instance.VersionsDir(), "child", "child.json");
        byte[] parentBytes = File.ReadAllBytes(parentJson);
        byte[] childBytes = File.ReadAllBytes(childJson);
        var error = Assert.Throws<VersionOpError>(() => VersionOps.RenameVersion(instance, "parent", "renamed"));
        Assert.Contains("child", error.Message);
        Assert.Equal(parentBytes, File.ReadAllBytes(parentJson));
        Assert.Equal(childBytes, File.ReadAllBytes(childJson));
        Assert.Equal("parent jar", File.ReadAllText(Path.Combine(instance.VersionsDir(), "parent", "parent.jar")));
        Assert.False(Directory.Exists(Path.Combine(instance.VersionsDir(), "renamed")));
        Assert.Empty(Directory.GetDirectories(instance.VersionsDir(), ".tipcl-*"));
    }

    [Fact]
    public void CopyKeepsTheOriginalParentAvailable()
    {
        using var home = new TestHome();
        var instance = new Instance("dependency-copy");
        instance.Create();
        PutVersion(instance, "parent", new PyDict());
        PutVersion(instance, "child", PyDict.Of("inheritsFrom", "parent"));
        Assert.Equal("copy", VersionOps.CopyVersion(instance, "parent", "copy"));
        Assert.True(instance.HasVersion("parent"));
        Assert.Equal("copy", Assert.IsType<PyDict>(instance.VersionJson("copy"))["id"]);
        Assert.Equal("parent", Assert.IsType<PyDict>(instance.VersionJson("child"))["inheritsFrom"]);
    }

    [Fact]
    public void RenameAnUnreferencedVersionStillSucceeds()
    {
        using var home = new TestHome();
        var instance = new Instance("independent-rename");
        instance.Create();
        PutVersion(instance, "parent", new PyDict());
        PutVersion(instance, "child", PyDict.Of("inheritsFrom", "other"));
        Assert.Equal("renamed", VersionOps.RenameVersion(instance, "parent", "renamed"));
        Assert.False(instance.HasVersion("parent"));
        Assert.Equal("renamed", Assert.IsType<PyDict>(instance.VersionJson("renamed"))["id"]);
        Assert.Equal("other", Assert.IsType<PyDict>(instance.VersionJson("child"))["inheritsFrom"]);
    }

    [Fact]
    public void RenameToTheSameIdRemainsANoOp()
    {
        using var home = new TestHome();
        var instance = new Instance("noop-rename");
        instance.Create();
        PutVersion(instance, "parent", new PyDict());
        PutVersion(instance, "child", PyDict.Of("jar", "parent"));
        Assert.Equal("parent", VersionOps.RenameVersion(instance, "parent", "parent"));
        Assert.True(instance.HasVersion("parent"));
    }
}
