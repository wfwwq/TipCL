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

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void MrpackInstallsCommonThenClientOverrides(bool common, bool client, bool extracted)
    {
        var inst = new Instance();
        string id = "offline-" + Guid.NewGuid().ToString("N");
        string layer = common ? "overrides" : "client-overrides";
        string version = PyJson.Dumps(PyDict.Of("id", id, "jar", "seed", "__tipcl_cached_at", Py.Time()));
        var entries = new System.Collections.Generic.List<(string, string)>
        {
            ("modrinth.index.json", PyJson.Dumps(PyDict.Of("dependencies", PyDict.Of("minecraft", id), "files", Py.L()))),
            (layer + "/versions/" + id + "/" + id + ".json", version),
            ("server-overrides/config/server.txt", "server"),
        };
        if (common) { entries.Add(("overrides/config/common.txt", "common")); entries.Add(("overrides/config/shared.txt", "common")); }
        if (client) { entries.Add(("client-overrides/config/client.txt", "client")); entries.Add(("client-overrides/config/shared.txt", "client")); }
        // Both metadata and the inert base JAR are available locally: no game or network is needed.
        string cache = Path.Combine(Utils.ROOT, "cache", "versions", id + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        File.WriteAllText(cache, version);
        try
        {
            string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
            File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert fixture");
            string archive = Zip(entries.ToArray());
            string source = archive;
            if (extracted)
            {
                source = Path.Combine(dir, "unpacked");
                ZipFile.ExtractToDirectory(archive, Path.Combine(source, "wrapped"));
            }
            var result = Modpack.InstallAuto(new DownloadManager(), source, inst);
            Assert.Equal("modrinth", Py.S(result["source"]));
            string config = Path.Combine(inst.path, "config");
            Assert.Equal(client ? "client" : "common", File.ReadAllText(Path.Combine(config, "shared.txt")));
            Assert.Equal(common, File.Exists(Path.Combine(config, "common.txt")));
            Assert.Equal(client, File.Exists(Path.Combine(config, "client.txt")));
            Assert.False(File.Exists(Path.Combine(config, "server.txt")));
        }
        finally { File.Delete(cache); }
    }

    [Fact]
    public void PlainPackCopyFailureDoesNotMarkThePackInstalledAndCanBeRetried()
    {
        var inst = new Instance();
        string source = Zip(("config/required/settings.txt", "from pack"));
        string config = Directory.CreateDirectory(Path.Combine(inst.path, "config")).FullName;
        string blocked = Path.Combine(config, "required");
        File.WriteAllText(blocked, "existing file");
        Assert.ThrowsAny<IOException>(() => Modpack.InstallAuto(new DownloadManager(), source, inst));
        Assert.Null(inst.Meta()["modpack"]);
        Assert.Equal("existing file", File.ReadAllText(blocked));

        File.Delete(blocked);
        var result = Modpack.InstallAuto(new DownloadManager(), source, inst);
        Assert.Equal("plain-zip", result["source"]);
        Assert.Equal("from pack", File.ReadAllText(Path.Combine(blocked, "settings.txt")));
    }

    [Theory]
    [InlineData("fileSize")]
    [InlineData("size")]  // Older TipCL-compatible indexes.
    public void MrpackPlansDownloadBytesFromTheIndex(string sizeKey)
    {
        var inst = new Instance();
        string id = "offline-" + Guid.NewGuid().ToString("N");
        string version = PyJson.Dumps(PyDict.Of("id", id, "jar", "seed", "__tipcl_cached_at", Py.Time()));
        string seed = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "seed")).FullName;
        File.WriteAllText(Path.Combine(seed, "seed.jar"), "inert fixture");
        // A verified local file avoids HTTP; the declared byte total must already exist at batch start.
        string file = Path.Combine(inst.path, "pinned.bin");
        File.WriteAllText(file, "already present package bytes");
        long bytes = new FileInfo(file).Length;
        var row = PyDict.Of("path", "pinned.bin", "downloads", Py.L("https://example.invalid/pinned.bin"),
            "hashes", PyDict.Of("sha1", Utils.Sha1File(file), "sha512", Utils.Sha512File(file)), sizeKey, bytes);
        string manifest = PyJson.Dumps(PyDict.Of("dependencies", PyDict.Of("minecraft", id), "files", Py.L(row)));
        string cache = Path.Combine(Utils.ROOT, "cache", "versions", id + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        File.WriteAllText(cache, version);
        try
        {
            var tracker = new DownloadTracker();
            long planned = -1;
            var dm = new DownloadManager(tracker: tracker, on_progress: (_, _, _) =>
            {
                var state = tracker.Snapshot();
                if (state.phase == "prepare" && state.filename == "" && state.files_total == 1)
                    planned = state.bytes_total;
            });
            var result = Modpack.InstallMrpack(dm, Zip(("modrinth.index.json", manifest),
                ("overrides/versions/" + id + "/" + id + ".json", version)), inst);
            Assert.Equal("modrinth", Py.S(result["source"]));
            Assert.Equal(bytes, planned);
            Assert.Equal("already present package bytes", File.ReadAllText(file));
        }
        finally { File.Delete(cache); }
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
