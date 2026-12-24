using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class VersionSharedLinkCopyTests
{
    [Theory]
    [InlineData(false, "mods", "saves", "mods")]
    [InlineData(true, "mods", "saves", "mods")]
    [InlineData(false, "saves", "mods", "saves")]
    [InlineData(true, "saves", "mods", "saves")]
    public void PartialIsolationSurvivesVersionOperations(bool rename, string mode, string shared, string local)
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var instance = new Instance("sharing-test") { path = home };
            string versions = instance.VersionsDir();
            string source = Directory.CreateDirectory(Path.Combine(versions, "source")).FullName;
            Utils.WriteJson(Path.Combine(source, "source.json"), PyDict.Of("id", "source"));
            VersionSettings.SetIsolation(instance, "source", mode);
            string common = Path.Combine(home, shared);
            File.WriteAllText(Path.Combine(common, "before"), "shared");
            Assert.True(File.Exists(Path.Combine(source, shared, "before")));
            File.WriteAllText(Path.Combine(source, local, "personal"), "own");

            string id = rename ? VersionOps.RenameVersion(instance, "source", "new-id")
                               : VersionOps.CopyVersion(instance, "source", "new-id");
            string result = Path.Combine(versions, id);
            Assert.Equal(!rename, Directory.Exists(source));
            Assert.Equal("own", File.ReadAllText(Path.Combine(result, local, "personal")));
            File.WriteAllText(Path.Combine(common, "after"), "new content");
            Assert.True(File.Exists(Path.Combine(result, shared, "after")));
            File.WriteAllText(Path.Combine(result, shared, "returned"), "from new version");
            Assert.Equal("from new version", File.ReadAllText(Path.Combine(common, "returned")));
            File.WriteAllText(Path.Combine(result, local, "personal"), "changed");
            Assert.False(File.Exists(Path.Combine(home, local, "personal")));
            if (!rename) Assert.Equal("own", File.ReadAllText(Path.Combine(source, local, "personal")));
            Assert.Equal("shared", File.ReadAllText(Path.Combine(common, "before")));
        }
        finally { Directory.Delete(home, true); }
    }
}
