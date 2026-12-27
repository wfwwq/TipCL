using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.App.Common;
using Xunit;

namespace TipCL.Tests.Core;

internal sealed class ImportFixture : IDisposable
{
    private readonly PyDict oldConfig = Config.CONFIG.data.Copy();
    private readonly string oldHome = Utils.ROOT;
    public string Dir { get; } = Directory.CreateTempSubdirectory("tipcl-world-").FullName;
    public string Game => Path.Combine(Dir, "managed");
    public string Source => Path.Combine(Dir, "Other Launcher", ".minecraft");
    public const string Version = "1.21.10";
    public const string Selected = "Fabric-Existing";
    public string Isolated => Path.Combine(Source, "versions", Selected);

    public ImportFixture()
    {
        Utils.SetRoot(Dir);
        Config.CONFIG.Set("instances_dir", Game);
        Config.CONFIG.Set("default_instance", "");
        Config.CONFIG.Set("shared_libraries", true);
        Config.CONFIG.Set("shared_assets", true);
        Config.CONFIG.Set("default_isolation", "all");
        Write(Game, ".instance.json", "{}");
        Write(Game, $"versions/{Version}/{Version}.json", """{"id":"1.21.10","mainClass":"net.minecraft.client.main.Main","libraries":[]}""");
        Write(Game, $"versions/{Version}/{Version}.jar", "inert");
    }

    public void Dispose()
    {
        Config.CONFIG.Update(oldConfig);
        Utils.SetRoot(oldHome);
        Directory.Delete(Dir, true);
    }

    public static void Write(string root, string file, string value)
    {
        string path = Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
    }

    public void Pcl()
    {
        Write(Source, $"versions/{Version}/{Version}.json", """{"id":"1.21.10","mainClass":"net.minecraft.client.main.Main","libraries":[]}""");
        Write(Source, $"versions/{Version}/{Version}.jar", "inert");
        Write(Isolated, Selected + ".json", """{"id":"Fabric-Existing","inheritsFrom":"1.21.10","libraries":[{"name":"net.fabricmc:fabric-loader:0.16.0"}]}""");
        Write(Isolated, "PCL/Setup.ini", "VersionArgumentIndieV2:True");
        Write(Isolated, "tipcl.json", """{"pre_launch":"not-imported"}""");
        Write(Isolated, "mods/demo.jar", "inert mod");
        Write(Isolated, "mods/off.jar.disabled", "disabled");
        Write(Isolated, "mods/ignored.txt", "unused");
        Write(Isolated, "saves/World/level.dat", "java data");
        Write(Isolated, "saves/World/region/demo", "terrain");
        Write(Isolated, "saves/World/tipcl/marker", "source only");
        Write(Isolated, "saves/World/session.lock", "inactive");
    }

    public string Bedrock(bool archive)
    {
        string dir = Path.Combine(Dir, "Bedrock test world");
        Write(dir, "db/CURRENT", "MANIFEST-000001\n");
        Write(dir, "db/MANIFEST-000001", "manifest");
        Write(dir, "db/000001.ldb", "synthetic");
        Write(dir, "db/LOCK", "");
        Write(dir, "converter_settings.chunker.json", "{}");
        using (var output = new BinaryWriter(File.Create(Path.Combine(dir, "level.dat"))))
        {
            void Text(string value)
            {
                var bytes = Encoding.UTF8.GetBytes(value);
                output.Write((ushort)bytes.Length);
                output.Write(bytes);
            }
            output.Write(10);
            output.Write(0);
            output.Write((byte)10); Text("");
            output.Write((byte)8); Text("LevelName"); Text("Test World");
            output.Write((byte)9); Text("lastOpenedWithVersion");
            output.Write((byte)3); output.Write(3); output.Write(1); output.Write(20); output.Write(80);
            output.Write((byte)0);
            int size = (int)output.BaseStream.Length - 8;
            output.Seek(4, SeekOrigin.Begin); output.Write(size);
        }
        if (!archive) return dir;
        string path = Path.Combine(Dir, "world.mcworld");
        ZipFile.CreateFromDirectory(dir, path, CompressionLevel.Optimal, includeBaseDirectory: true);
        return path;
    }
}

