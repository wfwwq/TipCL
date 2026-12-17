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
    [InlineData("assets/virtual/", '/')]
    [InlineData("AsSeTs/ViRtUaL/", '\\')]
    public void DottedLegacyClientKeepsSelectedVersionAndPreexpandedResources(string virtualPrefix, char separator)
    {
        const string root = "PCL.legacy/.minecraft/";
        const string version = "Classic.Pack.1";
        const string parent = "1.7.10";
        const string indexId = "Legacy.Assets";
        const string soundPath = "Sound.Folder/Step.MixedCase.ogg";
        const string sound = "inert legacy sound bytes";
        string digest = Utils.Sha1Bytes(Encoding.UTF8.GetBytes(sound));
        string index = PyJson.Dumps(PyDict.Of("virtual", true, "objects",
            PyDict.Of(soundPath, PyDict.Of("hash", digest, "size", (long)sound.Length))));
        var parentJson = PyDict.Of("id", parent, "mainClass", "net.minecraft.client.main.Main",
            "assetIndex", PyDict.Of("id", indexId, "sha1", Utils.Sha1Bytes(Encoding.UTF8.GetBytes(index)),
                "size", (long)Encoding.UTF8.GetByteCount(index)));
        var childJson = PyDict.Of("id", version, "inheritsFrom", parent,
            "minecraftArguments", "${game_assets}");
        var files = new (string Name, string Content)[] {
            (root + $"versions/{version}/{version}.json", PyJson.Dumps(childJson)),
            (root + $"versions/{version}/config/pack-overrides.txt", "isolated config"),
            (root + $"versions/{parent}/{parent}.json", PyJson.Dumps(parentJson)),
            (root + $"versions/{parent}/{parent}.jar", "inert parent client"),
            (root + "versions/1.20.1/1.20.1.json", Vanilla),
            (root + "versions/1.20.1/1.20.1.jar", "unselected sibling"),
            (root + $"assets/indexes/{indexId}.json", index),
            (root + $"assets/objects/{digest.Substring(0, 2)}/{digest}", sound),
            (root + virtualPrefix + indexId + "/" + soundPath, sound),
            (root + "ReSoUrCeS/Music.Batch/Intro.MixedCase.mid", "inert legacy resource")
        };
        string zip = Zip(files.Select(file => (file.Name.Replace('/', separator), file.Content)).ToArray());
        var choices = FullClientArchive.Probe(zip);
        Assert.Equal(3, choices.Count);
        var selected = Assert.Single(choices.Where(c => c.Version == version));
        Assert.Equal(root, selected.Root);

        var imported = Modpack.InstallAuto(null!, zip, new Instance(), clientMember: selected.Member);
        var instance = new Instance(imported["instance"]);
        Assert.Equal(version, imported["version_id"]);
        Assert.Equal(parent, imported["mc_version"]);
        Assert.True(instance.IsVersionComplete(version));
        Assert.True(VersionOps.IsHidden(instance, parent));
        Assert.False(instance.HasVersion("1.20.1"));

        var resolved = Manifest.ResolveInherits((PyDict)instance.VersionJson(version),
            id => (PyDict)instance.VersionJson(id));
        Assert.Equal(indexId, Assert.IsType<PyDict>(resolved["assetIndex"])["id"]);
        string assets = instance.AssetsDir();
        Assert.Equal(index, File.ReadAllText(Path.Combine(assets, "indexes", indexId + ".json")));
        string virtualRoot = Path.Combine(assets, "virtual", indexId);
        string copiedSound = Assert.Single(Directory.EnumerateFiles(Path.Combine(virtualRoot, "Sound.Folder")));
        Assert.Equal("Step.MixedCase.ogg", Path.GetFileName(copiedSound));
        Assert.Equal(sound, File.ReadAllText(copiedSound));

        string game = VersionSettings.ApplyIsolation(instance, version);
        Assert.Equal("isolated config", File.ReadAllText(Path.Combine(game, "config", "pack-overrides.txt")));
        Assert.Equal("inert legacy resource", File.ReadAllText(Path.Combine(game, "resources", "Music.Batch", "Intro.MixedCase.mid")));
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

    [Theory]
    [InlineData(false, '/')]
    [InlineData(true, '\\')]
    public void PclWrappedGameCategoriesKeepNestedBytesAndCanonicalPaths(bool isolated, char separator)
    {
        const string prefix = "PCL导出/Game/.minecraft/";
        const string version = "1.20.1";
        var files = new System.Collections.Generic.List<(string Name, string Content)> {
            (prefix + "VeRsIoNs/" + version + "/" + version + ".json", Vanilla),
            (prefix + "VeRsIoNs/" + version + "/" + version + ".jar", "inert client"),
            (prefix + "MoDs/Optional/Variants/Example.jar.disabled", "inert shared mod"),
            (prefix + "MoDs/Optional/credentials.json", "must not import"),
            (prefix + "ResourcePacks/ExamplePack/assets/game/MiXeD.txt", "resource bytes"),
            (prefix + "options.txt", "volume:0.5")
        };
        if (isolated)
            files.Add((prefix + "VeRsIoNs/" + version + "/mODS/Own/Addon.jar", "inert isolated mod"));
        string zip = Zip(files.Select(file => (file.Name.Replace('/', separator), file.Content)).ToArray());
        string sentinel = Path.Combine(Instances.RootDir(), "options.txt");
        File.WriteAllText(sentinel, "untouched original game");

        var imported = Modpack.InstallAuto(null!, zip, new Instance());
        var instance = new Instance(imported["instance"]);
        Assert.Equal(isolated ? "all" : "none", VersionSettings.Load(instance, version)["isolation"]);
        string game = VersionSettings.ApplyIsolation(instance, version);
        Assert.Equal(Path.GetFullPath(isolated ? Path.Combine(instance.VersionsDir(), version) : instance.path),
            Path.GetFullPath(game));

        // Directory enumeration checks the actual on-disk case even on Windows.
        var rootNames = Directory.EnumerateFileSystemEntries(instance.path).Select(Path.GetFileName).ToArray();
        Assert.Contains("mods", rootNames);
        Assert.Contains("resourcepacks", rootNames);
        Assert.Contains("options.txt", rootNames);
        string sharedMods = Path.Combine(instance.path, "mods", "Optional");
        Assert.Equal("inert shared mod", File.ReadAllText(Path.Combine(sharedMods, "Variants", "Example.jar.disabled")));
        Assert.False(File.Exists(Path.Combine(sharedMods, "credentials.json")));
        string mods = VersionSettings.ModsDir(instance, version);
        if (isolated)
        {
            Assert.Equal("inert isolated mod", File.ReadAllText(Path.Combine(mods, "Own", "Addon.jar")));
            Assert.False(Directory.Exists(Path.Combine(mods, "Optional"))); // do not mix mod sets
        }
        else
        {
            Assert.Equal("inert shared mod", File.ReadAllText(Path.Combine(mods, "Optional", "Variants", "Example.jar.disabled")));
        }
        string resourceFolder = Path.Combine(game, "resourcepacks", "ExamplePack", "assets", "game");
        string resource = Assert.Single(Directory.EnumerateFiles(resourceFolder));
        Assert.Equal("MiXeD.txt", Path.GetFileName(resource));
        Assert.Equal("resource bytes", File.ReadAllText(resource));
        Assert.Equal("volume:0.5", File.ReadAllText(Path.Combine(game, "options.txt")));
        Assert.Equal("untouched original game", File.ReadAllText(sentinel));
    }

    [Theory]
    [InlineData("Mods/Optional/Example.jar", "mods/Optional/EXAMPLE.jar")]
    [InlineData("Mods/Optional", "mods/Optional/Example.jar")]
    public void CaseAliasedPclTargetsFailBeforeExtraction(string first, string second)
    {
        const string prefix = "PCL/.minecraft/";
        string zip = Zip((prefix + "versions/1.20.1/1.20.1.json", Vanilla),
            (prefix + "versions/1.20.1/1.20.1.jar", "inert client"),
            (prefix + first, "first"), (prefix + second, "second"));

        int extractionProgress = 0;
        Assert.Throws<InvalidDataException>(() => Modpack.InstallAuto(null!, zip, new Instance(),
            (_, _, _) => extractionProgress++));
        Assert.Equal(0, extractionProgress);
        Assert.Empty(Directory.EnumerateDirectories(Instances.RootDir()));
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
