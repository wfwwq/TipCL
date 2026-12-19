using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.App.Common;
using TipCL.App.Session;
#endif

namespace TipCL.Tests.App;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class JavaRuntimePlanTests : IDisposable
{
    private const string Id = "local-java";
    private const string Key = "service.java.runtime";
    private const string Owner = "community." + Id;
    private const string Version = "1.20.1";
    private readonly string _original = Utils.ROOT;
    private readonly string _root = Directory.CreateTempSubdirectory("tipcl-java-plan-").FullName;
    private readonly Func<string, string> _probe = Java.VersionOutputHook;
    private readonly Func<string, long?> _space = Preflight.FreeBytesHook;
#if WPF_CLIENT_TESTS
    private readonly Func<PluginDirs> _dirs = PluginAttachments.Dirs;
    private readonly Action<string, string> _error = PluginHooks.OnError;
#else
    private readonly Action<string, string, string, PyDict> _error = PluginHooks.OnFailure;
#endif
    private readonly Dictionary<string, long> _majors = new();
    private string _exact = "", _near = "", _newest = "";
    private string Profile => Path.Combine(_root, "composition.json");
    private string Transcript => Path.Combine(_root, "executed.txt");
    private static PyDict Need(long major) => PyDict.Of("id", Version, "arguments", new PyDict(), "javaVersion", PyDict.Of("majorVersion", major));

    public JavaRuntimePlanTests()
    {
        Utils.SetRoot(_root);
        Config.Reset();
        Java.ResetCaches();
        Preflight.FreeBytesHook = _ => 8L << 30;
    }

    public void Dispose()
    {
        Java.VersionOutputHook = _probe;
        Java.ResetCaches();
        Preflight.FreeBytesHook = _space;
#if WPF_CLIENT_TESTS
        PluginAttachments.Dirs = _dirs;
        PluginHooks.OnError = _error;
#else
        PluginHooks.OnFailure = _error;
#endif
        Utils.SetRoot(_original);
        Config.Reset();
        Directory.Delete(_root, true);
    }

    private static string Package()
    {
        for (var p = new DirectoryInfo(AppContext.BaseDirectory); p != null; p = p.Parent)
        {
            string path = Path.Combine(p.FullName, "plugins", "examples", Id);
            if (File.Exists(Path.Combine(path, PluginManifest.FileName))) return path;
        }
        throw new FileNotFoundException("Missing local-java package");
    }

    [Theory]
    [InlineData("\"schema\": 1", "\"schema\": 9")]
    [InlineData("\"pool\": \"managed\"", "\"pool\": \"outside\"")]
    [InlineData("\"pick\": \"exact\"", "\"pick\": \"skipValidation\"")]
    [InlineData("\"minRequired\": 17", "\"minRequired\": -1")]
    [InlineData("\"minRequired\": 17", "\"minRequired\": 17, \"command\": \"run\"")]
    [InlineData("\"provision\": false", "\"provision\": true")]
    [InlineData("\"provision\": false", "\"provision\": false, \"url\": \"https://invalid.example/\"")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    public void RejectsUnknownSourcesExecutionAndForcedProvisioning(string original, string replacement)
    {
        string json = File.ReadAllText(Path.Combine(Package(), PluginManifest.FileName));
        Assert.Contains(original, json);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(json.Replace(original, replacement)));
    }

    private string Runtime(string folder, long major)
    {
        string exe = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName, "java");
        File.WriteAllText(exe, "#!/bin/sh\necho '" + major + "' >> \"" + Transcript + "\"\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Utils.WriteJson(Path.Combine(folder, "runtime.meta.json"), PyDict.Of("major", major));
        _majors[exe] = major;
        return exe;
    }

    private void SystemCandidates(bool exact)
    {
        var rows = new List<object>();
        if (exact) rows.Add(PyDict.Of("exe", _exact, "major", 17L, "name", "System 17"));
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        typeof(Java).GetField("_SYS_JAVA_DATA", flags)!.SetValue(null, rows);
        typeof(Java).GetField("_SYS_JAVA_T", flags)!.SetValue(null, Py.Time());
    }

