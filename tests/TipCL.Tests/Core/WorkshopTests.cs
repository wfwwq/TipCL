// AI-workshop：模组工坊的回归（不联网：工具链与构建都用假实现；只有进程执行器用真实 /bin/sh 脚本验沙箱）。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>支持组合表：别名、未知项、版本一致性。</summary>
public class WorkshopMatrixTests
{
    [Theory]
    [InlineData("Fabric", "1.20.1", "fabric")]
    [InlineData("neo", "1.21.1", "neoforge")]
    [InlineData("mcforge", "1.20.1", null)]
    [InlineData("minecraftforge", "1.20.1", "forge")]
    public void FindNormalizesLoaderAliases(string loader, string mc, string? expected)
    {
        WorkshopCombo? combo = WorkshopMatrix.Find(loader, mc);
        Assert.Equal(expected, combo?.Loader);
    }

    [Fact]
    public void UnknownCombosAreRejectedNotGuessed()
    {
        Assert.Null(WorkshopMatrix.Find("fabric", "1.12.2"));
        Assert.Null(WorkshopMatrix.Find("rift", "1.20.1"));
        Assert.Empty(WorkshopMatrix.VersionsFor("nope"));
    }

    [Fact]
    public void EveryComboIsSelfConsistent()
    {
        foreach (WorkshopCombo c in WorkshopMatrix.All)
        {
            Assert.Contains(c.Loader, WorkshopMatrix.Loaders);
            Assert.Matches(@"^\d+\.\d+(\.\d+)?$", c.Mc);
            Assert.Matches(@"^\d+\.\d+", c.GradleVersion);
            Assert.InRange(c.JavaMajor, 8, 21);
            Assert.DoesNotContain(c, WorkshopMatrix.All.Where(o => o != c && o.Id == c.Id));
        }
        Assert.Contains("fabric", WorkshopMatrix.Describe());
    }

    [Fact]
    public void KeywordsBringInTheWorkshopTools()
    {
        using var packs = ExtensionScope.Use(typeof(ModDevOps).Assembly);
        List<string> names = Tools.SelectToolSchemas(new List<object>
        {
            PyDict.Of("role", "user", "content", "帮我写个模组,要 Fabric 1.20.1 的"),
        }).Select(Tools.SchemaName).ToList();
        Assert.Contains("mod_workshop_create", names);
        Assert.Contains("mod_workshop_build", names);
        Assert.Contains("get_task_status", names);
        Assert.Contains("mod_workshop_create", AiData.SystemPrompt());
        Assert.Contains("mod_workshop_build", AiData.SystemPrompt());
    }
}

