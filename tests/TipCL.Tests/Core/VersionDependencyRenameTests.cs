using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class VersionDependencyRenameTests
{
    [Theory]
    [InlineData("inheritsFrom", "rename")]
    [InlineData("jar", "rename")]
    [InlineData("inheritsFrom", "copy")]
    [InlineData("jar", "no-op")]
    [InlineData(null, "rename")]
    public void KeepInstalledProfilesUsable(string? reference, string action)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("dependency-test") { path = home };
            string versions = instance.VersionsDir();
            string parent = Directory.CreateDirectory(Path.Combine(versions, "parent")).FullName;
            Utils.WriteJson(Path.Combine(parent, "parent.json"), PyDict.Of("id", "parent"));
            File.WriteAllText(Path.Combine(parent, "parent.jar"), "base game");
            string child = Directory.CreateDirectory(Path.Combine(versions, "loader")).FullName;
            var manifest = PyDict.Of("id", "loader");
            if (reference != null) manifest[reference] = "parent";
            else File.WriteAllText(Path.Combine(child, "loader.jar"), "standalone game");
            string childManifest = Path.Combine(child, "loader.json");
            Utils.WriteJson(childManifest, manifest);
            string original = File.ReadAllText(childManifest);
            Assert.True(instance.IsVersionComplete("loader"));
            if (action == "rename" && reference != null)
            {
                var error = Assert.Throws<VersionOpError>(() => VersionOps.RenameVersion(instance, "parent", "new-id"));
                Assert.Contains("loader", error.Message);
                Assert.False(Directory.Exists(Path.Combine(versions, "new-id")));
                Assert.Empty(Directory.GetDirectories(versions, ".tipcl-*"));
                Assert.True(instance.IsVersionComplete("parent"));
            }
            else if (action == "copy")
                Assert.True(instance.IsVersionComplete(VersionOps.CopyVersion(instance, "parent", "new-id")));
            else
            {
                string id = action == "no-op" ? "parent" : "new-id";
                Assert.Equal(id, VersionOps.RenameVersion(instance, "parent", id));
                Assert.True(instance.IsVersionComplete(id));
            }
            Assert.True(instance.IsVersionComplete("loader"));
            Assert.Equal(original, File.ReadAllText(childManifest));
        }
        finally { Directory.Delete(home, true); }
    }
}
