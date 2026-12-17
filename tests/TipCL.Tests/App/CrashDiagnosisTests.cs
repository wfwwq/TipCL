using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.App.Session;
#endif

namespace TipCL.Tests.App;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CrashDiagnosisTests : IDisposable
{
    private const string Id = "compatibility-diagnosis";
    private const string Key = "service.crash.diagnosis";
    private const string Owner = "community." + Id;
    private const string Version = "1.20.1";
    private const string Memory = "java.lang.OutOfMemoryError";
    private const string Class55 = "has been compiled by a more recent version of the Java Runtime (class file version 55.0)";
    private const string Mixed = Memory + "\n" + Class55;

#if WPF_CLIENT_TESTS
    private readonly TestHome _home = new();
    private string Root => _home.Dir;
    private readonly Func<PluginDirs> _dirs = PluginAttachments.Dirs;
    private readonly Action<string, string> _error = PluginHooks.OnError;
#else
    private readonly string _original = Utils.ROOT;
    private string Root { get; } = Directory.CreateTempSubdirectory("tipcl-diagnosis-").FullName;
    private readonly Action<string, string, string, PyDict> _error = PluginHooks.OnFailure;
#endif
    private readonly Func<string, long?> _free = Preflight.FreeBytesHook;
    private string Profile => Path.Combine(Root, "composition.json");

    public CrashDiagnosisTests()
    {
        Utils.SetRoot(Root);
        Config.Reset();
        Preflight.FreeBytesHook = _ => 8L << 30;
    }

    public void Dispose()
    {
        Preflight.FreeBytesHook = _free;
#if WPF_CLIENT_TESTS
        PluginAttachments.Dirs = _dirs;
        PluginHooks.OnError = _error;
        _home.Dispose();
#else
        PluginHooks.OnFailure = _error;
        Utils.SetRoot(_original);
        Directory.Delete(Root, true);
#endif
        Config.Reset();
    }

    private static string Package()
    {
        for (var p = new DirectoryInfo(AppContext.BaseDirectory); p != null; p = p.Parent)
        {
            string path = Path.Combine(p.FullName, "plugins", "examples", Id);
            if (File.Exists(Path.Combine(path, PluginManifest.FileName))) return path;
        }
        throw new FileNotFoundException("Missing compatibility-diagnosis example");
    }

    private static string[] Codes(PyDict report, string field = "reasons") =>
        Py.ListOr(report.Get(field)).Cast<PyDict>().Select(row => Py.S(row.Get("code"))).ToArray();

    private static PyDict Analyze(Instance game, string text = Mixed, long exit = 13L, bool cancelled = false) =>
        Crash.AnalyzeLaunch(game, exit, text.Split('\n'), cancelled: cancelled, version: Version);

    private static void CheckUnavailable(Instance game)
    {
        var report = Analyze(game);
        Assert.Equal("off", report["diagnosis"]);
        Assert.True(Py.Truthy(report["is_crash"]));
        Assert.Equal(13L, report["exit_code"]);
        Assert.Empty(Codes(report));
        Assert.All(Py.ListOr(report["actions"]).Cast<PyDict>(), action => Assert.Equal("open_crash_file", action["id"]));
        Assert.False(Py.Truthy(Analyze(game, cancelled: true)["is_crash"]));
        Assert.False(Py.Truthy(Analyze(game, exit: 0L)["is_crash"]));
    }

    private static void CheckDefault(Instance game)
    {
        string? fault = Environment.GetEnvironmentVariable("TIPCL_TEST_CRASH_FAULT");
        if (fault is "missing" or "tampered")
        {
            string file = Path.Combine(AppContext.BaseDirectory, "official-runtime", "crash-diagnosis.json");
            Assert.Equal(fault == "tampered", File.Exists(file));
            CheckUnavailable(game);
            return;
        }
        var report = Analyze(game);
        Assert.Equal("publisher", report["diagnosis"]);
        Assert.Equal(new[] { "oom", "need_java11" }, Codes(report));
        Assert.Contains(Py.ListOr(report["actions"]).Cast<PyDict>(), a => Equals(a["id"], "bump_memory"));
        Assert.Equal("内存不足", report["headline"]);
        Assert.True(Py.Truthy(report["is_crash"]));
    }

    private static void CheckAlternative(Instance game)
    {
        var report = Analyze(game);
        Assert.Equal("rules", report["diagnosis"]);
        Assert.True(Py.Truthy(report["is_crash"]));
        Assert.Equal(13L, report["exit_code"]);
        Assert.Equal("java_mismatch", Assert.Single(Codes(report)));
        Assert.DoesNotContain(Py.ListOr(report["actions"]).Cast<PyDict>(), a => Equals(a["id"], "bump_memory"));
        Assert.Equal("Java 版本不兼容", report["headline"]);
        Assert.Empty(Codes(Analyze(game, "MixinApplyError")));
        Assert.Equal("mixin", Assert.Single(Codes(Analyze(game, "MixinApplyError due to errors, provided by 'sample'"))));
        Assert.False(Py.Truthy(Analyze(game, cancelled: true)["is_crash"]));
        Assert.False(Py.Truthy(Analyze(game, exit: 0L)["is_crash"]));
    }

