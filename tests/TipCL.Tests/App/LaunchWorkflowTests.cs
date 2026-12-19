using TipCL.App.Common;
using TipCL.App.Common.Launch;
using TipCL.App.Session;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class LaunchWorkflowTests : IDisposable
{
    private const string Id = "local-first-launch";
    private const string Owner = "community." + Id + "@1.0.0";
    private const string Key = "service.launch.workflow";
    private const string Version = "1.20.1";
    private readonly string _original = Utils.ROOT;
    private readonly string _dir = Directory.CreateTempSubdirectory("tipcl-workflow-").FullName;
    private readonly Action<string, string, string, PyDict> _failure = PluginHooks.OnFailure;
    private readonly Func<string, long?> _freeBytes = Preflight.FreeBytesHook;
    private readonly Instance _instance;
    private string Profile => Path.Combine(_dir, "composition.json");
    private string Transcript => Path.Combine(_dir, "launch.txt");
    private string GlobalMod => Path.Combine(_instance.path, "mods", "probe.jar");

    public LaunchWorkflowTests()
    {
        Utils.SetRoot(_dir);
        Config.Reset();
        Preflight.FreeBytesHook = _ => 8L << 30;
        _instance = new Instance(Instances.RootName());
        _instance.EnsureStandardDirs();
        Directory.CreateDirectory(Path.Combine(_instance.VersionsDir(), Version));
        VersionSettings.Save(_instance, Version, PyDict.Of("isolation", "none", "server", "saved.invalid",
            "port", 25567L, "window_mode", "fullscreen", "memory_mb", 1024L));
        Directory.CreateDirectory(GlobalMods.Root());
        File.WriteAllText(Path.Combine(GlobalMods.Root(), "probe.jar"), "test");
    }

    public void Dispose()
    {
        Preflight.FreeBytesHook = _freeBytes;
        PluginHooks.OnFailure = _failure;
        Utils.SetRoot(_original);
        Config.Reset();
        Directory.Delete(_dir, true);
    }

    private static string Package()
    {
        for (var p = new DirectoryInfo(AppContext.BaseDirectory); p != null; p = p.Parent)
        {
            string folder = Path.Combine(p.FullName, "plugins", "examples", Id);
            if (File.Exists(Path.Combine(folder, PluginManifest.FileName))) return folder;
        }
        throw new FileNotFoundException("Missing local-first-launch package");
    }

    private static void Approve(PluginHost host, CompositionHost registry)
    {
        host.Runtime.Locate = _ => throw new InvalidOperationException("No Node runtime allowed");
        var manager = host.Management();
        manager.Entries = () => throw new InvalidOperationException("No network allowed");
        using var review = manager.PrepareLocal(Package());
        manager.Execute(review);
        Assert.Empty(host.StateStore.Get(Id).GrantedPermissions);
        Assert.Throws<ValueError>(() => host.SetEnabled(Id, true));
        Assert.Throws<ValueError>(() => host.ApproveAndEnable(Id, [Key, "launcher"]));
        Assert.Throws<ValueError>(() => host.ApproveAndEnable(Id, [Key], "wrong-receipt"));
        Assert.Equal("running", host.ApproveAndEnable(Id, [Key], host.StateStore.Get(Id).ContentHash)["state"]);
        Assert.Equal(new[] { Key }, host.StateStore.Get(Id).GrantedPermissions);
        Assert.False(host.Runtime.HostRunning);
        Assert.Throws<PluginRpcException>(() => host.Runtime.RequireManifest(Id));
        Assert.Equal("tipcl.launch.workflow", registry.Provider(Key));
        registry.Select(Key, Owner);
        Assert.Equal("rules", LaunchWorkflow.Require().Kind);
    }

    [Fact]
    public void ReviewedRecipePreservesExplicitArgumentsAndDoesNotFallBackOnRevocation()
    {
        var registry = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(registry);
        using var bundle = new DefaultServiceBundle(registry);
        using var host = new PluginHost(new PluginDirs(_dir));
        Approve(host, registry);
        var versionFile = VersionSettings._file(_instance, Version);
        byte[] before = File.ReadAllBytes(versionFile);
        var options = LaunchFlow.Prepare(_instance, Version);
        Assert.Equal(new object[] { "--fullscreen" }, (List<object>)options["extra_game_args"]);
        Assert.Equal(0L, options["global_mods"]);
        Assert.False(File.Exists(GlobalMod));
        var explicitArgs = new object[] { "--server", "manual.invalid", "--port", "25566", "--fullscreen" };
        Assert.Equal(explicitArgs, (List<object>)LaunchFlow.Prepare(_instance, Version, explicitArgs)["extra_game_args"]);
        using (registry.Acquire(Key))
        {
            var snapshot = LaunchWorkflow.Require();
            Assert.Throws<InvalidOperationException>(() => registry.Select(Key, null));
            Assert.False(host.CanReload(Id));
            host.SetEnabled(Id, false);
            Assert.Contains(Key, registry.Pending);
            Assert.Throws<LaunchError>(() => snapshot.CheckActive());
            Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(_instance, Version));
        }
        Assert.False(File.Exists(GlobalMod));
        host.SetEnabled(Id, true);
        Assert.Equal("rules", LaunchWorkflow.Require().Kind);
        host.Uninstall(Id, false);
        Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(_instance, Version));
        registry.Select(Key, null);
        Assert.Equal("publisher", LaunchWorkflow.Require().Kind);
        var restored = LaunchFlow.Prepare(_instance, Version);
        Assert.Equal(new object[] { "--server", "saved.invalid", "--port", "25567", "--fullscreen" },
            (List<object>)restored["extra_game_args"]);
        Assert.Equal(1L, restored["global_mods"]);
        Assert.Equal("test", File.ReadAllText(GlobalMod));
        Assert.Equal(before, File.ReadAllBytes(versionFile));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnavailableOfficialCannotRunButApprovedWorkflowRemainsIndependent(bool tamper)
    {
        string path = Path.Combine(_dir, "launch-workflow.json");
        string shipped = Path.Combine(AppContext.BaseDirectory, "official-runtime", "launch-workflow.json");
        File.Copy(shipped, path);
        Assert.True(LaunchWorkflow.Load(path).Available);
        if (tamper) File.AppendAllText(path, " ");
        else File.Delete(path);
        Assert.Equal(tamper, File.Exists(path));
        var unavailable = LaunchWorkflow.Load(path);
        Assert.False(unavailable.Available);

        var registry = new CompositionHost();
        using var scope = CompositionHost.UseForTests(registry);
        using var unavailableDefault = registry.RegisterDefault(Key, "tipcl.launch.workflow", unavailable);
        using var host = new PluginHost(new PluginDirs(_dir));
        Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(_instance, Version));
        Assert.False(File.Exists(GlobalMod));
        Approve(host, registry);
        Assert.Equal(0L, LaunchFlow.Prepare(_instance, Version)["global_mods"]);
        host.SetEnabled(Id, false);
        registry.Select(Key, null);
        Assert.Throws<LaunchError>(() => LaunchFlow.Prepare(_instance, Version));
        Assert.False(File.Exists(GlobalMod));
    }

    [Theory]
    [InlineData("\"runtime\", \"workspace\"", "\"workspace\"")]
    [InlineData("\"runtime\", \"workspace\"", "\"runtime\"")]
    [InlineData("\"runtime\", \"workspace\"", "\"workspace\", \"runtime\", \"runtime\"")]
    [InlineData("\"runtime\", \"workspace\"", "\"beforeScript\", \"workspace\", \"runtime\", \"afterScript\"")]
    [InlineData("\"runtime\", \"workspace\"", "\"workspace\", \"runtime\", \"afterScript\"")]
    [InlineData("\"runtime\", \"workspace\"", "\"runtime\", \"workspace\", \"force\"")]
    [InlineData("\"defaults\": []", "\"defaults\": [\"downloadJava\", \"downloadJava\"]")]
    [InlineData("\"defaults\": []", "\"defaults\": [\"javaPath\"]")]
    [InlineData("\"defaults\": []", "\"defaults\": [], \"command\": \"refuse\"")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    [InlineData("[\"service.launch.workflow\"]", "[\"launcher\"]")]
    public void RejectsExecutionEscapesAndIncompleteOrAmbiguousRecipes(string oldText, string newText)
    {
        string text = File.ReadAllText(Path.Combine(Package(), PluginManifest.FileName));
        Assert.Contains(oldText, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(oldText, newText)));
    }

    [Fact]
    public void RuntimeFirstRejectionHappensBeforeMutationWithoutProvisioningOrScriptFallback()
    {
        var registry = new CompositionHost();
        using var scope = CompositionHost.UseForTests(registry);
        using var bundle = new DefaultServiceBundle(registry);
        using var host = new PluginHost(new PluginDirs(_dir));
        Approve(host, registry);
        Utils.WriteJson(Path.Combine(_instance.VersionsDir(), Version, Version + ".json"),
            PyDict.Of("id", Version, "javaVersion", PyDict.Of("majorVersion", 99999L)));
        VersionSettings.Save(_instance, Version, PyDict.Of("isolation", "all"));
        string saves = Path.Combine(_instance.VersionsDir(), Version, "saves");
        Assert.False(Directory.Exists(saves));
        var failure = Assert.Throws<LaunchError>(() => LaunchPreparation.Run(LaunchWorkflow.Require(),
            _instance, Version, VersionSettings.Load(_instance, Version), [], 1024L, "", _ => { },
            () => { }, () => { }, () => throw new InvalidOperationException("unexpected download")));
        Assert.Contains("99999", failure.Message);
        Assert.False(Directory.Exists(saves));
        Assert.False(File.Exists(GlobalMod));
    }

    [Fact]
    public async Task CancellationAndInvalidPreflightCannotBeBypassedByAWorkflow()
    {
        var registry = new CompositionHost();
        using var scope = CompositionHost.UseForTests(registry);
        using var bundle = new DefaultServiceBundle(registry);
        using var host = new PluginHost(new PluginDirs(_dir));
        Approve(host, registry);
        var api = new SilentApi();
        var args = PyDict.Of("instance", _instance.name, "version", Version);
        Task Run(CancellationToken token) => LaunchCore.RunAsync(new TaskProgress("blocked", api), token, api, args);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new CancellationToken(true)));
        await Assert.ThrowsAsync<LaunchError>(() => Run(CancellationToken.None));
        Assert.False(LaunchCore.IsRunning);
        Assert.False(File.Exists(GlobalMod));
        registry.Select(Key, null);
    }

    [Fact]
    public async Task PreviewWithNoVersionDoesNotProvisionExistingInstanceFolders()
    {
        string logs = Path.Combine(_instance.path, "logs");
        Directory.Delete(logs);
        var api = new InProcessApi();
        foreach (object args in new object[] { new { version = "" }, new { instance = _instance.name, version = "" } })
        {
            await Assert.ThrowsAsync<LaunchError>(() => api.CallAsync<List<object>>("build_launch_command", args));
            Assert.False(Directory.Exists(logs));
        }
    }

    [Fact]
    public Task PreviewAndExportHonorTheSelectionWithoutStartingAnyHostService() => TestApp.RunAsync(async () =>
    {
        var registry = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(registry);
        using var bundle = new DefaultServiceBundle(registry);
        using var host = new PluginHost(new PluginDirs(_dir));
        var api = new InProcessApi();
        string dir = Path.Combine(_instance.VersionsDir(), Version);
        File.WriteAllBytes(Path.Combine(dir, Version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(dir, Version + ".json"),
            """{"id":"1.20.1","javaVersion":{"majorVersion":17},"type":"release","mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":["--gameDir","${game_directory}"]}}""");
        string runtime = Path.Combine(Config.CONFIG.java_dir, "preview");
        string java = Path.Combine(Directory.CreateDirectory(Path.Combine(runtime, "bin")).FullName, "java");
        File.WriteAllText(java, "#!/bin/sh\necho invoked >> \"" + Transcript + "\"\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        VersionSettings.Save(_instance, Version, PyDict.Of("isolation", "all", "java", java,
            "pre_launch", $"\"{java}\" before", "post_launch", $"\"{java}\" after"));
        Utils.WriteJson(Auth.ACCOUNTS_FILE, PyDict.Of("active", "Fixture", "accounts", new List<object>
        {
            PyDict.Of("name", "Fixture", "type", "offline"),
            PyDict.Of("name", "Custom", "type", "offline", "skin_file", "custom.png"),
            PyDict.Of("name", "Online", "type", "microsoft", "access_token", "never-export")
        }));
        byte[] identities = File.ReadAllBytes(Auth.ACCOUNTS_FILE);
        Task<List<object>?> Preview(string account = "Fixture") => api.CallAsync<List<object>>("build_launch_command",
            new { instance = _instance.name, version = Version, account });
        var unknown = await Assert.ThrowsAsync<LaunchError>(() => Preview());
        Assert.Contains("Java", unknown.Message);
        Assert.False(File.Exists(Transcript));
        Utils.WriteJson(Path.Combine(runtime, "runtime.meta.json"), PyDict.Of("major", 17L));
        var official = await Preview();
        Assert.Contains("saved.invalid", official!);
        Assert.Contains(dir, official!);
        Assert.False(Directory.Exists(Path.Combine(dir, "saves")));
        Assert.False(Directory.Exists(Path.Combine(dir, "mods")));
        Assert.False(Directory.Exists(Installer.NativesDir(_instance, Version)));
        Approve(host, registry);
        var local = await Preview();
        Assert.DoesNotContain("--server", local!);
        Assert.Contains("--fullscreen", local!);
        var hook = McLauncher.OfflineSkinApiHook;
        int skinStarts = 0;
        try
        {
            McLauncher.OfflineSkinApiHook = _ => { skinStarts++; return ""; };
            await Assert.ThrowsAsync<LaunchError>(() => Preview("Custom"));
            Assert.Equal(0, skinStarts);
            var blocked = await Assert.ThrowsAsync<LaunchError>(() => Preview("Online"));
            Assert.DoesNotContain("never-export", blocked.Message);
            var cli = CommandLine.Parse(["-i", _instance.name, "launch", Version, "--account", "Online", "--print-command"]);
            using var output = new StringWriter();
            Assert.Equal(CliExit.Ok, CommandLine.Run(cli, new SilentApi(), output));
            Assert.DoesNotContain("never-export", output.ToString());
        }
        finally { McLauncher.OfflineSkinApiHook = hook; }

        string dest = Path.Combine(_dir, "run.sh");
        var task = await api.CallAsync<string>("export_launch_script", new { instance = _instance.name, version = Version, dest });
        try
        {
            for (int i = 0; i < 200 && TaskStore.Get(task!) is not { Finished: true }; i++) await Task.Delay(25);
            var row = TaskStore.Get(task!);
            Assert.True(row?.Success == true, row?.Status);
            string script = File.ReadAllText(dest);
            Assert.Contains(dir, script);
            Assert.DoesNotContain("--server", script);
            Assert.Contains("--fullscreen", script);
            Assert.DoesNotContain("never-export", script);
        }
        finally { TaskStore.Remove(task!); }
        host.SetEnabled(Id, false);
        await Assert.ThrowsAsync<LaunchError>(() => Preview());
        Assert.False(File.Exists(Transcript));
        Assert.Equal(identities, File.ReadAllBytes(Auth.ACCOUNTS_FILE));
        Assert.False(Directory.Exists(Installer.NativesDir(_instance, Version)));
        Assert.False(Directory.Exists(Path.Combine(dir, "mods")));
    });

    [Fact]
    public void ColdShortcutUsesTheExactReceiptAndLaunchesOnlyOneChildPerAttempt()
    {
        if (OperatingSystem.IsWindows()) return; // POSIX fake-java fixture.
        string java = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "bin")).FullName, "java");
        File.WriteAllText(java, "#!/bin/sh\nif [ \"$1\" = -version ]; then echo 'openjdk version \"17.0.9\"' >&2; exit 0; fi\n" +
            "echo \"$*\" >> \"" + Transcript + "\"\n" +
            "if [ -f \"" + Transcript + ".fail\" ]; then exit 13; fi\n");
        File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string folder = Path.Combine(_instance.VersionsDir(), Version);
        Directory.CreateDirectory(Path.Combine(folder, "natives"));
        File.WriteAllBytes(Path.Combine(folder, Version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(folder, Version + ".json"),
            """{"id":"1.20.1","javaVersion":{"majorVersion":17},"type":"release","mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":[]}}""");
        VersionSettings.Save(_instance, Version, PyDict.Of("java", java, "pre_launch", $"\"{java}\" before",
            "post_launch", $"\"{java}\" after"));
        new AccountManager().AddAccount(PyDict.Of("name", "Fixture", "type", "offline"));
        var registry = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(registry))
        using (new DefaultServiceBundle(registry))
        using (var host = new PluginHost(new PluginDirs(_dir)))
            Approve(host, registry);

        byte[] original = File.ReadAllBytes(Profile);
        var command = CommandLine.Parse(["-i", _instance.name, "launch", Version, "--account", "Fixture"]);
        string Cold(int expected, bool safe = false)
        {
            using var scope = CompositionHost.UseForTests(new CompositionHost(Profile, safe));
            using var output = new StringWriter();
            int result = CommandLine.Run(command, new SilentApi(), output);
            Assert.True(result == expected, output.ToString());
            Assert.False(LaunchCore.IsRunning);
            Assert.Equal(original, File.ReadAllBytes(Profile));
            return output.ToString();
        }

        Cold(CliExit.Ok);
        string first = Assert.Single(File.ReadAllLines(Transcript));
        Assert.Contains("example.Main", first);
        Assert.Contains("--fullscreen", first);
        Assert.DoesNotContain("--server", first);
        Assert.False(File.Exists(GlobalMod));
        File.WriteAllText(Transcript + ".fail", "");
        Assert.Contains("崩溃摘要:", Cold(CliExit.LaunchFailed));
        File.Delete(Transcript + ".fail");
        Assert.Equal(2, File.ReadAllLines(Transcript).Length);
        var dirs = new PluginDirs(_dir);
        var file = Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName);
        byte[] installed = File.ReadAllBytes(file);
        File.AppendAllText(file, " ");
        Cold(CliExit.LaunchFailed);
        File.WriteAllBytes(file, installed);
        var store = new PluginStateStore(dirs.StateFile);
        store.Update(Id, record => record.Enabled = false);
        Cold(CliExit.LaunchFailed);
        Assert.Equal(2, File.ReadAllLines(Transcript).Length);
        // Optional physical fault runs operate on isolated test output, never mutate the shipped file here.
        string? fault = Environment.GetEnvironmentVariable("TIPCL_TEST_LAUNCH_FAULT");
        if (fault is "missing" or "tampered")
        {
            string shipped = Path.Combine(AppContext.BaseDirectory, "official-runtime", "launch-workflow.json");
            Assert.Equal(fault == "tampered", File.Exists(shipped));
            Assert.False(LaunchWorkflow.Default.Available);
            Cold(CliExit.LaunchFailed, safe: true);
            Assert.Equal(2, File.ReadAllLines(Transcript).Length);
            Assert.False(File.Exists(GlobalMod));
            return;
        }
        Cold(CliExit.Ok, safe: true);
        string[] all = File.ReadAllLines(Transcript);
        Assert.Equal(5, all.Length);
        Assert.Equal("before", all[2]);
        Assert.Contains("--server saved.invalid --port 25567", all[3]);
        Assert.Equal("after", all[4]);
        Assert.True(File.Exists(GlobalMod));
    }
}
