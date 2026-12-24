using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class VersionUninstallDependencyTests
{
    [Theory]
    [InlineData("inheritsFrom")]
    [InlineData("jar")]
    [InlineData(null)]
    public void CanUninstallTheParentOnlyAfterItsLastDependentIsRemoved(string? reference)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-uninstall-dep-").FullName;
        try
        {
            var instance = new Instance("dependency-test") { path = home };
            var installer = new Installer(instance);
            string versions = instance.VersionsDir();
            string parent = Directory.CreateDirectory(Path.Combine(versions, "parent")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(versions, "loader")).FullName;
            Utils.WriteJson(Path.Combine(parent, "parent.json"), PyDict.Of("id", "parent"));
            File.WriteAllText(Path.Combine(parent, "parent.jar"), "base game");
            var manifest = PyDict.Of("id", "loader");
            if (reference == null) File.WriteAllText(Path.Combine(child, "loader.jar"), "standalone game");
            else manifest[reference] = "parent";
            Utils.WriteJson(Path.Combine(child, "loader.json"), manifest);
            Assert.True(instance.HasVersion("loader"));
            if (reference != null)
            {
                var error = Assert.Throws<InstallError>(() => installer.UninstallVersion("parent"));
                Assert.Contains("loader", error.Message);
                Assert.Equal("base game", File.ReadAllText(Path.Combine(parent, "parent.jar")));
                Assert.True(instance.HasVersion("parent"));
                Assert.True(instance.HasVersion("loader"));
                installer.UninstallVersion("loader");
                Assert.False(Directory.Exists(child));
            }
            installer.UninstallVersion("parent");
            Assert.False(Directory.Exists(parent));
            if (reference == null) Assert.True(instance.HasVersion("loader"));
        }
        finally { Directory.Delete(home, true); }
    }

}