[Collection(GlobalStateCollection.Name)]
public sealed class LauncherImportTests
{
    [Theory]
    [InlineData("21+35", true, true)]
    [InlineData("25-ea", true, true)]
    [InlineData("21.0.5+12-LTS", true, true)]
    [InlineData("21", false, false)]
    [InlineData("16.0.2", true, false)]
    [InlineData("21oops", true, false)]
    [InlineData("21+x", true, false)]
    public void ConverterRequiresRunnableSystemJdkWithSupportedFeatureVersion(string version, bool executable, bool expected)
    {
        if (OperatingSystem.IsWindows()) return;
        var fixture = Directory.CreateTempSubdirectory("tipcl-jdk-selection-");
        try
        {
            string java = Path.Combine(fixture.FullName, "java"), release = Path.Combine(fixture.FullName, "release");
            File.WriteAllText(java, "inert fixture, never executed");
            File.SetUnixFileMode(java, UnixFileMode.UserRead | (executable ? UnixFileMode.UserExecute : 0));
            File.WriteAllText(release, "JAVA_VERSION=\"" + version + "\"\n");
            Assert.Equal(expected, BedrockConversion.SuitableSystemRuntime(java, release));
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public void PclLinkExposesOnlyChosenVersionKeepsPrivateMetadataAndNeverDeletesSource()
    {
        using var f = new ImportFixture();
        f.Pcl();
        var candidate = LauncherDiscovery.Scan([f.Isolated]).Candidates.Single(c => c.Version == ImportFixture.Selected);
        Assert.Equal(f.Isolated, candidate.GameDirectory);
        Assert.Equal("PCL", candidate.Launcher);
        Assert.Equal("fabric", candidate.Loader);
        Assert.Equal(["demo.jar", "off.jar.disabled"], candidate.Mods);
        Assert.Equal(["World"], candidate.Worlds);
        string name = ExternalInstances.Attach(candidate);
        Assert.Equal(name, ExternalInstances.Attach(candidate));
        var instance = new Instance(name);
        Assert.True(instance.IsExternal);
        Assert.Contains(name, Instances.ListInstances());
        Assert.Equal(ImportFixture.Selected, Assert.Single(instance.InstalledIds()));
        Assert.False(instance.HasVersion(ImportFixture.Version));
        Assert.Equal(Path.Combine(f.Source, "libraries"), instance.LibrariesDir());
        Assert.Equal(Path.Combine(f.Source, "assets"), instance.AssetsDir());
        Assert.Equal(f.Isolated, VersionSettings.ApplyIsolation(instance, ImportFixture.Selected));
        Assert.Equal("", VersionSettings.Load(instance, ImportFixture.Selected).Get("pre_launch"));
        Assert.Throws<InstanceError>(() => VersionSettings.SetIsolation(instance, ImportFixture.Selected, "none"));
        Assert.Throws<InstanceError>(() => VersionOps.RenameVersion(instance, ImportFixture.Selected, "elsewhere"));
        Assert.Throws<InstanceError>(() => VersionOps.CopyVersion(instance, ImportFixture.Selected, "elsewhere"));
        Assert.Throws<InstanceError>(() => new Installer(instance).UninstallVersion(ImportFixture.Selected));
        Assert.Throws<InstanceError>(() => VersionSettings.GameDir(instance, ImportFixture.Version));
        VersionSettings.Save(instance, ImportFixture.Selected, PyDict.Of("memory_mb", 2048));
        Assert.Contains("not-imported", File.ReadAllText(Path.Combine(f.Isolated, "tipcl.json")));
        Assert.False(File.Exists(Path.Combine(f.Source, ".instance.json")));
        instance.Rename("Renamed");
        Assert.Equal(2048, Py.Int(VersionSettings.Load(instance, ImportFixture.Selected).Get("memory_mb")));
        var stale = new Instance(instance.name);
        instance.Delete();
        Assert.Throws<InstanceError>(stale.Delete);
        Assert.True(File.Exists(Path.Combine(f.Isolated, "mods", "demo.jar")));
        Assert.Empty(ExternalInstances.Names());
    }

    [Fact]
    public void HmclCustomDirectoryAndModpackPrecedence()
    {
        using var f = new ImportFixture();
        string game = Path.Combine(f.Dir, "custom");
        ImportFixture.Write(game, "mods/only.jar", "inert");
        ImportFixture.Write(f.Isolated, ImportFixture.Selected + ".json", """{"id":"1.21.10"}""");
        ImportFixture.Write(f.Isolated, "hmclversion.cfg", JsonSerializer.Serialize(new { gameDirType = "CUSTOM", gameDir = game }));
        var c = Assert.Single(LauncherDiscovery.Scan([f.Source]).Candidates);
        Assert.Equal("HMCL", c.Launcher);
        Assert.Equal(game, c.GameDirectory);
        Assert.Equal("only.jar", Assert.Single(c.Mods));
        ImportFixture.Write(f.Isolated, "modpack.cfg", "{}");
        Assert.Equal(f.Isolated, Assert.Single(LauncherDiscovery.Scan([f.Source]).Candidates).GameDirectory);
        ImportFixture.Write(f.Isolated, ImportFixture.Selected + ".json", """{"id":"Broken","inheritsFrom":"Broken"}""");
        Assert.Empty(LauncherDiscovery.Scan([f.Source]).Candidates);
    }

    [Fact]
    public void StagedCopyRequiresCompatibilitySkipsExistingModsAndRenamesWorlds()
    {
        using var f = new ImportFixture();
        f.Pcl();
        var candidate = LauncherDiscovery.InspectRoot(f.Source).Single(c => c.Version == ImportFixture.Selected);
        var target = new Instance();
        string game = VersionSettings.GameDir(target, ImportFixture.Version);
        ImportFixture.Write(game, "mods/demo.jar", "keep");
        ImportFixture.Write(game, "saves/World/level.dat", "keep");
        Assert.Throws<IOException>(() => LauncherDataImport.Copy(candidate, target, ImportFixture.Version, candidate.Mods, candidate.Worlds));
        var result = LauncherDataImport.Copy(candidate, target, ImportFixture.Version, candidate.Mods, candidate.Worlds, allowMismatch: true);
        Assert.Equal(2, result.Imported.Count);
        Assert.Single(result.Skipped);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(game, "mods/demo.jar")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(game, "saves/World/level.dat")));
        string copied = Assert.Single(result.Imported, Directory.Exists);
        Assert.Equal("terrain", File.ReadAllText(Path.Combine(copied, "region/demo")));
        Assert.False(File.Exists(Path.Combine(copied, "session.lock")));
        Assert.False(File.Exists(Path.Combine(copied, "tipcl/marker")));
        Assert.False(Directory.Exists(Path.Combine(f.Isolated, "backups")));
    }

