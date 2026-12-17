// 实例 / 整合包 / 存档链的回归测试(审计报告 04):
//   · 版本隔离(default_isolation 默认 all)时导出必须读 versions/<版本>/ 下的 mods 与 config，
//     不能读实例共享目录(否则导出空包)；
//   · 同名世界再次导入必须先备份旧世界并清空旧目录，不能把旧 region 留在新存档里；
//   · ExportMany 收到单个字符串时把它当成一个名字(不是逐字符迭代)；
//   · 全局模组启停拒绝 ../ 这类越出全局模组目录的路径。
// 全部不联网:导出用假的 IModpackSource,世界导入直接给本地 zip。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class InstanceChainRegressionTests : IDisposable
{
    public InstanceChainRegressionTests()
    {
        ModpackDistribution.ClearCache();
    }

    public void Dispose()
    {
        ModpackDistribution.ClearCache();
    }

    private static void WriteJar(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "jar");
    }

    [Fact]
    public void Export_IsolatedInstance_ReadsVersionModsAndOverrides()
    {
        using var t = new NfTempInstance("iso-export");
        const string ver = "fabric-loader-0.15.11-1.20.1";
        t.Version(ver);

        // default_isolation 默认 all:游戏实际读写 versions/<版本>/ 下的 mods 与 config。
        string verMods = t.PathOf("versions", ver, "mods");
        string verCfg = t.PathOf("versions", ver, "config");
        WriteJar(Path.Combine(verMods, "real.jar"));
        Directory.CreateDirectory(verCfg);
        File.WriteAllText(Path.Combine(verCfg, "real.toml"), "real = 1");

        // 共享目录里的残留模组:隔离版本根本不会加载，导出也不能带进包里。
        WriteJar(t.PathOf("mods", "stale.jar"));
        Directory.CreateDirectory(t.PathOf("config"));
        File.WriteAllText(t.PathOf("config", "stale.toml"), "stale = 1");

        string dest = Path.Combine(t.PathOf("out"), "iso.mrpack");
        Directory.CreateDirectory(t.PathOf("out"));
        var opt = new ModpackExportOptions { Source = new MpFakeSource(), AllowBundledJars = true, CheckDistribution = false };
        PyDict result = ModpackExport.Export(t.Inst, dest, opt);

        Assert.Equal(new[] { "real.jar" }, Py.ListOr(result.Get("bundled_jars")).Select(Py.S).ToArray());
        Assert.Equal(new[] { "real.jar" }, ModpackDistribution.ModJars(t.Inst).Select(p => new PPath(p).Name).ToArray());

        using ZipArchive zip = ZipFile.OpenRead(dest);
        HashSet<string> entries = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("overrides/mods/real.jar", entries);
        Assert.Contains("overrides/config/real.toml", entries);
        Assert.DoesNotContain("overrides/mods/stale.jar", entries);
        Assert.DoesNotContain("overrides/config/stale.toml", entries);
    }

    /// <summary>造一个最小可解析的 fabric jar（InspectJar 要能读出 id）。</summary>
    private static void FabricJarAt(string path, string id)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
        w.Write("{\"schemaVersion\":1,\"id\":\"" + id + "\",\"version\":\"1.0\",\"name\":\"" + id + "\"}");
    }

    /// <summary>
    /// 冲突扫描必须和导出读同一个 mods 目录：版本开了隔离时读 versions/&lt;版本&gt;/mods，
    /// 共享目录里的残留 jar 不该出现在扫描结果里（以前这里自己拼 &lt;实例&gt;/mods，扫错目录）。
    /// </summary>
    [Fact]
    public void ConflictScan_IsolatedInstance_ReadsVersionModsNotSharedDir()
    {
        using var t = new NfTempInstance("conflict-iso");
        const string ver = "fabric-loader-0.15.11-1.20.1";
        t.Version(ver);
        FabricJarAt(Path.Combine(t.PathOf("versions", ver, "mods"), "real.jar"), "realmod");
        FabricJarAt(t.PathOf("mods", "stale.jar"), "stalemod");

        PyDict scan = Conflict.ScanConflicts(t.Inst);
        string[] files = Py.ListOr(scan.Get("mods")).Select(m => Py.S(Py.D(m).Get("file"))).ToArray();
        Assert.Contains("real.jar", files);
        Assert.DoesNotContain("stale.jar", files);
    }

    [Fact]
    public void ImportWorld_SameName_BacksUpOldWorld_AndDropsStaleRegions()
    {
        using var t = new NfTempInstance("world-import");
        string first = Path.Combine(t.PathOf("packs"), "first.zip");
        MakeWorldZip(first, "TestWorld", "old.mca");
        PyDict r1 = Worlds.InstallWorld(new DownloadManager(1L), PyDict.Of("path", first), t.Inst);
        Assert.Contains("TestWorld", Py.ListOr(r1.Get("files")).Select(Py.S));

        string world = t.PathOf("saves", "TestWorld");
        Assert.True(File.Exists(Path.Combine(world, "region", "old.mca")));

        string second = Path.Combine(t.PathOf("packs"), "second.zip");
        MakeWorldZip(second, "TestWorld", "new.mca");
        Worlds.InstallWorld(new DownloadManager(1L), PyDict.Of("path", second), t.Inst);

        Assert.True(File.Exists(Path.Combine(world, "region", "new.mca")));
        // 旧 region 不能残留:只覆盖同名文件会把它留在新存档里。
        Assert.False(File.Exists(Path.Combine(world, "region", "old.mca")));
        string backup = Assert.Single(Directory.GetDirectories(t.PathOf("saves"), "TestWorld.bak-*"));
        Assert.True(File.Exists(Path.Combine(backup, "region", "old.mca")));
    }

    [Fact]
    public void ExportMany_StringName_IsTreatedAsOneName()
    {
        using var t = new NfTempInstance("export-many");
        WriteJar(t.PathOf("mods", "a.jar"));
        string outDir = t.PathOf("out");
        PyDict result = ContentExport.ExportMany(t.Inst, "mod", "a.jar", outDir);

        Assert.Single(Py.ListOr(result.Get("exported")));
        Assert.Empty(Py.ListOr(result.Get("failed")));
        Assert.True(File.Exists(Path.Combine(outDir, "a.jar")));
    }

    [Fact]
    public void GlobalMods_SetEnabled_RejectsPathTraversal()
    {
        using var t = new NfTempInstance("global-mods");
        string root = Path.Combine(t.PathOf("global"), "mods");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "ok.jar"), "jar");
        string victim = Path.Combine(t.PathOf("global"), "victim.jar");
        File.WriteAllText(victim, "victim");

        object? old = Config.CONFIG.Get("global_mods_dir");
        Config.CONFIG.Set("global_mods_dir", root);
        try
        {
            Assert.Throws<ModError>(() => GlobalMods.SetEnabled("../victim.jar", false));
            Assert.True(File.Exists(victim));
            Assert.False(File.Exists(victim + ".disabled"));
            Assert.Equal("ok.jar.disabled", GlobalMods.SetEnabled("ok.jar", false));
        }
        finally
        {
            Config.CONFIG.Set("global_mods_dir", old ?? "");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ModpackOverrides_BackUpOverwrittenFiles(bool preserveVersions)
    {
        using var t = new NfTempInstance("override-backup");
        string src = t.PathOf("pack", "overrides");
        Directory.CreateDirectory(Path.Combine(src, "config"));
        File.WriteAllText(Path.Combine(src, "config", "mod.toml"), "new = 2");
        File.WriteAllText(Path.Combine(src, "config", "fresh.toml"), "fresh");
        Directory.CreateDirectory(t.PathOf("config"));
        File.WriteAllText(t.PathOf("config", "mod.toml"), "old = 1");

        string version = Path.Combine("versions", "locked", "locked.json");
        Directory.CreateDirectory(Path.Combine(src, "versions", "locked"));
        Directory.CreateDirectory(t.PathOf("versions", "locked"));
        File.WriteAllText(Path.Combine(src, version), "pack");
        File.WriteAllText(t.PathOf(version), "verified");

        // _copy_tree_over 是装包写 overrides 的唯一入口(私有方法，按本仓库惯例用反射直接验证；
        // 走 InstallCfZip 会联网装游戏版本，测试里跑不了)。
        MethodInfo copy = typeof(Modpack).GetMethod("_copy_tree_over", BindingFlags.NonPublic | BindingFlags.Static)!;
        copy.Invoke(null, new object[] { src, t.Inst.path, t.Inst, preserveVersions });

        Assert.Equal("new = 2", File.ReadAllText(t.PathOf("config", "mod.toml")));
        string backup = Assert.Single(Directory.GetDirectories(t.PathOf(".backup")));
        Assert.Equal("old = 1", File.ReadAllText(Path.Combine(backup, "config", "mod.toml")));
        Assert.Equal(preserveVersions ? "verified" : "pack", File.ReadAllText(t.PathOf(version)));
        string savedVersion = Path.Combine(backup, version);
        if (preserveVersions) Assert.False(File.Exists(savedVersion));
        else Assert.Equal("verified", File.ReadAllText(savedVersion));
        Assert.Equal("fresh", File.ReadAllText(t.PathOf("config", "fresh.toml")));
        // 没被覆盖的新文件不备份
        Assert.False(File.Exists(Path.Combine(backup, "config", "fresh.toml")));
    }

    private static void MakeWorldZip(string path, string world, string region)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream fs = new(path, FileMode.Create);
        using ZipArchive zip = new(fs, ZipArchiveMode.Create);
        Put(zip, world + "/level.dat", "level");
        Put(zip, world + "/region/" + region, region);
    }

    private static void Put(ZipArchive zip, string name, string text)
    {
        using Stream s = zip.CreateEntry(name).Open();
        using var w = new StreamWriter(s);
        w.Write(text);
    }
}
