// 「导入官方启动器」只搬勾选的版本：migrate_official_launcher 的 versions 参数非空就按清单搬，
// 不传才是整份搬（旧行为）。界面把 scan_official_versions 的结果做成勾选框，勾了什么就传什么。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class OfficialMigrateVersionsTests
{
    private static string WriteOfficial(string home, params string[] versions)
    {
        string root = Path.Combine(home, "official");
        foreach (string v in versions)
        {
            string dir = Path.Combine(root, "versions", v);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, v + ".json"),
                "{\"id\":\"" + v + "\",\"type\":\"release\",\"mainClass\":\"x\"}");
        }
        Directory.CreateDirectory(Path.Combine(root, "assets", "indexes"));
        File.WriteAllText(Path.Combine(root, "assets", "indexes", "5.json"), "{\"objects\":{}}");
        return root;
    }

    [Fact]
    public void Migrate_WithVersionList_ImportsOnlyThePickedOnes()
    {
        using var home = new TempTipclHome();
        string src = WriteOfficial(home.Dir, "1.20.1", "1.20.4", "1.21.1");

        PyDict res = OfficialMigrate.Migrate(src, "mig-picked", wantAssets: true, wantAccounts: false,
            versions: new List<object> { "1.20.1", "1.21.1" });

        string[] imported = Py.ListOr(res.Get("versions")).Select(Py.S).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "1.20.1", "1.21.1" }, imported);

        var inst = new Instance("mig-picked");
        Assert.True(Directory.Exists(Path.Combine(inst.path, "versions", "1.20.1")));
        Assert.True(Directory.Exists(Path.Combine(inst.path, "versions", "1.21.1")));
        Assert.False(Directory.Exists(Path.Combine(inst.path, "versions", "1.20.4")));
        Assert.True(File.Exists(Path.Combine(inst.AssetsDir(), "indexes", "5.json")));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("gone")]
    [InlineData("no-manifest")]
    [InlineData("mixed")]
    public void MissingOrDeselectedVersionsCannotBecomeTheActiveVersion(string mode)
    {
        using var home = new TempTipclHome();
        string src = WriteOfficial(home.Dir, "kept", "neighbor");
        Directory.CreateDirectory(Path.Combine(src, "versions", "no-manifest"));
        var inst = new Instance("mig-selection"); inst.Create(); inst.SetMeta("mc_version", "prior");
        var selected = mode == "mixed" ? new List<object> { "kept", "gone" } :
            mode == "empty" ? new List<object>() : new List<object> { mode };
        Assert.Equal(mode == "mixed" ? new object[] { "kept" } : Array.Empty<object>(),
            OfficialMigrate.ImportVersions(src, inst.name, selected).ToArray());
        Assert.Equal(mode == "mixed" ? "kept" : "prior", Py.S(inst.Meta().Get("mc_version")));
        Assert.False(Directory.Exists(Path.Combine(inst.VersionsDir(), "neighbor")));
        Assert.False(Directory.Exists(Path.Combine(inst.VersionsDir(), "no-manifest")));
    }

    [Fact]
    public void Migrate_WithoutVersionList_StillImportsEverything()
    {
        using var home = new TempTipclHome();
        string src = WriteOfficial(home.Dir, "1.20.1", "1.20.4");

        PyDict res = OfficialMigrate.Migrate(src, "mig-all", wantAssets: false, wantAccounts: false);

        Assert.Equal(2, Py.ListOr(res.Get("versions")).Count);
        var inst = new Instance("mig-all");
        Assert.True(Directory.Exists(Path.Combine(inst.path, "versions", "1.20.4")));
    }
}