    [Theory]
    [InlineData("saves")]
    [InlineData("mods")]
    public void CopyHonorsPartialIsolationBeforeFirstLaunch(string isolation)
    {
        using var f = new ImportFixture();
        f.Pcl();
        var c = LauncherDiscovery.InspectRoot(f.Source).Single(c => c.Version == ImportFixture.Selected);
        var target = new Instance();
        VersionSettings.Save(target, ImportFixture.Version, PyDict.Of("isolation", isolation));
        string game = VersionSettings.GameDir(target, ImportFixture.Version);
        LauncherDataImport.Copy(c, target, ImportFixture.Version, c.Mods, c.Worlds, true);
        Assert.True(File.Exists(Path.Combine(isolation == "mods" ? game : f.Game, "mods/demo.jar")));
        Assert.True(File.Exists(Path.Combine(isolation == "saves" ? game : f.Game, "saves/World/level.dat")));
        Assert.Throws<IOException>(() => LauncherDataImport.ResolveTarget("missing-selection"));
    }

    [Fact]
    public void BusyWorldAndCancellationLeaveNoCopiedMod()
    {
        using var f = new ImportFixture();
        f.Pcl();
        var c = LauncherDiscovery.InspectRoot(f.Source).Single(c => c.Version == ImportFixture.Selected);
        var target = new Instance();
        using (WorldLocks.Acquire(Path.Combine(f.Isolated, "saves/World"), "test"))
            Assert.Throws<IOException>(() => LauncherDataImport.Copy(c, target, ImportFixture.Version, c.Mods, c.Worlds, true));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => LauncherDataImport.Copy(c, target, ImportFixture.Version, c.Mods, c.Worlds, true, cancel.Token));
        string game = VersionSettings.GameDir(target, ImportFixture.Version);
        Assert.False(File.Exists(Path.Combine(game, "mods/demo.jar")));
        Assert.Empty(Directory.EnumerateDirectories(game, ".tipcl-launcher-import-*"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BedrockCopyIsNotJavaConversion(bool archive)
    {
        using var f = new ImportFixture();
        var src = f.Bedrock(archive);
        var world = Assert.Single(BedrockWorlds.Discover([src]));
        Assert.Equal("1.20.80", world.Version);
        Assert.Equal(FileKinds.World, Assert.Single(FileKinds.Identify(src).Kinds));
        Assert.Throws<IOException>(() => BedrockWorlds.Import(world, Path.Combine(f.Dir, "saves")));
        string dest = Path.Combine(f.Dir, "minecraftWorlds");
        string first = BedrockWorlds.Import(world, dest);
        string second = BedrockWorlds.Import(world, dest);
        Assert.NotEqual(first, second);
        Assert.Equal("synthetic", File.ReadAllText(Path.Combine(first, "db/000001.ldb")));
        Assert.False(File.Exists(Path.Combine(first, "db/LOCK")));
        Assert.True(File.Exists(Path.Combine(first, "converter_settings.chunker.json")));
        BedrockConversion.PrepareInput(first, Path.Combine(f.Dir, "input"), default);
        Assert.False(File.Exists(Path.Combine(f.Dir, "input/converter_settings.chunker.json")));
        Assert.False(Directory.Exists(Path.Combine(f.Game, "saves")));
        if (archive)
            Assert.Throws<WorldError>(() => Worlds.InstallWorld(null!, PyDict.Of("path", src), new Instance()));
    }

    [Fact]
    public void UnknownWorkerOrSelfDeclaredDigestNeverRuns()
    {
        using var f = new ImportFixture();
        var src = BedrockWorlds.Probe(f.Bedrock(false));
        string tools = Path.Combine(f.Dir, "tools/bedrock-converter");
        ImportFixture.Write(tools, BedrockConversion.EngineName, "inert");
        ImportFixture.Write(tools, "engine.json", """{"sha256":"untrusted"}""");
        Assert.NotEmpty(BedrockConversion.CheckEngine());
        Assert.Throws<IOException>(() => BedrockConversion.Convert(src, new Instance(), ImportFixture.Version));
        Assert.Empty(Directory.GetDirectories(f.Game, ".tipcl-convert-*", SearchOption.AllDirectories));
    }
}