    [Theory]
    [InlineData("Invalid maximum heap size", "java32")]
    [InlineData("Could not reserve enough space for 1048576KB object heap", "java32")]
    [InlineData("Could not reserve enough space for 2048KB object heap", "oom")]
    [InlineData("Unsupported class file major version", "java_mismatch")]
    [InlineData("The driver does not appear to support OpenGL", "no_opengl")]
    [InlineData("Unrecognized option:", "jvm_args")]
    [InlineData("DuplicateModsFoundException", "mod_dup")]
    [InlineData("Incompatible mods found!", "mod_incompat")]
    [InlineData("OpenJ9 is incompatible", "openj9")]
    [InlineData("MixinApplyError", "mixin")]
    [InlineData("A potential solution has been determined:\n - Install a compatible version.", "fabric_solution")]
    [InlineData("Invalid paths argument, contained no existing paths libraries\\net\\minecraftforge\\fmlcore", "forge_incomplete")]
    [InlineData("Missing or unsupported mandatory dependencies:\n\t- Dependency", "mod_missing")]
    [InlineData("INFO] Mod resolution failed", "loader_error")]
    public void OfficialRulesClassifyRepresentativeGameOutputWithoutChangingExit(string output, string expected)
    {
        var report = Analyze(new Instance(Instances.RootName()), output);
        Assert.Equal(expected, Assert.Single(Codes(report)));
        Assert.Equal(13L, report["exit_code"]);
        Assert.True(Py.Truthy(report["is_crash"]));
    }

    [Theory]
    [InlineData("\"schema\": 1", "\"schema\": 0")]
    [InlineData("\"NativeMemoryError\"", "\"0\"")]
    [InlineData("\"NativeMemoryError\"", "\"PrivatePath\"")]
    [InlineData("\"reason\": \"oom\"", "\"reason\": \"mod_missing\"")]
    [InlineData("\"reason\": \"oom\"", "\"reason\": \"oom\", \"action\": \"bump_memory\"")]
    [InlineData("\"reason\": \"oom\"", "\"reason\": \"oom\", \"regex\": \".*\"")]
    [InlineData("\"reason\": \"oom\"", "\"reason\": \"oom\", \"message\": \"fake\"")]
    [InlineData("\"also\": [\"AccessViolation\"]", "\"also\": []")]
    [InlineData("\"also\": [\"ProviderError\"]", "\"also\": [\"ProviderError\"], \"unless\": [\"ProviderError\"]")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    public void RejectsArbitrarySignalsCrossDomainReasonsCommandsAndConflicts(string oldText, string newText)
    {
        string text = File.ReadAllText(Path.Combine(Package(), PluginManifest.FileName));
        Assert.Contains(oldText, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(oldText, newText)));
    }

    private static string Latest(Instance game)
    {
        game.EnsureStandardDirs();
        string logs = Directory.CreateDirectory(Path.Combine(game.path, "logs")).FullName;
        string latest = Path.Combine(logs, "latest.log");
        File.WriteAllText(latest, Mixed);
        return latest;
    }

