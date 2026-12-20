using System;
using System.IO;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class VersionRenamePublishTests
{
    private sealed class LocalDir : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Dir, true);
    }

    [Fact]
    public void LockedSourceLeavesNoPartialNameAndRetryRetainsVersionPreferences()
    {
        using var home = new LocalDir();
        var instance = new Instance("rename-instance") { path = home.Dir };
        string versions = instance.VersionsDir();
        string source = Directory.CreateDirectory(Path.Combine(versions, "original")).FullName;
        File.WriteAllText(Path.Combine(source, "original.json"), "{\"id\":\"original\"}");
        string data = Path.Combine(source, "data.txt");
        File.WriteAllText(data, "important content");
        VersionSettings.Save(instance, "original", PyDict.Of("hidden", true, "memory_mb", 3584L));
        using (var held = new FileStream(data, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => VersionOps.RenameVersion(instance, "original", "renamed"));
        Assert.Equal(new[] { source }, Directory.GetDirectories(versions));
        Assert.True(Py.Truthy(VersionSettings.Load(instance, "original")["hidden"]));
        Assert.Equal("renamed", VersionOps.RenameVersion(instance, "original", "renamed"));
        Assert.False(Directory.Exists(source));
        Assert.Equal("important content", File.ReadAllText(Path.Combine(versions, "renamed", "data.txt")));
        Assert.True(Py.Truthy(VersionSettings.Load(instance, "renamed")["hidden"]));
        Assert.Equal(3584L, VersionSettings.Load(instance, "renamed")["memory_mb"]);
        Assert.Equal("renamed", Assert.IsType<PyDict>(instance.VersionJson("renamed"))["id"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RenameKeepsHiddenStatusWhileANewCopyStartsVisible(bool rename)
    {
        using var home = new LocalDir();
        var instance = new Instance("hidden-preference") { path = home.Dir };
        string source = Directory.CreateDirectory(Path.Combine(instance.VersionsDir(), "original")).FullName;
        File.WriteAllText(Path.Combine(source, "original.json"), "{\"id\":\"original\"}");
        VersionSettings.Save(instance, "original", PyDict.Of("hidden", true));
        string id = rename ? VersionOps.RenameVersion(instance, "original", "new-name")
                           : VersionOps.CopyVersion(instance, "original", "new-name");
        Assert.Equal(rename, Py.Truthy(VersionSettings.Load(instance, id)["hidden"]));
    }

    [Fact]
    public void DestinationOccupiedAtPublicationRestoresTheUntouchedOriginal()
    {
        using var home = new LocalDir();
        string original = Directory.CreateDirectory(Path.Combine(home.Dir, "original")).FullName;
        string staged = Directory.CreateDirectory(Path.Combine(home.Dir, "stage")).FullName;
        string dest = Directory.CreateDirectory(Path.Combine(home.Dir, "taken")).FullName;
        File.WriteAllText(Path.Combine(original, "data"), "source");
        File.WriteAllText(Path.Combine(staged, "data"), "new copy");
        File.WriteAllText(Path.Combine(dest, "data"), "other version");
        var publish = typeof(VersionOps).GetMethod("PublishRenamedCopy", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(publish);
        var ex = Assert.Throws<TargetInvocationException>(() => publish!.Invoke(null, new object[] { original, staged, dest }));
        Assert.IsAssignableFrom<IOException>(ex.InnerException);
        Assert.Equal("source", File.ReadAllText(Path.Combine(original, "data")));
        Assert.Equal("new copy", File.ReadAllText(Path.Combine(staged, "data")));
        Assert.Equal("other version", File.ReadAllText(Path.Combine(dest, "data")));
        Assert.Empty(Directory.GetDirectories(home.Dir, ".tipcl-rename-*"));
    }
}
