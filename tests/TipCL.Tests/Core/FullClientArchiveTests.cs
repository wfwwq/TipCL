using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;
#if WPF_CLIENT_TESTS
using FileKinds = TipCL.Services.FileKinds;
#else
using FileKinds = TipCL.App.Common.FileKinds;
#endif

namespace TipCL.Tests.Core;

/// <summary>Shared offline fixtures: all JARs are inert placeholders, never executed.</summary>
#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class FullClientArchiveTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("tipcl-client-").FullName;
    private readonly PyDict original = Config.CONFIG.data.Copy();
    private const string Vanilla = """{"id":"1.20.1","mainClass":"net.minecraft.client.main.Main","arguments":{"game":["--gameDir","${game_directory}"]},"libraries":[]}""";
    private const string Child = """{"id":"晨光","inheritsFrom":"1.20.1","mainClass":"net.fabricmc.loader.impl.launch.knot.KnotClient","libraries":[{"name":"net.fabricmc:fabric-loader:0.15.10"}],"processors":[],"pre_launch":"unused"}""";

    public FullClientArchiveTests()
    {
        Config.CONFIG.Set("instances_dir", Path.Combine(dir, "game"));
        Config.CONFIG.Set("shared_libraries", true);
        Config.CONFIG.Set("shared_assets", true);
        Directory.CreateDirectory(Instances.RootDir());
        File.WriteAllText(Path.Combine(Instances.RootDir(), ".instance.json"), "{}");
    }

    public void Dispose()
    {
        Config.CONFIG.Update(original);
        Directory.Delete(dir, true);
    }

    private string Zip(params (string Name, string Content)[] files)
    {
        string path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".zip");
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            using var writer = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false));
            writer.Write(content);
        }
        return path;
    }

    [Theory]
    [InlineData("")]
    [InlineData(".minecraft/")]
    [InlineData("客户端/一/二/三/四/Game/")]
    [InlineData("Windows\\Wrapped\\Deep\\.minecraft\\")]
    public void RecognizesGameRootRegardlessOfWrapper(string root)
    {
        string path = Zip((root + "versions/1.20.1/1.20.1.json", Vanilla));
        var c = Assert.Single(FullClientArchive.Probe(path));
        Assert.Equal(root.Replace('\\','/'), c.Root);
        Assert.Equal("1.20.1", c.Minecraft);
        var verdict = FileKinds.Identify(path);
        Assert.True(verdict.Sure);
        Assert.Equal(FileKinds.Modpack, Assert.Single(verdict.Kinds));
    }

    [Fact]
    public void AssetsBeforeVersionDoNotHideIt()
    {
        string path = Zip(Enumerable.Range(0, 5100).Select(i => ("x/a/b/c/assets/objects/ab/" + i, "data"))
            .Append(("x/a/b/c/versions/demo/demo.json", Vanilla)).ToArray());
        Assert.Equal("demo", Assert.Single(FullClientArchive.Probe(path)).Version);
        Assert.True(FileKinds.Identify(path).Sure);
#if WPF_CLIENT_TESTS
        Assert.Equal("full-client", FileKinds.ModpackProbe.Probe(path)!.Kind);
#endif
    }

    [Fact]
    public void IndependentClientKeepsParentLoaderPrivateCachesAndIsolatedFiles()
    {
        const string prefix = "外/中/内/游戏/";
        string path = Zip((prefix + "versions/晨光/晨光.json", "\uFEFF" + Child),
            (prefix + "versions/晨光/mods/local.jar", "local mod"),
            (prefix + "versions/晨光/config/settings.toml", "enabled=true"),
            (prefix + "versions/晨光/kubejs/server_scripts/recipes.js", "// recipe"),
            (prefix + "versions/晨光/saves/demo/level.dat", "world"),
            (prefix + "versions/晨光/tipcl.json", """{"pre_launch":"unused","isolation":"none"}"""),
            (prefix + "versions/1.20.1/1.20.1.json", Vanilla),
            (prefix + "versions/1.20.1/1.20.1.jar", "client"),
            (prefix + "versions/other/other.json", Vanilla),
            (prefix + "versions/other/other.jar", "other"),
            (prefix + "assets/objects/ab/abcdef0123456789abcdef0123456789abcdef01", "local asset"),
            (prefix + "libraries/net/fabricmc/fabric-loader/0.15.10/fabric-loader-0.15.10.jar", "loader"),
            (prefix + "config/extra/settings.json", "{}"),
            (prefix + "launcher_accounts.json", "omit"), (prefix + "config/tokens.json", "omit"),
            (prefix + "HMCL.jar", "omit"), (prefix + "PCL/Setup.ini", "omit"),
            (prefix + "versions/晨光/config/helper.exe", "omit"),
            ("other/root/versions/晨光/晨光.json", Vanilla), ("other/root/versions/晨光/晨光.jar", "other"));
        var choices = FullClientArchive.Probe(path);
        Assert.Equal(4, choices.Count);
        var chosen = choices.Single(c => c.Version == "晨光" && c.Root == prefix);
        Assert.Equal("Fabric", chosen.Loader);
        Assert.Throws<ModpackError>(() => Modpack.InstallAuto(null!, path, new Instance()));
        Assert.Throws<ModpackError>(() => Modpack.InstallAuto(null!, path, new Instance(), clientMember: "stale choice"));
        var result = Modpack.InstallAuto(null!, path, new Instance(), version_name: "测试", clientMember: chosen.Member);
        Assert.Equal("full-client", result["source"]);
        Assert.Equal("测试", result["instance"]);
        Assert.Contains("测试", Instances.ListInstances());
        var inst = new Instance("测试");
        Assert.False(inst.is_root);
        Assert.Equal("fabric", Mods.DetectLoader(inst));
        Assert.Equal("1.20.1", Mods.DetectMcVersion(inst));
        Assert.Equal("all", VersionSettings.Load(inst, "晨光")["isolation"]);
        Assert.True(VersionOps.IsHidden(inst, "1.20.1"));
        var version = (PyDict)inst.VersionJson("晨光");
        var resolved = Manifest.ResolveInherits(version, id => (PyDict)inst.VersionJson(id));
        Assert.Equal("net.fabricmc.loader.impl.launch.knot.KnotClient", resolved["mainClass"]);
        Assert.False(version.Has("processors"));
        Assert.False(version.Has("pre_launch"));
        Assert.Equal("", VersionSettings.Load(inst, "晨光")["pre_launch"]);
        string game = VersionSettings.GameDir(inst, "晨光");
        Assert.Equal("local mod", File.ReadAllText(Path.Combine(game, "mods/local.jar")));
        Assert.True(File.Exists(Path.Combine(game, "config/settings.toml")));
        Assert.True(File.Exists(Path.Combine(game, "saves/demo/level.dat")));
        Assert.True(File.Exists(Path.Combine(game, "kubejs/server_scripts/recipes.js")));
        Assert.True(File.Exists(Path.Combine(inst.path, "config/extra/settings.json")));
        Assert.False(File.Exists(Path.Combine(game, "config/extra/settings.json")));
        Assert.False(inst.HasVersion("other"));
        Assert.Equal("client", File.ReadAllText(Path.Combine(inst.path, "versions/1.20.1/1.20.1.jar")));
        Assert.Equal("local asset", File.ReadAllText(Path.Combine(inst.AssetsDir(), "objects/ab/abcdef0123456789abcdef0123456789abcdef01")));
        Assert.Equal("loader", File.ReadAllText(Path.Combine(inst.LibrariesDir(), "net/fabricmc/fabric-loader/0.15.10/fabric-loader-0.15.10.jar")));
        foreach (var skipped in new[] { "launcher_accounts.json", "config/tokens.json", "HMCL.jar", "PCL/Setup.ini", "versions/晨光/config/helper.exe" })
            Assert.False(File.Exists(Path.Combine(inst.path, skipped)), skipped);
        Assert.Equal("{}", File.ReadAllText(Path.Combine(Instances.RootDir(), ".instance.json")));
        Assert.Empty(Directory.EnumerateDirectories(Instances.RootDir(), ".tipcl-import-*"));
#if !WPF_CLIENT_TESTS
        // Build a real launcher command when the host has Java. Do not run any game code.
        if (File.Exists("/usr/bin/java") && Java.GetJavaMajor("/usr/bin/java") >= 17)
        {
            var cmd = McLauncher.BuildLaunchCommand(inst, "晨光", new PyDict(), "/usr/bin/java", game_directory: game);
            Assert.Contains("net.fabricmc.loader.impl.launch.knot.KnotClient", cmd.cmd);
            Assert.Contains(cmd.cmd, s => s.Contains("fabric-loader-0.15.10.jar") && s.Contains("1.20.1.jar"));
            Assert.Contains(game, cmd.cmd);
        }
#endif
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("missing-index")]
    [InlineData("corrupt-index")]
    [InlineData("wrong-index-size")]
    [InlineData("missing-object")]
    [InlineData("corrupt-object")]
    [InlineData("unverified-index")]
    [InlineData("no-assets")]
    public async System.Threading.Tasks.Task RepairRechecksOfflineImportedAssetCache(string state)
    {
        const string version = "1.20.1";
        const string client = "inert client bytes";
        const string asset = "inert texture fixture";
        const string key = "textures/example.txt";
        static string Sha(string value) => Utils.Sha1Bytes(Encoding.UTF8.GetBytes(value));
        string digest = Sha(asset);
        string indexText = PyJson.Dumps(PyDict.Of("virtual", true, "map_to_resources", true,
            "objects", PyDict.Of(key, PyDict.Of("hash", digest, "size", (long)asset.Length))));
        var manifest = (PyDict)PyJson.Loads(Vanilla);
        manifest["downloads"] = PyDict.Of("client", PyDict.Of(
            "url", "https://piston-data.mojang.com/fixture/client.jar", "sha1", Sha(client), "size", (long)client.Length));
        var files = new System.Collections.Generic.List<(string, string)> {
            ($"versions/{version}/{version}.json", ""),
            ($"versions/{version}/{version}.jar", client),
        };
        if (state != "no-assets")
        {
            // Import's normal allow-list strips this URL while preserving the index identity and digest.
            var index = PyDict.Of("id", "fixture", "url", "https://mirror.example/artifacts/index.json",
                "size", (long)Encoding.UTF8.GetByteCount(indexText) + (state == "wrong-index-size" ? 1L : 0L));
            if (state != "unverified-index") index["sha1"] = Sha(indexText);
            manifest["assetIndex"] = index;
            if (state != "missing-index") files.Add(("assets/indexes/fixture.json", indexText));
            if (state != "missing-object") files.Add(($"assets/objects/{digest.Substring(0, 2)}/{digest}", asset));
        }
        files[0] = (files[0].Item1, PyJson.Dumps(manifest));
        await using var requests = new LoaderInventoryTests.Replay(_ => null);
        var imported = Modpack.InstallAuto(null!, Zip(files.ToArray()), new Instance());
        var instance = new Instance(imported["instance"]);
        if (state != "no-assets")
            Assert.False(Assert.IsType<PyDict>(((PyDict)instance.VersionJson(version))["assetIndex"]).Has("url"));

        string versionMarker = Path.Combine(instance.VersionsDir(), version, version + ".json");
        byte[] before = File.ReadAllBytes(versionMarker);
        string assetRoot = instance.AssetsDir();
        string objectPath = Path.Combine(assetRoot, "objects", digest.Substring(0, 2), digest);
        if (state == "corrupt-index")
            File.WriteAllText(Path.Combine(assetRoot, "indexes", "fixture.json"),
                indexText.Replace("example.txt", "examplE.txt", StringComparison.Ordinal));
        if (state == "corrupt-object")
            File.WriteAllText(objectPath, new string('x', asset.Length));
        string virtualView = Path.Combine(assetRoot, "virtual", "fixture", key);
        string resourcesView = Path.Combine(instance.path, "resources", key);

        var installer = new Installer(instance);
        if (state is "valid" or "no-assets")
        {
            Assert.Contains(version, Repair.RepairVersion(installer, version));
            if (state == "valid")
            {
                Assert.Equal(asset, File.ReadAllText(virtualView));
                Assert.Equal(asset, File.ReadAllText(resourcesView));
            }
        }
        else
        {
            var error = Assert.Throws<InstallError>(() => Repair.RepairVersion(installer, version));
            Assert.Equal(I18nCore.Tr("无法离线修复游戏资源：本地资源索引或资源文件缺失、损坏，且没有下载地址。"), error.Message);
            Assert.Equal(before, File.ReadAllBytes(versionMarker));
        }
        if (state != "valid")
        {
            Assert.False(File.Exists(virtualView));
            Assert.False(File.Exists(resourcesView));
        }
        Assert.Empty(requests.Requests);
    }

    [Fact]
    public void RootModsStayActiveAndImportNeverOverwrites()
    {
        string path = Zip(("versions/A/A.json", Vanilla), ("versions/A/A.jar", "client"),
            ("mods/demo.jar", "mod"), ("config/demo.json", "{}"), ("saves/world/level.dat", "world"));
        Directory.CreateDirectory(Path.Combine(Instances.RootDir(), "A"));
        var result = Modpack.InstallAuto(null!, path, new Instance(), force: true);
        var instance = new Instance(result["instance"]);
        Assert.Equal("A-2", instance.name);
        Assert.Equal("none", VersionSettings.Load(instance, "A")["isolation"]);
        Assert.True(File.Exists(Path.Combine(VersionSettings.ModsDir(instance, "A"), "demo.jar")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Instances.RootDir(), "A")));
    }

    [Fact]
    public void MixedIsolationSeedsOnlyMissingCategories()
    {
        string path = Zip(("versions/A/A.json", Vanilla), ("versions/A/A.jar", "client"),
            ("mods/demo.jar", "mod"), ("config/demo.json", "shared"), ("versions/A/config/demo.json", "isolated"));
        var result = Modpack.InstallAuto(null!, path, new Instance());
        var inst = new Instance(result["instance"]);
        string game = VersionSettings.GameDir(inst, "A");
        Assert.Equal("mod", File.ReadAllText(Path.Combine(game, "mods/demo.jar")));
        Assert.Equal("isolated", File.ReadAllText(Path.Combine(game, "config/demo.json")));
    }

    [Theory]
    [InlineData("modrinth.index.json", """{"formatVersion":1,"dependencies":{"minecraft":"1.20.1"}}""")]
    [InlineData("manifest.json", """{"minecraft":{"version":"1.20.1"},"manifestType":"minecraftModpack"}""")]
    public void StandardPacksKeepTheirInstaller(string marker, string json)
    {
        string path = Zip((marker, json), ("overrides/versions/A/A.json", Vanilla), ("overrides/mods/a.jar", "mod"));
        Assert.Empty(FullClientArchive.Probe(path));
#if WPF_CLIENT_TESTS
        Assert.Equal(marker == "manifest.json" ? "curseforge" : "mrpack", FileKinds.ModpackProbe.Probe(path)!.Kind);
#endif
    }

    [Fact]
    public void RejectsInvalidOrIncompleteVersionWithoutPublishing()
    {
        var inst = new Instance();
        Assert.Throws<ModpackError>(() => Modpack.InstallAuto(null!, Zip(("versions/A/A.json", "{}")), inst));
        Assert.Throws<ModpackError>(() => Modpack.InstallAuto(null!, Zip(("versions/A/A.json", Vanilla)), inst));
        Assert.Throws<ModpackError>(() => Modpack.InstallAuto(null!, Zip(("versions/A/A.json", Child)), inst));
        Assert.Throws<ModpackError>(() => Modpack.InstallAuto(null!, Zip(("versions/A/A.json", new string(' ', (2<<20)+1))), inst));
        Assert.Empty(Directory.EnumerateDirectories(Instances.RootDir()));
    }

    [Fact]
    public void CancellationCleansStagingAndLeavesTheLibraryUntouched()
    {
        string path = Zip(("versions/A/A.json", Vanilla), ("versions/A/A.jar", "client"), ("mods/local.jar", "content"));
        bool cancelled = false;
        Assert.Throws<OperationCanceledException>(() => Modpack.InstallAuto(null!, path, new Instance(),
            (_, _, _) => cancelled = true, () => cancelled));
        Assert.True(cancelled);
        Assert.Empty(Directory.EnumerateDirectories(Instances.RootDir()));
    }
}
