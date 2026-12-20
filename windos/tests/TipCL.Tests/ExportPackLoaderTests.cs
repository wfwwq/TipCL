using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public class ExportPackLoaderTests
{
    [Theory]
    [InlineData("fabric-loader-0.16.9", null, "fabric-loader", "0.16.9")]
    [InlineData("quilt-0.26.4-beta.1", null, "quilt-loader", "0.26.4-beta.1")]
    [InlineData("forge-47.2.0", null, "forge", "47.2.0")]
    [InlineData("neoforge-21.1.77", null, "neoforge", "21.1.77")]
    [InlineData("Fabric", "0.16.9", "fabric-loader", "0.16.9")]
    [InlineData("forge", "47.2.0", "forge", "47.2.0")]
    [InlineData("vanilla", null, null, null)]
    public void ExportWritesInstalledLoaderDependency(string loader, string? separateVersion, string? key, string? value)
    {
        using var home = new TestHome();
        var inst = new Instance("export-fixture") { path = home.Dir };
        inst.SetMeta("modpack", PyDict.Of("mc_version", "1.20.1", "loader", loader, "loader_version", separateVersion));
        string path = ExportPack.ExportMrpack(inst, Path.Combine(home.Dir, "export.mrpack"));

        using var zip = ZipFile.OpenRead(path);
        using var index = zip.GetEntry("modrinth.index.json")!.Open();
        using var json = JsonDocument.Parse(index);
        var dependencies = json.RootElement.GetProperty("dependencies");
        Assert.Equal("1.20.1", dependencies.GetProperty("minecraft").GetString());
        Assert.Equal(key == null ? 1 : 2, dependencies.EnumerateObject().Count());
        if (key != null) Assert.Equal(value, dependencies.GetProperty(key).GetString());
    }
}
