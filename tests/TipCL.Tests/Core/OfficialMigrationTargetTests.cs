using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class OfficialMigrationTargetTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NewMigrationTargetDoesNotOverwriteTheMarkedGameRoot(bool occupied)
    {
        var home = Directory.CreateTempSubdirectory("tipcl-migrate-target-");
        string oldRoot = Utils.ROOT;
        var config = Config.CONFIG.data.Copy();
        try
        {
            Utils.SetRoot(Path.Combine(home.FullName, "launcher"));
            Config.CONFIG.Set("instances_dir", Path.Combine(home.FullName, "game"));
            var root = new Instance(""); root.Create(); root.SetMeta("mc_version", "prior");
            string source = home.CreateSubdirectory("official").FullName;
            string Profile(string baseDir, string value)
            {
                string dir = Directory.CreateDirectory(Path.Combine(baseDir, "versions", "shared")).FullName;
                string path = Path.Combine(dir, "shared.json");
                File.WriteAllText(path, "{\"id\":\"shared\",\"marker\":\"" + value + "\"}");
                return path;
            }
            string kept = Profile(root.path, "original"), incoming = Profile(source, "incoming");
            string destination = Path.Combine(root.path, "child");
            if (occupied)
            {
                Directory.CreateDirectory(destination);
                Assert.Throws<InstanceError>(() => OfficialMigrate.Migrate(source, "child", wantAccounts: false));
                Assert.False(File.Exists(Path.Combine(destination, ".instance.json")));
            }
            else
            {
                var result = OfficialMigrate.Migrate(source, "child", wantAccounts: false);
                Assert.Equal("shared", Assert.Single(Py.ListOr(result.Get("versions"))));
                Assert.Equal(File.ReadAllText(incoming), File.ReadAllText(Path.Combine(destination, "versions", "shared", "shared.json")));
                Assert.Equal("shared", new Instance("child").Meta().Get("mc_version"));
            }
            Assert.Contains("original", File.ReadAllText(kept));
            Assert.Equal("prior", root.Meta().Get("mc_version"));
        }
        finally { Utils.SetRoot(oldRoot); Config.CONFIG.Update(config); home.Delete(true); }
    }
}