/// <summary>工程骨架：文件齐、元数据对、jar 校验认加载器。</summary>
[Collection(GlobalStateCollection.Name)]
public class WorkshopProjectTests
{
    [Fact]
    public void FabricScaffoldWritesBuildableLayout()
    {
        using var home = new TempTipclHome();
        string dir = Path.Combine(Path.GetTempPath(), "workshop-proj-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        try
        {
            WorkshopCombo combo = WorkshopMatrix.Find("fabric", "1.20.1")!;
            List<string> files = WorkshopProject.Scaffold(dir, combo, "test_mod", "Test Mod", "demo");
            Assert.Contains(files, f => f.EndsWith("build.gradle"));
            Assert.Contains(files, f => f.EndsWith("gradle.properties"));
            Assert.Contains(files, f => f.EndsWith("src/main/java/com/example/test_mod/ExampleMod.java"));
            Assert.Contains(files, f => f.EndsWith("src/main/resources/fabric.mod.json"));

            string build = File.ReadAllText(Path.Combine(dir, "build.gradle"));
            Assert.Contains("fabric-loom", build);
            Assert.Contains("${project.minecraft_version}", build);
            string props = File.ReadAllText(Path.Combine(dir, "gradle.properties"));
            Assert.Contains("minecraft_version=1.20.1", props);
            Assert.Contains("loader_version=0.16.9", props);
            string java = File.ReadAllText(Path.Combine(dir, "src/main/java/com/example/test_mod/ExampleMod.java"));
            Assert.Contains("implements ModInitializer", java);
            Assert.Contains("MOD_ID = \"test_mod\"", java);
            PyDict meta = WorkshopProject.ReadMeta(dir);
            Assert.Equal("fabric", Py.S(meta.Get("loader")));
            Assert.Equal("1.20.1", Py.S(meta.Get("mc_version")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ForgeAndNeoForgeScaffoldUseTheirOwnMetadata()
    {
        using var home = new TempTipclHome();
        string root = Path.Combine(Path.GetTempPath(), "workshop-proj-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(root);
        try
        {
            string forge = Path.Combine(root, "forge");
            Directory.CreateDirectory(forge);
            WorkshopProject.Scaffold(forge, WorkshopMatrix.Find("forge", "1.20.1")!, "forge_mod", "Forge Mod", "");
            Assert.Contains("net.minecraftforge.gradle", File.ReadAllText(Path.Combine(forge, "build.gradle")));
            Assert.Contains("modId = \"forge_mod\"", File.ReadAllText(Path.Combine(forge, "src/main/resources/META-INF/mods.toml")));
            Assert.Contains("net.minecraftforge.fml.common.Mod",
                File.ReadAllText(Path.Combine(forge, "src/main/java/com/example/forge_mod/ExampleMod.java")));

            string neo = Path.Combine(root, "neo");
            Directory.CreateDirectory(neo);
            WorkshopProject.Scaffold(neo, WorkshopMatrix.Find("neoforge", "1.21.1")!, "neo_mod", "Neo Mod", "");
            Assert.Contains("net.neoforged.moddev", File.ReadAllText(Path.Combine(neo, "build.gradle")));
            Assert.Contains("modId = \"neo_mod\"",
                File.ReadAllText(Path.Combine(neo, "src/main/resources/META-INF/neoforge.mods.toml")));
            Assert.Contains("net.neoforged.fml.common.Mod",
                File.ReadAllText(Path.Combine(neo, "src/main/java/com/example/neo_mod/ExampleMod.java")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("Test_Mod", false)]
    [InlineData("1mod", false)]
    [InlineData("../evil", false)]
    [InlineData("m", false)]
    [InlineData("my_mod", true)]
    public void ModIdIsValidated(string id, bool ok)
    {
        using var home = new TempTipclHome();
        string dir = Path.Combine(Path.GetTempPath(), "workshop-proj-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        try
        {
            if (ok)
            {
                WorkshopProject.Scaffold(dir, WorkshopMatrix.Find("fabric", "1.20.1")!, id, id, "");
            }
            else
            {
                Assert.ThrowsAny<Exception>(() =>
                    WorkshopProject.Scaffold(dir, WorkshopMatrix.Find("fabric", "1.20.1")!, id, id, ""));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void VerifyJarAcceptsModJarsAndRejectsPlainOnes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "workshop-jar-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        try
        {
            string good = Path.Combine(dir, "good.jar");
            using (ZipArchive zip = ZipFile.Open(good, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "fabric.mod.json", "{\"schemaVersion\":1}");
                WriteEntry(zip, "com/example/x/ExampleMod.class", "x");
            }
            Assert.True(WorkshopProject.VerifyJar(good, "fabric").Ok);
            Assert.False(WorkshopProject.VerifyJar(good, "forge").Ok);

            string bare = Path.Combine(dir, "bare.jar");
            using (ZipArchive zip = ZipFile.Open(bare, ZipArchiveMode.Create))
            {
                WriteEntry(zip, "readme.txt", "hi");
            }
            (bool ok, string why) = WorkshopProject.VerifyJar(bare, "fabric");
            Assert.False(ok);
            Assert.Contains("fabric.mod.json", why);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void WriteEntry(ZipArchive zip, string name, string text)
    {
        using StreamWriter w = new(zip.CreateEntry(name).Open());
        w.Write(text);
    }
}

/// <summary>服务层：建工程 / 编译 / 清缓存，工具链与构建用假的（不联网）。</summary>
[Collection(GlobalStateCollection.Name)]
public class WorkshopServiceTests
{
    private sealed class FakeToolchain : IWorkshopToolchainProvider
    {
        public int Calls;

        public Task<WorkshopToolchain> EnsureAsync(WorkshopCombo combo, Action<string> log, CancellationToken ct)
        {
            Calls++;
            string home = Path.Combine(Path.GetTempPath(), "workshop-tc-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Path.Combine(home, "bin"));
            return Task.FromResult(new WorkshopToolchain(home, home, home));
        }
    }

    private sealed class FakeRunner : IWorkshopRunner
    {
        public bool Succeed = true;
        public bool WriteJar = true;
        public int Calls;
        public string LastArgs = "";

        public Task<WorkshopRunResult> RunAsync(WorkshopToolchain tc, string workDir, IReadOnlyList<string> args,
            TimeSpan timeout, Action<string> log, CancellationToken ct)
        {
            Calls++;
            LastArgs = string.Join(" ", args);
            log("fake build");
            if (!Succeed)
            {
                return Task.FromResult(new WorkshopRunResult(1, "error: cannot find symbol", false, false));
            }
            if (WriteJar)
            {
                string libs = Path.Combine(workDir, "build", "libs");
                Directory.CreateDirectory(libs);
                using ZipArchive zip = ZipFile.Open(Path.Combine(libs, "demo-1.0.0.jar"), ZipArchiveMode.Create);
                WriteEntry(zip, "fabric.mod.json", "{\"schemaVersion\":1}");
                WriteEntry(zip, "com/example/demo/ExampleMod.class", "x");
            }
            return Task.FromResult(new WorkshopRunResult(0, "BUILD SUCCESSFUL", false, false));
        }

        private static void WriteEntry(ZipArchive zip, string name, string text)
        {
            using StreamWriter w = new(zip.CreateEntry(name).Open());
            w.Write(text);
        }
    }

    private static TempTipclHome NewHome(out FakeToolchain tc, out FakeRunner runner)
    {
        var home = new TempTipclHome();
        WorkshopHost.Reset();
        tc = new FakeToolchain();
        runner = new FakeRunner();
        WorkshopHost.ToolchainProvider = tc;
        WorkshopHost.Runner = runner;
        return home;
    }

    [Fact]
    public async Task CreateBuildProduceAVerifiedJar()
    {
        using TempTipclHome home = NewHome(out FakeToolchain tc, out FakeRunner runner);
        try
        {
            PyDict created = WorkshopService.Create(PyDict.Of(
                "loader", "fabric", "mc_version", "1.20.1", "mod_id", "demo", "name", "Demo"));
            Assert.True(Py.Truthy(created.Get("ok")), PyJson.Dumps(created));
            Assert.True(Directory.Exists(Path.Combine(WorkshopService.ProjectsRoot, "demo", "src")));

            PyDict built = await WorkshopService.BuildAsync("demo", _ => { }, CancellationToken.None);
            Assert.True(Py.Truthy(built.Get("ok")), PyJson.Dumps(built));
            string jar = Py.S(built.Get("jar"));
            Assert.True(File.Exists(jar));
            Assert.EndsWith(".jar", jar);
            Assert.Equal(1, tc.Calls);
            Assert.Contains("build", runner.LastArgs);
            Assert.Equal("succeeded", Py.S(WorkshopProject.ReadMeta(Path.Combine(WorkshopService.ProjectsRoot, "demo")).Get("last_build_state")));

            PyDict info = WorkshopService.Info();
            Assert.Single(Py.ListOr(info.Get("projects")));
        }
        finally
        {
            WorkshopHost.Reset();
        }
    }

    [Fact]
    public async Task BuildFailureReturnsTheCompilerOutputAndMarksTheProject()
    {
        using TempTipclHome home = NewHome(out FakeToolchain tc, out FakeRunner runner);
        try
        {
            WorkshopService.Create(PyDict.Of("loader", "fabric", "mc_version", "1.20.1", "mod_id", "demo"));
            runner.Succeed = false;
            PyDict built = await WorkshopService.BuildAsync("demo", _ => { }, CancellationToken.None);
            Assert.False(Py.Truthy(built.Get("ok")));
            Assert.Contains("cannot find symbol", Py.S(built.Get("log_tail")));
            Assert.Equal("failed", Py.S(WorkshopProject.ReadMeta(Path.Combine(WorkshopService.ProjectsRoot, "demo")).Get("last_build_state")));
            Assert.False(File.Exists(Path.Combine(WorkshopService.ProjectsRoot, "demo", "dist")));
        }
        finally
        {
            WorkshopHost.Reset();
        }
    }

    [Fact]
    public void DuplicateCreateIsRefusedUnlessOverwrite()
    {
        using TempTipclHome home = NewHome(out FakeToolchain tc, out FakeRunner runner);
        try
        {
            WorkshopService.Create(PyDict.Of("loader", "fabric", "mc_version", "1.20.1", "mod_id", "demo"));
            PyDict again = WorkshopService.Create(PyDict.Of("loader", "fabric", "mc_version", "1.20.1", "mod_id", "demo"));
            Assert.False(Py.Truthy(again.Get("ok")));
            Assert.Equal("project_exists", Py.S(again.Get("error")));
            PyDict over = WorkshopService.Create(PyDict.Of("loader", "fabric", "mc_version", "1.20.1",
                "mod_id", "demo", "overwrite", true));
            Assert.True(Py.Truthy(over.Get("ok")));
        }
        finally
        {
            WorkshopHost.Reset();
        }
    }

    [Fact]
    public void UnsupportedComboAndBadModIdAreRefusedWithAHint()
    {
        using TempTipclHome home = NewHome(out FakeToolchain tc, out FakeRunner runner);
        try
        {
            var combo = Assert.Throws<ValueError>(() => WorkshopService.Create(PyDict.Of(
                "loader", "fabric", "mc_version", "1.12.2", "mod_id", "demo")));
            Assert.Contains("1.20.1", combo.Message);
            Assert.Throws<ValueError>(() => WorkshopService.Create(PyDict.Of(
                "loader", "fabric", "mc_version", "1.20.1", "mod_id", "../demo")));
        }
        finally
        {
            WorkshopHost.Reset();
        }
    }

    [Fact]
    public void CleanRemovesProjectsAndToolchainAndReportsFreedBytes()
    {
        using TempTipclHome home = NewHome(out FakeToolchain tc, out FakeRunner runner);
        try
        {
            WorkshopService.Create(PyDict.Of("loader", "fabric", "mc_version", "1.20.1", "mod_id", "demo"));
            string toolchainFile = Path.Combine(WorkshopPaths.ToolchainRoot, "jdk-17", "bin", "java");
            Directory.CreateDirectory(Path.GetDirectoryName(toolchainFile)!);
            File.WriteAllBytes(toolchainFile, new byte[2048]);

            PyDict cleaned = WorkshopService.Clean("all");
            Assert.True(Py.Truthy(cleaned.Get("ok")));
            Assert.True(Py.Int(cleaned.Get("freed_bytes")) >= 2048);
            Assert.False(Directory.Exists(WorkshopService.ProjectsRoot));
            Assert.False(Directory.Exists(WorkshopPaths.ToolchainRoot));
            Assert.Equal(2, Py.ListOr(cleaned.Get("removed")).Count);   // projects + toolchain 都删了
        }
        finally
        {
            WorkshopHost.Reset();
        }
    }

    [Fact]
    public void InstallWithoutABuildExplainsWhatToDo()
    {
        using TempTipclHome home = NewHome(out FakeToolchain tc, out FakeRunner runner);
        try
        {
            WorkshopService.Create(PyDict.Of("loader", "fabric", "mc_version", "1.20.1", "mod_id", "demo"));
            var err = Assert.ThrowsAny<Exception>(() => WorkshopService.Install(PyDict.Of("project", "demo", "instance", "x")));
            Assert.Contains("mod_workshop_build", err.Message);
        }
        finally
        {
            WorkshopHost.Reset();
        }
    }

    [Fact]
    public void InstallPutsTheBuiltJarIntoTheInstanceModsDir()
    {
        using TempTipclHome home = NewHome(out FakeToolchain tc, out FakeRunner runner);
        using var env = new ModDevEnv();
        try
        {
            PyDict created = WorkshopService.Create(PyDict.Of(
                "loader", "fabric", "mc_version", "1.20.1", "mod_id", "glowinstall", "name", "Install Test"));
            Assert.True(Py.Truthy(created.Get("ok")), PyJson.Dumps(created));

            // 真构建要走 Gradle;这里只验「装」这条腿,所以在工坊约定的 dist 下放一个像真产物的 jar:
            // 元数据 + 至少一个 .class(VerifyJar 会拒掉只有 fabric.mod.json 的空壳)
            string jar = Path.Combine(WorkshopService.ProjectDir("glowinstall"), "dist", "glowinstall-1.0.0.jar");
            ModDevJars.Zip(jar,
                ("fabric.mod.json", "{\"schemaVersion\":1,\"id\":\"glowinstall\",\"version\":\"1.0.0\","
                    + "\"name\":\"glowinstall mod\",\"depends\":{\"fabricloader\":\">=0.15\",\"minecraft\":\"~1.20.1\"}}"),
                ("com/example/glowinstall/ExampleMod.class", "x"));

            Instance inst = env.Instance("wshop", false, "fabric", versionId: "fabric-loader-0.16.0-1.20.1");
            PyDict installed = WorkshopService.Install(PyDict.Of(
                "project", "glowinstall", "instance", inst.name, "jar", jar));

            Assert.True(Py.Truthy(installed.Get("ok")), PyJson.Dumps(installed));
            Assert.Equal("glowinstall", Py.S(installed.Get("project")));
            Assert.Equal(jar, Py.S(installed.Get("jar")));
            Assert.True(File.Exists(Path.Combine(ModDevEnv.Mods(inst), "glowinstall-1.0.0.jar")));
        }
        finally
        {
            WorkshopHost.Reset();
        }
    }
}

/// <summary>进程执行器：只允许工坊目录 + 工具链里的可执行文件；超时要杀。</summary>
[Collection(GlobalStateCollection.Name)]
public class WorkshopRunnerTests : IDisposable
{
    private readonly IDisposable _extensions = ExtensionScope.Use(typeof(ModDevOps).Assembly);
    public void Dispose() => _extensions.Dispose();

    /// <summary>给脚本补可执行位；Windows 上没有这个概念（CA1416 也要求显式判平台）。</summary>
    private static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>执行器的沙箱判据是「工作目录在 WorkshopPaths.Root 下」，所以假工具链也放在当前 TIPCL_HOME 里。</summary>
    private static (string Root, WorkshopToolchain Tc, string WorkDir) Sandbox()
    {
        string root = WorkshopPaths.Root;
        string tcHome = WorkshopPaths.ToolchainRoot;
        Directory.CreateDirectory(Path.Combine(tcHome, "bin"));
        string work = Path.Combine(WorkshopPaths.ProjectsRoot, "demo");
        Directory.CreateDirectory(work);
        return (root, new WorkshopToolchain(tcHome, tcHome, tcHome), work);
    }

    [Fact]
    public async Task WorkDirOutsideTheWorkshopIsRefused()
    {
        if (Utils.IS_WINDOWS) return;
        using var home = new TempTipclHome();
        (string root, WorkshopToolchain tc, string _) = Sandbox();
        var runner = new WorkshopProcessRunner();
        string outside = Path.Combine(Path.GetTempPath(), "not-workshop-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(outside);
        try
        {
            bool refused = false;
            try
            {
                await runner.RunAsync(tc, outside, new[] { "build" }, TimeSpan.FromSeconds(5), _ => { }, CancellationToken.None);
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Assert.True(refused, "工坊外的工作目录必须被拒绝");
        }
        finally
        {
            Directory.Delete(outside, true);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ExecutableOutsideTheToolchainIsRefused()
    {
        if (Utils.IS_WINDOWS) return;
        using var home = new TempTipclHome();
        (string root, WorkshopToolchain sandbox, string work) = Sandbox();
        var runner = new WorkshopProcessRunner();
        // 工具链根在工坊里，但 gradle 指向工坊外的一个真实脚本：必须被路径检查拦下（而不是先报「找不到」）
        string outside = Path.Combine(Path.GetTempPath(), "workshop-elsewhere-" + Guid.NewGuid().ToString("N").Substring(0, 6));
        Directory.CreateDirectory(Path.Combine(outside, "bin"));
        string script = Path.Combine(outside, "bin", "gradle");
        File.WriteAllText(script, "#!/bin/sh" + "\n" + "exit 0" + "\n");
        MakeExecutable(script);
        var tc = new WorkshopToolchain(sandbox.Home, sandbox.JavaHome, outside);
        try
        {
            bool refused = false;
            try
            {
                await runner.RunAsync(tc, work, new[] { "build" }, TimeSpan.FromSeconds(5), _ => { }, CancellationToken.None);
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Assert.True(refused, "工具链外的可执行文件必须被拒绝");
        }
        finally
        {
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public async Task RunsAWhitelistedScriptInTheWorkshopAndCapturesOutput()
    {
        if (Utils.IS_WINDOWS) return;
        using var home = new TempTipclHome();
        (string root, WorkshopToolchain tc, string work) = Sandbox();
        string gradle = Path.Combine(tc.GradleHome, "bin", "gradle");
        File.WriteAllText(gradle, "#!/bin/sh\necho \"BUILD SUCCESSFUL\"\nexit 0\n");
        MakeExecutable(gradle);
        try
        {
            WorkshopRunResult r = await new WorkshopProcessRunner()
                .RunAsync(tc, work, new[] { "build", "--no-daemon" }, TimeSpan.FromSeconds(30), _ => { }, CancellationToken.None);
            Assert.True(r.Ok);
            Assert.Contains("BUILD SUCCESSFUL", r.Output);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task NonZeroExitIsReportedAsFailure()
    {
        if (Utils.IS_WINDOWS) return;
        using var home = new TempTipclHome();
        (string root, WorkshopToolchain tc, string work) = Sandbox();
        string gradle = Path.Combine(tc.GradleHome, "bin", "gradle");
        File.WriteAllText(gradle, "#!/bin/sh\necho 'error: boom' >&2\nexit 3\n");
        MakeExecutable(gradle);
        try
        {
            WorkshopRunResult r = await new WorkshopProcessRunner()
                .RunAsync(tc, work, new[] { "build" }, TimeSpan.FromSeconds(30), _ => { }, CancellationToken.None);
            Assert.False(r.Ok);
            Assert.Equal(3, r.ExitCode);
            Assert.Contains("boom", r.Output);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task HangingBuildIsKilledAtTheTimeout()
    {
        if (Utils.IS_WINDOWS) return;
        using var home = new TempTipclHome();
        (string root, WorkshopToolchain tc, string work) = Sandbox();
        string gradle = Path.Combine(tc.GradleHome, "bin", "gradle");
        File.WriteAllText(gradle, "#!/bin/sh\nsleep 30\n");
        MakeExecutable(gradle);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            WorkshopRunResult r = await new WorkshopProcessRunner()
                .RunAsync(tc, work, new[] { "build" }, TimeSpan.FromSeconds(1), _ => { }, CancellationToken.None);
            watch.Stop();
            Assert.True(r.TimedOut);
            Assert.False(r.Ok);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "超时应该杀进程,不该陪着 sleep 30 秒");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
