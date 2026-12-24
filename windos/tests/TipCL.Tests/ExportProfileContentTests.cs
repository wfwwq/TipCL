using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ExportProfileContentTests
{
    [Theory]
    [InlineData("pack", "all", true)]
    [InlineData("standalone", "all", true)]
    [InlineData("only", "all", true)]
    [InlineData("ambiguous", "all", false)]
    [InlineData("pack", "none", false)]
    [InlineData("not-started", "all", false)]
    public async Task ExportUsesTheKnownEffectiveDirectoryForModsAndOverrides(string pick, string isolation, bool expectPrivate)
    {
        using var home = new TestHome();
        var inst = new Instance("fixture") { path = Path.Combine(home.Dir, "instance") };
        const string id = "Moss", neighbor = "Cloud";
        void Version(string v)
        {
            string dir = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), v)).FullName;
            Utils.WriteJson(Path.Combine(dir, v + ".json"), PyDict.Of("id", v));
        }
        void Content(string dir, string marker)
        {
            string data = Directory.CreateDirectory(Path.Combine(dir, "config")).FullName;
            File.WriteAllText(Path.Combine(data, "origin.txt"), marker);
            string mods = Directory.CreateDirectory(Path.Combine(dir, "mods")).FullName;
            using var zip = ZipFile.Open(Path.Combine(mods, marker + ".jar"), ZipArchiveMode.Create);
            zip.CreateEntry(marker);
        }
        Version(id);
        if (pick != "only") Version(neighbor);
        if (pick == "pack" || pick == "not-started")
        {
            inst.SetMeta("modpack", PyDict.Of("version_id", id, "mc_version", "1.20.1"));
            inst.SetMeta("mc_version", neighbor);
        }
        if (pick == "standalone") inst.SetMeta("mc_version", id);
        VersionSettings.Save(inst, id, PyDict.Of("isolation", isolation));
        Content(inst.path, "shared");
        if (pick != "not-started") Content(Path.Combine(inst.VersionsDir(), id), "private");
        if (pick != "only") Content(Path.Combine(inst.VersionsDir(), neighbor), "neighbor");

        await using var replay = new CatalogHttpReplay(_ => Encoding.UTF8.GetBytes("{}"));
        string output = ExportPack.ExportMrpack(inst, Path.Combine(home.Dir, "out.mrpack"));
        using var result = ZipFile.OpenRead(output);
        string marker = expectPrivate ? "private" : "shared";
        Assert.Equal("overrides/mods/" + marker + ".jar",
            Assert.Single(result.Entries.Where(e => e.FullName.StartsWith("overrides/mods/", StringComparison.Ordinal))).FullName);
        using var origin = new StreamReader(result.GetEntry("overrides/config/origin.txt")!.Open());
        Assert.Equal(marker, origin.ReadToEnd());
    }
}
