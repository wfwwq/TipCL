using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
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
public sealed class LaunchAccountPlanTests : IDisposable
{
    private const string Id = "confirm-launch-account";
    private const string Key = "service.launch.account";
    private const string Owner = "community." + Id;
    private const string Version = "1.20.1";
    private readonly string _original = Utils.ROOT;
    private readonly string _root = Directory.CreateTempSubdirectory("tipcl-launch-account-").FullName;
    private readonly Func<string, string> _probe = Java.VersionOutputHook;
    private readonly Func<string, long?> _space = Preflight.FreeBytesHook;
#if WPF_CLIENT_TESTS
    private readonly Func<PluginDirs> _dirs = PluginAttachments.Dirs;
    private readonly Action<string, string> _error = PluginHooks.OnError;
#else
    private readonly Action<string, string, string, PyDict> _error = PluginHooks.OnFailure;
#endif
    private string Profile => Path.Combine(_root, "composition.json");
    private string Transcript => Path.Combine(_root, "executed.txt");

    public LaunchAccountPlanTests()
    {
        Utils.SetRoot(_root);
        Config.Reset();
        Java.ResetCaches();
        Java.VersionOutputHook = _ => "openjdk version \"17.0.1\"";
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
        throw new FileNotFoundException("Missing confirm-launch-account example");
    }

    [Theory]
    [InlineData("\"schema\": 1", "\"schema\": 2")]
    [InlineData("\"bound\", \"requested\"", "\"requested\", \"bound\"")]
    [InlineData("\"bound\", \"requested\"", "\"bound\", \"bound\"")]
    [InlineData("\"sole\"", "\"first\"")]
    [InlineData("\"sole\"", "\"offline:One\"")]
    [InlineData("\"schema\": 1", "\"schema\": 1, \"token\": \"not-allowed\"")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    [InlineData("\"permissions\": [", "\"permissions\": [\"ui\", ")]
    public void RejectsSourceOverridesAccountIdentifiersAndExtraPermissions(string before, string after)
    {
        string text = File.ReadAllText(Path.Combine(Package(), PluginManifest.FileName));
        Assert.Contains(before, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(before, after)));
    }

