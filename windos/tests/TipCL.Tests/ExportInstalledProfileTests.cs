using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ExportInstalledProfileTests
{
    [Theory]
    [InlineData("fabric-loader", "0.16.9", "net.fabricmc:fabric-loader:0.16.9")]
    [InlineData("quilt-loader", "0.26.4-beta.1", "org.quiltmc:quilt-loader:0.26.4-beta.1")]
    [InlineData("forge", "47.2.0", "net.minecraftforge:forge:1.20.1-47.2.0")]
    [InlineData("neoforge", "20.2.86", "net.neoforged:neoforge:20.2.86")]
    public async Task ExportUsesTheInstalledProfileNotItsFolderAsMinecraft(string loader, string version, string gav)
    {
        using var home = new TestHome();
        var inst = new Instance("profile") { path = home.Dir };
        string mc = loader == "neoforge" ? "1.20.2" : "1.20.1";
        string parent = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), mc)).FullName;
        Utils.WriteJson(Path.Combine(parent, mc + ".json"), PyDict.Of("id", mc, "libraries", Py.L()));
        File.WriteAllBytes(Path.Combine(parent, mc + ".jar"), new byte[] { 1 });
        // Install using cached inert fixtures; no Minecraft, processors or loader code is run.
        string lib = Path.Combine(inst.LibrariesDir(), Utils.MavenArtifactPath(gav));
        Directory.CreateDirectory(Path.GetDirectoryName(lib)!);
        using (var jar = ZipFile.Open(lib, ZipArchiveMode.Create)) jar.CreateEntry("fixture.txt");
        string id = loader.EndsWith("-loader", StringComparison.Ordinal) ? loader + "-" + version + "-" + mc : mc + "-" + loader + "-" + version;
        var profile = PyDict.Of("id", id, "inheritsFrom", mc, "libraries", Py.L(PyDict.Of("name", gav)));
        var installer = new Installer(inst);
        await using var replay = new CatalogHttpReplay(url => url.EndsWith(".jar", StringComparison.Ordinal)
            ? File.ReadAllBytes(lib) : Encoding.UTF8.GetBytes(PyJson.Dumps(
                url.EndsWith("/profile/json", StringComparison.Ordinal) ? (object)profile :
                    Py.L(PyDict.Of("loader", PyDict.Of("version", version, "stable", true))))));
        if (loader == "fabric-loader" || loader == "quilt-loader")
        {
            Assert.Equal(id, loader == "fabric-loader" ? installer.InstallFabric(mc, version) : installer.InstallQuilt(mc, version));
        }
        else installer._install_json(id, profile);
        Assert.Equal(id, Py.S(inst.Meta().Get("mc_version")));
        string output = ExportPack.ExportMrpack(inst, Path.Combine(home.Dir, "profile.mrpack"));
        using var zip = ZipFile.OpenRead(output);
        using var stream = zip.GetEntry("modrinth.index.json")!.Open();
        using var json = JsonDocument.Parse(stream);
        var deps = json.RootElement.GetProperty("dependencies");
        Assert.Equal(mc, deps.GetProperty("minecraft").GetString());
        Assert.Equal(version, deps.GetProperty(loader).GetString());
        Assert.Equal(2, deps.EnumerateObject().Count());
    }
}