    private void PrepareChild(Instance game)
    {
        if (OperatingSystem.IsWindows()) return;
        string java = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName, "java");
        File.WriteAllText(java, "#!/bin/sh\nif [ \"$1\" = -version ]; then echo 'openjdk version \"17.0.9\"' >&2; exit 0; fi\n" +
            "echo '" + Memory + "'\necho '" + Class55 + "'\nexit 13\n");
        File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string dir = Path.Combine(game.VersionsDir(), Version);
        Directory.CreateDirectory(Path.Combine(dir, "natives"));
        File.WriteAllBytes(Path.Combine(dir, Version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(dir, Version + ".json"),
            """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":[]}}""");
        VersionSettings.Save(game, Version, PyDict.Of("java", java, "isolation", "none", "memory_mb", 1024L));
        new AccountManager().AddAccount(PyDict.Of("name", "Fixture", "type", "offline"));
    }

#if WPF_CLIENT_TESTS
    [Fact]
    public void PhysicalDefaultAndColdWpfReceiptDriveAiAndRealFailureWithoutAuthorizingRepair()
    {
        var game = new Instance(Instances.RootName());
        string latest = Latest(game);
        var dirs = new PluginDirs(Root);
        var registry = new CompositionHost(Profile);
        using (WpfLaunchWorkflowTests.Scope(registry))
        using (new DefaultServiceBundle(registry))
        {
            CheckDefault(game);
            var manager = new PluginManager(null, null, dirs);
            try { WpfLaunchWorkflowTests.Install(manager, registry, Id, Key); }
            finally { manager.Shutdown(TimeSpan.FromSeconds(1)); }
        }

        var cold = new CompositionHost(Profile);
        using var scope = WpfLaunchWorkflowTests.Scope(cold);
        using var services = new DefaultServiceBundle(cold);
        var restarted = new PluginManager(null, null, dirs);
        try
        {
            CheckUnavailable(game);
            typeof(PluginManager).GetMethod("RestoreLaunchWorkflow", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(restarted, Array.Empty<object>());
            Assert.Equal(Owner, cold.Provider(Key));
            Assert.False(restarted.HostRunning);
            CheckAlternative(game);
            // The WPF backend loads its roster on construction. Seed the fixture first.
            PrepareChild(game);
            var api = new BackendApi(new EventBus());
            var result = Tools.ExecuteTool(api, "diagnose_launch", PyDict.Of("instance", game.name));
            Assert.Equal("java_mismatch", Assert.Single(Codes(Assert.IsType<PyDict>(result), "findings")));
            Assert.Equal(Mixed, File.ReadAllText(latest));
            if (!OperatingSystem.IsWindows())
            {
                var id = api.launch_game(game.name, Version, "Fixture", "", 1024L, 854L, 480L);
                var outcome = api.wait_task(id, 25L);
                Assert.False(Py.Truthy(outcome.Get("timeout")));
                Assert.False(Py.Truthy(outcome.Get("ok")));
                var crash = Assert.IsType<PyDict>(api.get_crash(id));
                Assert.True(crash.ContainsKey("exit_code"), Py.S(outcome.Get("message")));
                Assert.Equal(13L, crash["exit_code"]);
                Assert.Equal("java_mismatch", Assert.Single(Codes(crash)));
                Assert.False(Py.Truthy(api.is_game_running()));
            }
            restarted.SetEnabled(Id, false);
            CheckUnavailable(game);
            restarted.SetEnabled(Id, true);
            CheckAlternative(game);
            File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            restarted.Discover();
            restarted.LoadEnabled();
            CheckUnavailable(game);
            cold.Select(Key, null);
            CheckDefault(game);
        }
        finally { restarted.Shutdown(TimeSpan.FromSeconds(1)); }
    }
#else
    private sealed class NoBackend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
            => throw new InvalidOperationException("Diagnosis needs no network or mutation");
    }

    [Fact]
    public async Task PhysicalDefaultAndReviewedRecipeDriveAiAndRealCliFailureWithoutAuthorizingRepair()
    {
        var game = new Instance(Instances.RootName());
        string latest = Latest(game);
        var registry = new CompositionHost(Profile);
        var dirs = new PluginDirs(Root);
        using (CompositionHost.UseForTests(registry))
        using (new DefaultServiceBundle(registry))
        using (var host = new PluginHost(dirs))
        {
            CheckDefault(game);
            host.Runtime.Locate = _ => throw new InvalidOperationException("No Node runtime allowed");
            var manager = host.Management();
            manager.Entries = () => throw new InvalidOperationException("No network allowed");
            using var review = manager.PrepareLocal(Package());
            manager.Execute(review);
            Assert.Throws<ValueError>(() => host.ApproveAndEnable(Id, [Key], "bad-receipt"));
            host.ApproveAndEnable(Id, [Key], host.StateStore.Get(Id).ContentHash);
            Assert.Equal(new[] { Key }, host.StateStore.Get(Id).GrantedPermissions);
            Assert.False(host.Runtime.HostRunning);
            registry.Select(Key, Owner + "@1.0.0");
            CheckAlternative(game);
            var runner = new ToolRunner(new NoBackend()) { Instance = game.name };
            var call = new ToolCall("check", "diagnose_launch", PyDict.Of("instance", game.name));
            string result = await runner.RunAsync(call);
            Assert.Equal(ToolCallStatus.COMPLETED, call.status);
            Assert.Contains("java_mismatch", result);
            Assert.DoesNotContain("need_java11", result);
            Assert.Equal(Mixed, File.ReadAllText(latest));
            host.SetEnabled(Id, false);
            CheckUnavailable(game);
            host.SetEnabled(Id, true);
            CheckAlternative(game);
        }
        if (!OperatingSystem.IsWindows())
        {
            PrepareChild(game);
            string Cold()
            {
                using var scope = CompositionHost.UseForTests(new CompositionHost(Profile));
                using var output = new StringWriter();
                var command = CommandLine.Parse(["-i", game.name, "launch", Version, "--account", "Fixture"]);
                Assert.Equal(CliExit.LaunchFailed, CommandLine.Run(command, new SilentApi(), output));
                Assert.Contains("崩溃摘要:", output.ToString());
                return output.ToString();
            }
            Assert.Contains("诊断: Java 版本不兼容", Cold());
            File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            string unavailable = Cold();
            Assert.DoesNotContain("诊断:", unavailable);
            Assert.DoesNotContain("内存不足", unavailable);
        }
        using var unselected = CompositionHost.UseForTests(new CompositionHost(Profile));
        using var bundle = new DefaultServiceBundle(CompositionHost.Current);
        CheckUnavailable(game);
        CompositionHost.Current.Select(Key, null);
        CheckDefault(game);
    }
#endif
}