    [Fact]
    public void ThePlanOnlyReceivesAvailabilityAndAgreementBits()
    {
        var type = typeof(CompositionHost).Assembly.GetType("TipCL.Core.Plugins.LaunchAccountPlan", true)!;
        var decide = type.GetMethod("Decide", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal(7, decide.GetParameters().Length);
        Assert.All(decide.GetParameters(), arg => Assert.Equal(typeof(bool), arg.ParameterType));
        Assert.True(decide.ReturnType.IsEnum);
    }

    private Instance InstallFixtures()
    {
        string folder = Path.Combine(Config.CONFIG.java_dir, "fixture");
        string java = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName, "java");
        // The child only records a synthetic label. Never record the command line.
        File.WriteAllText(java, "#!/bin/sh\nwhile [ \"$#\" -gt 0 ]; do\n" +
            "if [ \"$1\" = '--username' ]; then case \"$2\" in One|Two) echo \"$2\" >> \"" +
            Transcript + "\"; exit 0;; esac; fi\nshift\ndone\nexit 24\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Utils.WriteJson(Path.Combine(folder, "runtime.meta.json"), PyDict.Of("major", 17L));
        var game = new Instance(Instances.RootName());
        game.EnsureStandardDirs();
        string version = Path.Combine(game.VersionsDir(), Version);
        Directory.CreateDirectory(Path.Combine(version, "natives"));
        File.WriteAllBytes(Path.Combine(version, Version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(version, Version + ".json"),
            """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":["--username","${auth_player_name}"]}}""");
        VersionSettings.Save(game, Version, PyDict.Of("java", java, "isolation", "none", "memory_mb", 1024L));
        var accounts = new AccountManager();
        accounts.AddAccount(PyDict.Of("name", "One", "type", "offline"));
        accounts.AddAccount(PyDict.Of("name", "Two", "type", "offline"));
        return game;
    }

    private static string Username(List<object> args)
    {
        int index = args.IndexOf("--username");
        Assert.InRange(index, 0, args.Count - 2);
        return Assert.IsType<string>(args[index + 1]);
    }

    private static async Task Default(Instance game, Func<string, string, Task<List<object>>> preview)
    {
        string? fault = Environment.GetEnvironmentVariable("TIPCL_TEST_LAUNCH_ACCOUNT_FAULT");
        if (fault is "missing" or "tampered")
        {
            string file = Path.Combine(AppContext.BaseDirectory, "official-runtime", "launch-account.json");
            Assert.Equal(fault == "tampered", File.Exists(file));
            await Assert.ThrowsAsync<LaunchError>(() => preview("One", ""));
            return;
        }
        Assert.Equal("Two", Username(await preview("", "")));
        Assert.Equal("One", Username(await preview("One", "")));
        VersionSettings.Save(game, Version, PyDict.Of("login_account", "One"));
        Assert.Equal("One", Username(await preview("Two", "")));
        VersionSettings.Save(game, Version, PyDict.Of("login_account", ""));
    }

    private static async Task ExplicitOnly(Instance game, Func<string, string, Task<List<object>>> preview)
    {
        await Assert.ThrowsAsync<LaunchError>(() => preview("", ""));
        await Assert.ThrowsAsync<LaunchError>(() => preview("Deleted", ""));
        Assert.Equal("One", Username(await preview("", "One")));
        Assert.Equal("Two", Username(await preview("Two", "")));
        VersionSettings.Save(game, Version, PyDict.Of("login_account", "One"));
        await Assert.ThrowsAsync<LaunchError>(() => preview("Two", ""));
        Assert.Equal("One", Username(await preview("", "")));
        VersionSettings.Save(game, Version, PyDict.Of("login_account", ""));
    }

    [Fact]
    public async Task PhysicalDefaultAndColdIdentityRulesAreEnforcedBeforePreviewOrProcess()
    {
        var game = InstallFixtures();
        byte[] before = File.ReadAllBytes(Auth.ACCOUNTS_FILE);
        var dirs = new PluginDirs(_root);
        var registry = new CompositionHost(Profile);
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        Task<List<object>> Preview(string account, string username) =>
            Task.FromResult((List<object>)api.build_launch_command(game.name, Version, account, username, 1024L, 854L, 480L));
        using (WpfLaunchWorkflowTests.Scope(registry))
        using (new DefaultServiceBundle(registry))
        {
            await Default(game, Preview);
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
            await Assert.ThrowsAsync<LaunchError>(() => Preview("One", ""));
            typeof(PluginManager).GetMethod("RestoreLaunchWorkflow", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(restarted, Array.Empty<object>());
            Assert.Equal(Owner, cold.Provider(Key));
            Assert.False(restarted.HostRunning);
            await ExplicitOnly(game, Preview);
            Assert.False(File.Exists(Transcript));
            if (!OperatingSystem.IsWindows())
            {
                bool Run(string name)
                {
                    var id = api.launch_game(game.name, Version, name, "", 1024L, 854L, 480L);
                    return Py.Truthy(api.wait_task(id, 25L).Get("ok"));
                }
                Assert.False(Run(""));
                Assert.False(File.Exists(Transcript));
                Assert.True(Run("One"));
                Assert.Equal("One", Assert.Single(File.ReadAllLines(Transcript)));
            }
            restarted.SetEnabled(Id, false);
            await Assert.ThrowsAsync<LaunchError>(() => Preview("One", ""));
            cold.Select(Key, null);
            await Default(game, Preview);
        }
        finally { restarted.Shutdown(TimeSpan.FromSeconds(1)); }
#else
        var api = new InProcessApi();
        async Task<List<object>> Preview(string account, string username) =>
            (await api.CallAsync<List<object>>("build_launch_command",
                new { instance = game.name, version = Version, account, username }))!;
        using (CompositionHost.UseForTests(registry))
        using (new DefaultServiceBundle(registry))
        using (var host = new PluginHost(dirs))
        {
            await Default(game, Preview);
            host.Runtime.Locate = _ => throw new InvalidOperationException("No Node runtime allowed");
            var manager = host.Management();
            manager.Entries = () => throw new InvalidOperationException("No network allowed");
            using var review = manager.PrepareLocal(Package());
            manager.Execute(review);
            Assert.Throws<ValueError>(() => host.ApproveAndEnable(Id, [Key], "stale"));
            host.ApproveAndEnable(Id, [Key], host.StateStore.Get(Id).ContentHash);
            Assert.Equal(new[] { Key }, host.StateStore.Get(Id).GrantedPermissions);
            registry.Select(Key, Owner + "@1.0.0");
            await ExplicitOnly(game, Preview);
            Assert.Null((await AccountGate.ReadAsync()).Initial("Two"));
            await Assert.ThrowsAsync<LaunchError>(() => AccountGate.EnsureAsync());
            Assert.Equal("One", await AccountGate.EnsureAsync("One"));
            var chosen = LaunchAccountPlan.Require();
            host.SetEnabled(Id, false);
            Assert.Throws<LaunchError>(() => chosen.CheckActive());
            await Assert.ThrowsAsync<LaunchError>(() => Preview("One", ""));
            host.SetEnabled(Id, true);
            Assert.Equal(Owner, registry.Provider(Key));
            Assert.False(File.Exists(Transcript));
        }
        if (!OperatingSystem.IsWindows())
        {
            int Cold(params string[] identity)
            {
                using var scope = CompositionHost.UseForTests(new CompositionHost(Profile));
                using var output = new StringWriter();
                var command = CommandLine.Parse(["-i", game.name, "launch", Version, .. identity]);
                return CommandLine.Run(command, new SilentApi(), output);
            }
            Assert.Equal(CliExit.LaunchFailed, Cold());
            Assert.Equal(CliExit.LaunchFailed, Cold("--account", "offline"));
            Assert.Equal(CliExit.Ok, Cold("--account", "One", "--print-command"));
            Assert.False(File.Exists(Transcript));
            Assert.Equal(CliExit.Ok, Cold("--account", "One"));
            Assert.Equal("One", Assert.Single(File.ReadAllLines(Transcript)));
            File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            Assert.Equal(CliExit.LaunchFailed, Cold("--account", "Two"));
            Assert.Single(File.ReadAllLines(Transcript));
        }
        using var unselected = CompositionHost.UseForTests(new CompositionHost(Profile));
        using var bundle = new DefaultServiceBundle(CompositionHost.Current);
        await Assert.ThrowsAsync<LaunchError>(() => Preview("One", ""));
        CompositionHost.Current.Select(Key, null);
        await Default(game, Preview);
#endif
        Assert.Equal(before, File.ReadAllBytes(Auth.ACCOUNTS_FILE));
    }

    [Fact]
    public void ManualReportsScrubQuotedFieldsBearerHeadersAndLegacySessionsBeforeTakingTails()
    {
        const string marker = "SYNTHETIC-CANARY";
        string text = string.Join("\n", new[]
        {
            "--accessToken " + marker,
            "Authorization: Bearer " + marker,
            "--session token:" + marker + ":fixture-uuid",
            "{\"refresh_token\":\"" + marker + "\"}",
            "[\"--accessToken\", \"" + marker + "\"]",
            "client_secret=" + marker,
            "unrelated diagnostic"
        });
        string scrubbed = Crash.FilterSecrets(text);
        Assert.DoesNotContain(marker, scrubbed);
        Assert.Contains("unrelated diagnostic", scrubbed);
        var game = new Instance(Instances.RootName());
        game.EnsureStandardDirs();
        var report = Crash.AnalyzeInstance(game, text);
        Assert.Contains("unrelated diagnostic", Py.S(report.Get("output_tail")));
        Assert.DoesNotContain(marker, PyJson.Dumps(report));
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public void TheTimelineCanOnlyAddOneCompanionPropertyAndCannotInspectArguments()
    {
        var command = new List<string> { "java", "Main", "--accessToken", "SYNTHETIC-CANARY" };
        string[] original = command.ToArray();
        int TryAdd(string value) => LaunchPrivacy.Timeline(command, slot =>
        {
            Assert.All(slot, arg => Assert.Equal("", arg));
            if (slot.Count > 1) slot.Insert(1, value);
            return 3;
        });
        Assert.Equal(3, TryAdd("-Dtipcl.session=one -Dother=bad"));
        Assert.Equal(original, command);
        Assert.Equal(3, TryAdd("-Dtipcl.session=s20260331-121100-110-abcdef"));
        Assert.Equal("-Dtipcl.session=s20260331-121100-110-abcdef", command[1]);
        Assert.Equal(3, TryAdd("-Dtipcl.session=two"));
        Assert.Equal(5, command.Count);
        Assert.Equal(original, command.Where((_, index) => index != 1));
    }

    [Fact]
    public void ThrowingLifecycleObserverDoesNotSuppressOtherPages() => TestApp.Run(() =>
    {
        var api = new InProcessApi();
        var phases = new List<string>();
        api.BridgeEvent += _ => throw new InvalidOperationException("broken observer");
        api.BridgeEvent += ev => phases.Add(ev.Event);
        api.RaiseEvent(new ApiEvent { Event = "game_started" });
        api.RaiseEvent(new ApiEvent { Event = "game_exited" });
        Assert.Equal(new[] { "game_started", "game_exited" }, phases);
    });

    [Fact]
    public async Task FailedLifecycleSinkCannotOrphanAProcessOrLeaveItsLaunchRegistered()
    {
        if (OperatingSystem.IsWindows()) return;
        var game = InstallFixtures();
        using var scope = CompositionHost.UseForTests(new CompositionHost(Profile));
        using var services = new DefaultServiceBundle(CompositionHost.Current);
        IApi api = new CliEvents();
        var phases = new List<string>();
        api.BridgeEvent += ev =>
        {
            if (ev.Event is not ("game_started" or "game_exited")) return;
            phases.Add(ev.Event);
            throw new InvalidOperationException("broken lifecycle sink");
        };
        const string task = "fixture-lifecycle";
        await TipCL.App.Common.Launch.LaunchCore.RunAsync(new TaskProgress(task, api), default, api,
            PyDict.Of("instance", game.name, "version", Version, "account", "One"));
        Assert.Equal(new[] { "game_started", "game_exited" }, phases);
        Assert.Equal("One", Assert.Single(File.ReadAllLines(Transcript)));
        Assert.Null(TipCL.Core.Launcher.Ai.LaunchedGames.Get(task));
        Assert.False(TipCL.App.Common.Launch.LaunchCore.IsRunning);
    }

    private sealed class CliEvents : SilentApi, IApi
    {
        private event Action<ApiEvent>? Events;
        event Action<ApiEvent>? IApi.BridgeEvent { add => Events += value; remove => Events -= value; }
        void IApi.RaiseEvent(ApiEvent ev) => Events?.Invoke(ev);
    }
#endif

    [Fact]
    public void OnlyTheSyntheticChildReceivesTheCanaryWhileOfflineHooksContinueToRun()
    {
        if (OperatingSystem.IsWindows()) return;
        const string marker = "SYNTHETIC-CANARY";
        const string hookOwner = "fixture-privacy-observer";
        var game = InstallFixtures();
        string java = Py.S(VersionSettings.Load(game, Version).Get("java"));
        File.WriteAllText(java, "#!/bin/sh\nwhile [ \"$#\" -gt 0 ]; do\n" +
            "if [ \"$1\" = '--accessToken' ]; then case \"$2\" in " +
            marker + "|0) echo \"child-echo=$2\"; exit 0;; esac; fi\nshift\ndone\nexit 24\n");
        File.WriteAllText(Path.Combine(game.VersionsDir(), Version, Version + ".json"),
            """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":["--accessToken","${auth_access_token}"]}}""");
        Utils.WriteJson(Auth.ACCOUNTS_FILE, PyDict.Of("active", "One", "accounts", new List<object>
        {
            PyDict.Of("name", "One", "type", "offline"),
            PyDict.Of("name", "OnlineFixture", "type", "microsoft", "access_token", marker, "expires_at", Py.Time() + 3600)
        }));
        byte[] before = File.ReadAllBytes(Auth.ACCOUNTS_FILE);
        var registry = new CompositionHost(Profile);
#if WPF_CLIENT_TESTS
        using var scope = WpfLaunchWorkflowTests.Scope(registry);
        var bus = new EventBus();
        var api = new BackendApi(bus);
        string Run(string name)
        {
            var events = bus.Subscribe();
            try
            {
                var id = api.launch_game(game.name, Version, name, "", 1024L, 854L, 480L);
                Assert.True(Py.Truthy(api.wait_task(id, 25L).Get("ok")));
                var lines = new List<string>();
                while (events.TryTake(out var row)) lines.Add(PyJson.Dumps(row));
                return string.Join("\n", lines);
            }
            finally { bus.Unsubscribe(events); }
        }
#else
        using var scope = CompositionHost.UseForTests(registry);
        string Run(string name)
        {
            using var output = new StringWriter();
            var command = CommandLine.Parse(["-i", game.name, "launch", Version, "--account", name]);
            Assert.Equal(CliExit.Ok, CommandLine.Run(command, new CliEvents(), output));
            return output.ToString();
        }
#endif
        using var services = new DefaultServiceBundle(registry);
        var calls = new List<string>();
        PluginHooks.Register(hookOwner, "launch.before", 0, (data, _) => { calls.Add(PyJson.Dumps(data)); return data; });
        try
        {
            string online = Run("OnlineFixture");
            Assert.Empty(calls);
            Assert.Contains("child-echo=***", online);
            Assert.DoesNotContain(marker, online);
            Assert.Contains("child-echo=0", Run("One"));
            Assert.DoesNotContain(marker, Assert.Single(calls));
            Assert.Equal(before, File.ReadAllBytes(Auth.ACCOUNTS_FILE));
        }
        finally { PluginHooks.Unregister(hookOwner, "launch.before"); }
    }
}