    private Instance InstallFixtures()
    {
        _newest = Runtime(Path.Combine(Config.CONFIG.java_dir, "a-newest"), 25L);
        _near = Runtime(Path.Combine(Config.CONFIG.java_dir, "b-nearest"), 21L);
        _exact = Runtime(Path.Combine(_root, "system"), 17L);
        SystemCandidates(true);
        Java.VersionOutputHook = path => "openjdk version \"" + _majors[path] + ".0.1\"";
        var game = new Instance(Instances.RootName());
        game.EnsureStandardDirs();
        string folder = Path.Combine(game.VersionsDir(), Version);
        Directory.CreateDirectory(Path.Combine(folder, "natives"));
        File.WriteAllBytes(Path.Combine(folder, Version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(folder, Version + ".json"),
            """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":[]}}""");
        VersionSettings.Save(game, Version, PyDict.Of("java", "自动选择", "isolation", "none", "memory_mb", 1024L));
        new AccountManager().AddAccount(PyDict.Of("name", "Fixture", "type", "offline"));
        return game;
    }

    private void CheckDefault()
    {
        string? fault = Environment.GetEnvironmentVariable("TIPCL_TEST_JAVA_FAULT");
        if (fault is "missing" or "tampered")
        {
            string file = Path.Combine(AppContext.BaseDirectory, "official-runtime", "java-runtime.json");
            Assert.Equal(fault == "tampered", File.Exists(file));
            CheckUnavailable();
            return;
        }
        Assert.Equal(_near, Java.PickJavaForVersion(Need(17L)));
        Assert.Equal(_newest, Java.JavaForInstaller("forge", null));
        Assert.Equal(_exact, Java.ResolveLaunchJava(Need(17L), _exact));
        Assert.Null(Java.ResolveLaunchJava(Need(21L), _exact));
    }

    private void RevokeDuringProbe(Action revoke)
    {
        Java.ResetCaches();
        SystemCandidates(true);
        var hook = Java.VersionOutputHook;
        Java.VersionOutputHook = path =>
        {
            revoke();
            return hook(path);
        };
        try { Assert.Throws<LaunchError>(() => Java.PickJavaForVersion(Need(17L))); }
        finally { Java.VersionOutputHook = hook; }
    }

    private void CheckUnavailable()
    {
        Assert.Throws<LaunchError>(() => Java.PickJavaForVersion(Need(17L)));
        Assert.Throws<LaunchError>(() => Java.JavaForInstaller("forge", null));
        // An explicit compatible path remains usable; a revoked plan never chooses one.
        Assert.Equal(_near, Java.ResolveLaunchJava(Need(17L), _near));
    }

    private void CheckAlternative()
    {
        Assert.Equal(_exact, Java.PickJavaForVersion(Need(17L)));
        Assert.Equal(_exact, Java.JavaForInstaller("neoforge", null));
        Assert.Equal(_near, Java.ResolveLaunchJava(Need(17L), _near));
        Assert.Throws<LaunchError>(() => Java.JavaForInstaller("forge-legacy", null));
        Assert.Throws<LaunchError>(() => Java.EnsureJavaForVersion(Need(99L), null));
        SystemCandidates(false);
        Assert.Equal(_newest, Java.PickJavaForVersion(Need(17L)));
        SystemCandidates(true);
    }

#if WPF_CLIENT_TESTS
    [Fact]
    public void PhysicalDefaultAndColdWpfPlansApplyToPreviewInstallersAndRealChild()
    {
        var game = InstallFixtures();
        var dirs = new PluginDirs(_root);
        var registry = new CompositionHost(Profile);
        using (WpfLaunchWorkflowTests.Scope(registry))
        using (new DefaultServiceBundle(registry))
        {
            CheckDefault();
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
            CheckUnavailable();
            typeof(PluginManager).GetMethod("RestoreLaunchWorkflow", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(restarted, Array.Empty<object>());
            Assert.Equal(Owner, cold.Provider(Key));
            Assert.False(restarted.HostRunning);
            var api = new BackendApi(new EventBus());
            string Preview() => (string)((List<object>)api.build_launch_command(game.name, Version,
                "Fixture", "", 1024L, 854L, 480L))[0];
            var hook = Java.VersionOutputHook;
            Java.VersionOutputHook = _ => throw new InvalidOperationException("Preview may not run java -version");
            try { Assert.Equal(_exact, Preview()); }
            finally { Java.VersionOutputHook = hook; }
            CheckAlternative();
            Assert.False(File.Exists(Transcript));
            if (!OperatingSystem.IsWindows())
            {
                var id = api.launch_game(game.name, Version, "Fixture", "", 1024L, 854L, 480L);
                var outcome = api.wait_task(id, 25L);
                Assert.True(Py.Truthy(outcome.Get("ok")), Py.S(outcome.Get("message")));
                Assert.Equal("17", Assert.Single(File.ReadAllLines(Transcript)));
            }
            RevokeDuringProbe(() => restarted.SetEnabled(Id, false));
            CheckUnavailable();
            Assert.Throws<LaunchError>(() => Preview());
            cold.Select(Key, null);
            CheckDefault();
        }
        finally { restarted.Shutdown(TimeSpan.FromSeconds(1)); }
    }
#else
    [Fact]
    public async Task LegacyEnglishAutoIsAutomaticForPreviewAndReplayInChinese()
    {
        string originalLanguage = I18nCore.CurrentLang;
        try
        {
            I18nCore.CurrentLang = "zh_CN";
            var game = InstallFixtures();
            var host = new CompositionHost(Profile);
            using var scope = CompositionHost.UseForTests(host);
            using var services = new DefaultServiceBundle(host);
            var api = new InProcessApi();
            var args = PyDict.Of("instance", game.name, "version", Version, "account", "Fixture",
                "java", "Auto", "memory_mb", 1024L);
            Assert.Equal(_near, (await api.CallAsync<List<object>>("build_launch_command", args))![0]);
            if (!OperatingSystem.IsWindows()) // This fixture's child is a POSIX shell script.
            {
                var silent = new SilentApi();
                await TipCL.App.Common.Launch.LaunchCore.RunAsync(new TaskProgress("java-auto", silent),
                    default, silent, args);
                Assert.Equal("21", Assert.Single(File.ReadAllLines(Transcript)));
            }
            args["java"] = _exact;
            Assert.Equal(_exact, (await api.CallAsync<List<object>>("build_launch_command", args))![0]);
        }
        finally { I18nCore.CurrentLang = originalLanguage; }
    }

    [Fact]
    public async Task PhysicalDefaultAndColdCliUseTheReviewedRuntimeWithoutFallbackOnRevocation()
    {
        var game = InstallFixtures();
        var dirs = new PluginDirs(_root);
        var registry = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(registry))
        using (new DefaultServiceBundle(registry))
        using (var host = new PluginHost(dirs))
        {
            CheckDefault();
            host.Runtime.Locate = _ => throw new InvalidOperationException("No Node runtime allowed");
            var manager = host.Management();
            manager.Entries = () => throw new InvalidOperationException("No network allowed");
            using var review = manager.PrepareLocal(Package());
            manager.Execute(review);
            Assert.Throws<ValueError>(() => host.ApproveAndEnable(Id, [Key], "bad-receipt"));
            host.ApproveAndEnable(Id, [Key], host.StateStore.Get(Id).ContentHash);
            Assert.Equal(new[] { Key }, host.StateStore.Get(Id).GrantedPermissions);
            registry.Select(Key, Owner + "@1.0.0");
            var api = new InProcessApi();
            Task<List<object>?> Preview() => api.CallAsync<List<object>>("build_launch_command",
                new { instance = game.name, version = Version, account = "Fixture" });
            var hook = Java.VersionOutputHook;
            Java.VersionOutputHook = _ => throw new InvalidOperationException("Preview may not run java -version");
            try { Assert.Equal(_exact, (await Preview())![0]); }
            finally { Java.VersionOutputHook = hook; }
            CheckAlternative();
            Assert.False(File.Exists(Transcript));
            RevokeDuringProbe(() => host.SetEnabled(Id, false));
            CheckUnavailable();
            await Assert.ThrowsAsync<LaunchError>(() => Preview());
            host.SetEnabled(Id, true);
            CheckAlternative();
        }
        if (!OperatingSystem.IsWindows())
        {
            var command = CommandLine.Parse(["-i", game.name, "launch", Version, "--account", "Fixture"]);
            int Cold()
            {
                using var scope = CompositionHost.UseForTests(new CompositionHost(Profile));
                using var output = new StringWriter();
                return CommandLine.Run(command, new SilentApi(), output);
            }
            Assert.Equal(CliExit.Ok, Cold());
            Assert.Equal("17", Assert.Single(File.ReadAllLines(Transcript)));
            File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            Assert.Equal(CliExit.LaunchFailed, Cold());
            Assert.Single(File.ReadAllLines(Transcript));
        }
        using var unselected = CompositionHost.UseForTests(new CompositionHost(Profile));
        using var bundle = new DefaultServiceBundle(CompositionHost.Current);
        CheckUnavailable();
        CompositionHost.Current.Select(Key, null);
        CheckDefault();
    }
#endif
}
