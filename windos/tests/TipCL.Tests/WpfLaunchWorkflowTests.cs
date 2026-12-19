using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class WpfLaunchWorkflowTests
{
    private const string Id = "local-first-launch";
    private const string Key = "service.launch.workflow";
    private const string Owner = "community." + Id;
    private const string Version = "1.20.1";

    [Fact]
    public void CrashReportSelectionPreservesTaskKeysAndRequiresAnExactMatch()
    {
        var first = PyDict.Of("marker", "first");
        var latest = PyDict.Of("marker", "latest");
        var reports = PyDict.Of(Py.HashKey(7L), first, Py.HashKey("task-b"), latest);
        var select = typeof(BackendApi).GetMethod("SelectCrashReport", BindingFlags.NonPublic | BindingFlags.Static)!;
        PyDict Read(object taskId) => Assert.IsType<PyDict>(select.Invoke(null, new object[] { reports, taskId }));

        Assert.Same(first, Read(7L));
        Assert.Same(first, Read("7"));
        Assert.Same(latest, Read("task-b"));
        Assert.Same(latest, Read(""));
        Assert.Same(latest, Read(null));
        Assert.Empty(Read("missing"));
        Assert.Empty(Read(0L));
    }

    internal static IDisposable Scope(CompositionHost host) =>
        (IDisposable)typeof(CompositionHost).GetMethod("UseForTests",
            BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { host })!;

    internal static void Install(PluginManager manager, CompositionHost registry, string id = Id, string key = Key)
    {
        using var events = manager.Bus.Subscribe();
        try
        {
            manager.Market.InstallPackage(null, Package(id),
                new PluginMarket.InstallOptions { Source = "local", Verified = false, SkipConfirm = true });
            Assert.False(manager.State.Get(id).Enabled);
            Assert.Empty(manager.Granted(id));
            Assert.True(Py.Truthy(manager.SetEnabled(id, true).Get("pending")));
            PyDict consent = null;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var item))
                    if (item.Get("event") is "plugins.confirm")
                    {
                        consent = (PyDict)item.Get("data");
                        return true;
                    }
                return false;
            }, TimeSpan.FromSeconds(5)));
            Assert.Equal("declarative", consent.Get("runtime"));
            Assert.False(Py.Truthy(consent.Get("system")));
            Assert.True(manager.Reply(Py.S(consent.Get("request_id")), true));
            Assert.True(SpinWait.SpinUntil(() => manager.Get(id).State == "running", TimeSpan.FromSeconds(5)),
                manager.Get(id).Error);
            Assert.Equal(new[] { key }, manager.Granted(id));
            Assert.False(manager.HostRunning);
            Assert.Equal(key.Replace("service.", "tipcl."), registry.Provider(key));
            registry.Select(key, "community." + id + "@1.0.0");
        }
        finally { manager.Bus.Unsubscribe(events); }
    }

    private static string Package(string id)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "plugins", "examples", id);
            if (File.Exists(Path.Combine(path, PluginManifest.FileName))) return path;
        }
        throw new FileNotFoundException("Missing local package: " + id);
    }

    [Fact]
    public void BothWpfCommandViewsAndExporterAreReadOnlyApartFromTheRequestedFile()
    {
        using var home = new TestHome();
        Config.Reset();
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var registry = new CompositionHost(Path.Combine(home.Dir, "composition.json"));
        using var scope = Scope(registry);
        using var bundle = new DefaultServiceBundle(registry);
        var manager = new PluginManager(null, null, new PluginDirs(home.Dir));
        try
        {
            var game = new Instance(Instances.RootName());
            game.EnsureStandardDirs();
            string folder = Directory.CreateDirectory(Path.Combine(game.VersionsDir(), Version)).FullName;
            File.WriteAllBytes(Path.Combine(folder, Version + ".jar"), [80, 75, 3, 4]);
            File.WriteAllText(Path.Combine(folder, Version + ".json"),
                """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":["--gameDir","${game_directory}"]}}""");
            string runtime = Path.Combine(Config.CONFIG.java_dir, "preview");
            string java = Path.Combine(Directory.CreateDirectory(Path.Combine(runtime, "bin")).FullName, "java");
            string log = Path.Combine(home.Dir, "log.txt");
            File.WriteAllText(java, "#!/bin/sh\necho invoked >> \"" + log + "\"\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            VersionSettings.Save(game, Version, PyDict.Of("java", java, "server", "saved.invalid",
                "isolation", "all", "window_mode", "fullscreen", "pre_launch", $"\"{java}\" before"));
            new AccountManager().AddAccount(PyDict.Of("name", "Fixture", "type", "offline"));
            var api = new BackendApi(new EventBus());
            List<object> Build() => (List<object>)api.build_launch_command(game.name, Version, "Fixture", "", 1024L, 854L, 480L);
            string Get() => (string)api.get_launch_command(game.name, Version, "Fixture");
            Assert.Throws<LaunchError>(() => Get());
            Assert.Throws<LaunchError>(() => Build());
            Assert.False(File.Exists(log));
            Utils.WriteJson(Path.Combine(runtime, "runtime.meta.json"), PyDict.Of("major", 17L));
            Assert.Contains("saved.invalid", Get());
            Assert.Contains("saved.invalid", Build());
            Install(manager, registry);
            Assert.DoesNotContain("--server", Get());
            Assert.DoesNotContain("--server", Build());
            Assert.Contains("--fullscreen", Build());
            string dest = Path.Combine(home.Dir, "out.bat");
            var result = api.wait_task(api.export_launch_script(game.name, Version, dest), 10L);
            Assert.True(Py.Truthy(result.Get("ok")), Py.S(result.Get("message")));
            string script = File.ReadAllText(dest);
            Assert.Contains(folder, script);
            Assert.Contains("--fullscreen", script);
            Assert.DoesNotContain("--server", script);
            manager.SetEnabled(Id, false);
            Assert.Throws<LaunchError>(() => Get());
            Assert.Throws<LaunchError>(() => Build());
            Assert.False(File.Exists(log));
            Assert.False(Directory.Exists(Path.Combine(folder, "mods")));
            Assert.False(Directory.Exists(Path.Combine(folder, "saves")));
            Assert.False(Directory.Exists(Installer.NativesDir(game, Version)));
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
            Config.Reset();
        }
    }

    [Fact]
    public void InstallerColdShortcutAndRevocationUseTheWpfReceipt()
    {
        using var home = new TestHome();
        Config.Reset();
        string profile = Path.Combine(home.Dir, "composition.json");
        var dirs = new PluginDirs(home.Dir);
        var previous = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var free = Preflight.FreeBytesHook;
        try
        {
            Preflight.FreeBytesHook = _ => 8L << 30;
            var game = new Instance(Instances.RootName());
            game.EnsureStandardDirs();
            Directory.CreateDirectory(Path.Combine(game.VersionsDir(), Version));
            VersionSettings.Save(game, Version, PyDict.Of("isolation", "none", "server", "saved.invalid",
                "port", 25567L, "window_mode", "fullscreen", "memory_mb", 1024L));
            Directory.CreateDirectory(GlobalMods.Root());
            File.WriteAllText(Path.Combine(GlobalMods.Root(), "probe.jar"), "test");
            string copied = Path.Combine(game.path, "mods", "probe.jar");
            var host = new CompositionHost(profile);
            using (Scope(host))
            using (new DefaultServiceBundle(host))
            {
                var manager = new PluginManager(null, null, dirs);
                try { Install(manager, host); }
                finally { manager.Shutdown(TimeSpan.FromSeconds(1)); }
            }

            var cold = new CompositionHost(profile);
            using var scope = Scope(cold);
            using var bundle = new DefaultServiceBundle(cold);
            var restarted = new PluginManager(null, null, dirs);
            try
            {
                Assert.Contains(Key, cold.Pending);
                Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(game, Version));
                typeof(PluginManager).GetMethod("RestoreLaunchWorkflow", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(restarted, Array.Empty<object>());
                Assert.Equal(Owner, cold.Provider(Key));
                Assert.False(restarted.HostRunning);
                Assert.Equal(new object[] { "--fullscreen" }, (List<object>)LaunchFlow.Prepare(game, Version)["extra_game_args"]);
                Assert.False(File.Exists(copied));
                var manual = new object[] { "--server", "manual.invalid", "--fullscreen" };
                Assert.Equal(manual, (List<object>)LaunchFlow.Prepare(game, Version, manual)["extra_game_args"]);
                if (!OperatingSystem.IsWindows()) RunOfflineChild(game, home.Dir);

                restarted.SetEnabled(Id, false);
                Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(game, Version));
                restarted.SetEnabled(Id, true);
                Assert.Equal(Owner, cold.Provider(Key));
                File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
                restarted.Discover();
                restarted.LoadEnabled();
                Assert.Contains(Key, cold.Pending);
                Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(game, Version));
                Assert.False(File.Exists(copied));
                cold.Select(Key, null);
                string fault = Environment.GetEnvironmentVariable("TIPCL_TEST_LAUNCH_FAULT");
                if (fault is "missing" or "tampered")
                {
                    string shipped = Path.Combine(AppContext.BaseDirectory, "official-runtime", "launch-workflow.json");
                    Assert.Equal(fault == "tampered", File.Exists(shipped));
                    Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(game, Version));
                    Assert.False(File.Exists(copied));
                    return;
                }
                var restored = LaunchFlow.Prepare(game, Version);
                Assert.Equal(new object[] { "--server", "saved.invalid", "--port", "25567", "--fullscreen" },
                    (List<object>)restored["extra_game_args"]);
                Assert.Equal("test", File.ReadAllText(copied));
            }
            finally { restarted.Shutdown(TimeSpan.FromSeconds(1)); }
        }
        finally
        {
            PluginAttachments.Dirs = previous;
            PluginHooks.OnError = hook;
            Preflight.FreeBytesHook = free;
            Config.Reset();
        }
    }

    private static void RunOfflineChild(Instance game, string home)
    {
        if (OperatingSystem.IsWindows()) return; // POSIX fake-java; this is a net48 backend test, not a WPF desktop.
        string java = Path.Combine(Directory.CreateDirectory(Path.Combine(home, "bin")).FullName, "java");
        string log = Path.Combine(home, "args.txt");
        File.WriteAllText(java, "#!/bin/sh\nif [ \"$1\" = -version ]; then echo 'openjdk version \"17.0.9\"' >&2; exit 0; fi\n" +
            "echo \"$*\" >> \"" + log + "\"\n" +
            "if [ -f \"" + log + ".fail\" ]; then exit 13; fi\n");
        File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string dir = Path.Combine(game.VersionsDir(), Version);
        Directory.CreateDirectory(Path.Combine(dir, "natives"));
        File.WriteAllBytes(Path.Combine(dir, Version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(dir, Version + ".json"),
            """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":[]}}""");
        VersionSettings.Save(game, Version, PyDict.Of("java", java, "pre_launch", $"\"{java}\" before",
            "post_launch", $"\"{java}\" after"));
        new AccountManager().AddAccount(PyDict.Of("name", "Fixture", "type", "offline"));
        var bus = new EventBus();
        using var events = bus.Subscribe();
        try
        {
            var api = new BackendApi(bus);
            var taskId = api.launch_game(game.name, Version, "Fixture", "", 1024L, 854L, 480L);
            var deadline = DateTime.UtcNow.AddSeconds(35);
            int started = 0, exited = 0;
            PyDict result = null;
            while (DateTime.UtcNow < deadline && result == null)
            {
                if (!events.TryTake(out var item, 100)) continue;
                var data = (PyDict)item.Get("data");
                if (item.Get("event") is "game_started") started++;
                if (item.Get("event") is "game_exited") exited++;
                if (item.Get("event") is "finished" && Equals(data.Get("task_id"), taskId)) result = data;
            }
            Assert.NotNull(result);
            Assert.True(Py.Truthy(result.Get("success")), Py.S(result.Get("message")));
            Assert.Equal(1, started);
            Assert.Equal(1, exited);
            Assert.False(Py.Truthy(api.is_game_running()));
            string args = Assert.Single(File.ReadAllLines(log));
            Assert.Contains("example.Main", args);
            Assert.Contains("--fullscreen", args);
            Assert.DoesNotContain("--server", args);

            File.WriteAllText(log + ".fail", "");
            var failed = api.launch_game(game.name, Version, "Fixture", "", 1024L, 854L, 480L);
            var outcome = api.wait_task(failed, 20L);
            Assert.False(Py.Truthy(outcome.Get("timeout")));
            Assert.False(Py.Truthy(outcome.Get("ok")));
            var report = Assert.IsType<PyDict>(api.get_crash(failed));
            Assert.True(Py.Truthy(report.Get("is_crash")));
            Assert.Equal(13L, report.Get("exit_code"));
            Assert.False(Py.Truthy(api.is_game_running()));
            Assert.Equal(2, File.ReadAllLines(log).Length);
        }
        finally { bus.Unsubscribe(events); }
    }
}
