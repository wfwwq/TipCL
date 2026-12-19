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
using Avalonia.Controls;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.App.Session;
#endif

namespace TipCL.Tests.App;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class PlaytimeSummaryTests : IDisposable
{
    private const string Id = "focused-playtime";
    private const string Key = "service.playtime.summary";
    private const string Owner = "community." + Id;

#if WPF_CLIENT_TESTS
    private readonly TestHome _home = new();
    private string Root => _home.Dir;
    private readonly Func<PluginDirs> _dirs = PluginAttachments.Dirs;
    private readonly Action<string, string> _error = PluginHooks.OnError;
#else
    private readonly string _original = Utils.ROOT;
    private string Root { get; } = Directory.CreateTempSubdirectory("tipcl-playtime-").FullName;
    private readonly Action<string, string, string, PyDict> _error = PluginHooks.OnFailure;
#endif
    private string Ledger => Path.Combine(Root, "playtime.json");
    private string Profile => Path.Combine(Root, "composition.json");

    public PlaytimeSummaryTests()
    {
        Utils.SetRoot(Root);
        Config.Reset();
    }

    public void Dispose()
    {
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
            string folder = Path.Combine(p.FullName, "plugins", "examples", Id);
            if (File.Exists(Path.Combine(folder, PluginManifest.FileName))) return folder;
        }
        throw new FileNotFoundException("Missing focused-playtime example");
    }

    private byte[] Seed()
    {
        // Lifetime counters include history no longer present in the session window.
        DateTime noon = DateTime.Today.AddHours(12);
        PyDict Row(string version, int days, int hours, long seconds, string field = "duration") =>
            PyDict.Of("version", version, "start", new DateTimeOffset(noon.AddDays(-days).AddHours(hours)).ToUnixTimeSeconds(),
                field, seconds);
        var alpha = PyDict.Of("total", 4321L, "versions", PyDict.Of("v1", 2041L, "v2", 2100L, "v3", 180L),
            "sessions", new List<object>
            {
                Row("v1", 31, 0, 600), Row("v1", 2, 0, 400), Row("v2", 2, 1, 900),
                Row("v2", 1, 0, 1200), Row("v3", 1, 2, 180)
            });
        var beta = PyDict.Of("total", 3000L, "versions", PyDict.Of("v4", 3000L),
            "sessions", new List<object> { Row("v4", 2, 0, 500, "seconds") });
        var gamma = PyDict.Of("total", 222L, "versions", PyDict.Of("legacy", 222L));
        Utils.WriteJson(Ledger, PyDict.Of("instances", PyDict.Of("alpha", alpha, "beta", beta, "gamma", gamma)));
        return File.ReadAllBytes(Ledger);
    }

    private static void CheckReports(object one, object all, object total)
    {
        Assert.True(Playtime.FilteredSummary);
        Assert.Equal(2600L, total);
        var instances = Assert.IsType<PyDict>(all);
        Assert.Equal(new[] { "alpha", "beta" }, instances.Keys);
        Assert.Equal(500L, Assert.IsType<PyDict>(instances["beta"])["total"]);
        foreach (var entry in new[] { one, instances["alpha"] })
        {
            var report = Assert.IsType<PyDict>(entry);
            Assert.Equal(2100L, report["total"]);
            var versions = Assert.IsType<PyDict>(report["versions"]);
            Assert.Equal("v2", Assert.Single(versions.Keys));
            Assert.Equal(2100L, versions["v2"]);
            var sessions = Assert.IsType<List<object>>(report["sessions"]).Cast<PyDict>();
            Assert.Equal(new object[] { 900L, 1200L }, sessions.Select(s => s.Get("duration")));
        }
    }

    private static void CheckUnavailable()
    {
        Assert.False(Playtime.SummaryAvailable);
        Assert.Equal(0L, Playtime.GetTotalPlaytime());
        Assert.Empty(Assert.IsType<PyDict>(Playtime.GetAllPlaytime()));
        Assert.Empty(Assert.IsType<List<object>>(Playtime.GetPlaytime("alpha")["sessions"]));
    }

    private static void CheckDefault(long expected)
    {
        var fault = Environment.GetEnvironmentVariable("TIPCL_TEST_PLAYTIME_FAULT");
        if (fault is "missing" or "tampered")
        {
            string path = Path.Combine(AppContext.BaseDirectory, "official-runtime", "playtime-summary.json");
            Assert.Equal(fault == "tampered", File.Exists(path));
            CheckUnavailable();
            return;
        }
        Assert.True(Playtime.SummaryAvailable);
        Assert.False(Playtime.FilteredSummary);
        Assert.Equal(expected, Playtime.GetTotalPlaytime());
    }

    [Theory]
    [InlineData("\"schema\": 1", "\"schema\": 2")]
    [InlineData("\"longestPerDay\"", "\"ledger\"")]
    [InlineData("\"longestPerDay\"", "\"unsupported\"")]
    [InlineData("\"withinDays\": 30", "\"withinDays\": -1")]
    [InlineData("\"withinDays\": 30", "\"withinDays\": 3651")]
    [InlineData("\"minSeconds\": 300", "\"minSeconds\": 1.5")]
    [InlineData("\"minSeconds\": 300", "\"minSeconds\": 300, \"maxSeconds\": 120")]
    [InlineData("\"include\": false", "\"include\": false, \"minSeconds\": 10")]
    [InlineData("\"include\": false", "\"include\": false, \"version\": \"private\"")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    [InlineData("[\"service.playtime.summary\"]", "[\"service.playtime.summary\", \"launcher\"]")]
    public void RejectsUnknownSchemaExecutableProvidersAndAmbiguousRules(string original, string replacement)
    {
        string json = File.ReadAllText(Path.Combine(Package(), PluginManifest.FileName));
        Assert.Contains(original, json);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(json.Replace(original, replacement)));
    }

    [Fact]
    public void ClearingAVersionRequiresAnInstanceAndPreservesOtherScopes()
    {
        byte[] original = Seed();
        Assert.Throws<ValueError>(() => Playtime.ClearPlaytime(null, "v1"));
        Assert.Throws<ValueError>(() => Playtime.ClearPlaytime("", "v1"));
        Assert.Equal(original, File.ReadAllBytes(Ledger));

        Playtime.ClearPlaytime("alpha", "missing");
        Assert.Equal(original, File.ReadAllBytes(Ledger));
        Playtime.ClearPlaytime("alpha", "v1");

        PyDict Instances() => Assert.IsType<PyDict>(Assert.IsType<PyDict>(Utils.ReadJson(Ledger))["instances"]);
        var alpha = Assert.IsType<PyDict>(Instances()["alpha"]);
        Assert.Equal(2280L, alpha["total"]);
        Assert.False(Assert.IsType<PyDict>(alpha["versions"]).ContainsKey("v1"));
        Assert.DoesNotContain(Assert.IsType<List<object>>(alpha["sessions"]).Cast<PyDict>(),
            session => Py.S(session.Get("version")) == "v1");
        Assert.Equal(3000L, Assert.IsType<PyDict>(Instances()["beta"])["total"]);

        Playtime.ClearPlaytime("alpha", "");
        Assert.Equal(new[] { "beta", "gamma" }, Instances().Keys);
        Playtime.ClearPlaytime("", "");
        Assert.Empty(Instances());
    }

#if WPF_CLIENT_TESTS
    [Fact]
    public void PhysicalDefaultAndColdApprovedViewDriveTheWpfBackendWithoutChangingRawData()
    {
        byte[] original = Seed();
        var dirs = new PluginDirs(Root);
        var registry = new CompositionHost(Profile);
        using (WpfLaunchWorkflowTests.Scope(registry))
        using (new DefaultServiceBundle(registry))
        {
            CheckDefault(7543L);
            var manager = new PluginManager(null, null, dirs);
            try { WpfLaunchWorkflowTests.Install(manager, registry, Id, Key); }
            finally { manager.Shutdown(TimeSpan.FromSeconds(1)); }
        }
        var cold = new CompositionHost(Profile);
        using var scope = WpfLaunchWorkflowTests.Scope(cold);
        using var bundle = new DefaultServiceBundle(cold);
        var restarted = new PluginManager(null, null, dirs);
        try
        {
            Assert.Contains(Key, cold.Pending);
            CheckUnavailable();
            typeof(PluginManager).GetMethod("RestoreLaunchWorkflow", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(restarted, Array.Empty<object>());
            Assert.Equal(Owner, cold.Provider(Key));
            Assert.False(restarted.HostRunning);
            var api = new BackendApi(new EventBus());
            CheckReports(api.get_playtime("alpha"), api.get_all_playtime(), api.get_total_playtime());
            restarted.SetEnabled(Id, false);
            CheckUnavailable();
            restarted.SetEnabled(Id, true);
            Assert.Equal(2600L, api.get_total_playtime());
            File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            restarted.Discover();
            restarted.LoadEnabled();
            CheckUnavailable();
            Assert.Equal(original, File.ReadAllBytes(Ledger));
            Playtime.RecordSession("alpha", "v3", 30L);
            cold.Select(Key, null);
            CheckDefault(7573L);
        }
        finally { restarted.Shutdown(TimeSpan.FromSeconds(1)); }
    }
#else
    private static void Approve(PluginHost host, CompositionHost registry, string? folder = null, string id = Id)
    {
        host.Runtime.Locate = _ => throw new InvalidOperationException("No Node runtime allowed");
        var manager = host.Management();
        manager.Entries = () => throw new InvalidOperationException("No network allowed");
        using var review = manager.PrepareLocal(folder ?? Package());
        manager.Execute(review);
        Assert.Empty(host.StateStore.Get(id).GrantedPermissions);
        Assert.Throws<ValueError>(() => host.ApproveAndEnable(id, [Key], "wrong-receipt"));
        host.ApproveAndEnable(id, [Key], host.StateStore.Get(id).ContentHash);
        Assert.Equal(new[] { Key }, host.StateStore.Get(id).GrantedPermissions);
        Assert.False(host.Runtime.HostRunning);
        registry.Select(Key, "community." + id + "@1.0.0");
    }

    [Fact]
    public async Task PhysicalDefaultAndReviewedRulesProjectTheRealApiWithoutChangingRawData()
    {
        byte[] original = Seed();
        var registry = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(registry);
        using var bundle = new DefaultServiceBundle(registry);
        using var host = new PluginHost(new PluginDirs(Root));
        CheckDefault(7543L);
        Approve(host, registry);
        Assert.Equal(Owner, registry.Provider(Key));
        var api = new InProcessApi();
        CheckReports((await api.CallAsync<PyDict>("get_playtime", new { instance = "alpha" }))!,
            (await api.CallAsync<PyDict>("get_all_playtime"))!, await api.CallAsync<long>("get_total_playtime"));
        host.SetEnabled(Id, false);
        CheckUnavailable();
        host.SetEnabled(Id, true);
        Assert.Equal(2600L, await api.CallAsync<long>("get_total_playtime"));
        Assert.Equal(original, File.ReadAllBytes(Ledger));
        Playtime.RecordSession("alpha", "v3", 30L);
        Assert.Equal(2600L, Playtime.GetTotalPlaytime());
        host.Uninstall(Id, false);
        CheckUnavailable();
        registry.Select(Key, null);
        CheckDefault(7573L);
        await api.CallAsync<object>("clear_playtime", new { instance = "alpha", version = "v1" });
        CheckDefault(5532L);
    }

    [Fact]
    public void IndependentlyAuthoredRangesUseFirstMatchAndSumInsteadOfALockedPreset()
    {
        byte[] original = Seed();
        var registry = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(registry);
        using var bundle = new DefaultServiceBundle(registry);
        using var host = new PluginHost(new PluginDirs(Root));
        const string id = "session-ranges";
        string folder = Directory.CreateDirectory(Path.Combine(Root, id)).FullName;
        string json = File.ReadAllText(Path.Combine(Package(), PluginManifest.FileName))
            .Replace(Id, id).Replace("longestPerDay", "sum")
            .Replace("\"minSeconds\": 300, \"withinDays\": 30", "\"minSeconds\": 300, \"maxSeconds\": 700, \"withinDays\": 90")
            .Replace("\"include\": false", "\"include\": true, \"minSeconds\": 1200 }, { \"include\": false");
        File.WriteAllText(Path.Combine(folder, PluginManifest.FileName), json);
        Approve(host, registry, folder, id);
        Assert.Equal(2700L, Playtime.GetTotalPlaytime()); // 600 + 400 + 1200 + 500
        Assert.Equal(2200L, Playtime.GetPlaytime("alpha")["total"]);
        Assert.Equal(original, File.ReadAllBytes(Ledger));
    }

    [Fact]
    public Task InstanceViewShowsSelectedVersionsAndRecentDurationsAndClearsRevokedRows() => TestApp.RunAsync(async () =>
    {
        Seed();
        var registry = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(registry);
        using var bundle = new DefaultServiceBundle(registry);
        using var host = new PluginHost(new PluginDirs(Root));
        Approve(host, registry);
        var view = new PlaytimeView();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        T Field<T>(string name) => (T)typeof(PlaytimeView).GetField(name, flags)!.GetValue(view)!;
        Task Reload() => (Task)typeof(PlaytimeView).GetMethod("ReloadAsync", flags)!.Invoke(view, null)!;
        var combo = Field<ComboBox>("_inst");
        var window = new Window { Content = view };
        try
        {
            window.Show();
            combo.Items.Add("alpha");
            combo.SelectedIndex = 0;
            await Reload();
            string?[] labels = Field<StackPanel>("_list").GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("v2", labels);
            Assert.DoesNotContain("versions", labels);
            Assert.Contains(labels, label => label?.EndsWith(Playtime.FormatDuration(900L)) == true);
            Assert.Equal(Playtime.FormatDuration(2100L), Field<TextBlock>("_total").Text);
            void AssertCleared()
            {
                Assert.Equal("—", Field<TextBlock>("_total").Text);
                Assert.Empty(Field<StackPanel>("_list").Children);
                Assert.Equal(Playtime.SummaryLabel, Field<TextBlock>("_caption").Text);
            }
            host.SetEnabled(Id, false);
            AssertCleared();
            host.SetEnabled(Id, true);
            await Reload();
            Assert.NotEmpty(Field<StackPanel>("_list").Children);
            // Block the previous generation until the revocation has completed.
            Task delayed;
            lock (typeof(Playtime).GetField("_lock", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!)
            {
                delayed = Reload();
                Assert.False(delayed.IsCompleted);
                host.SetEnabled(Id, false);
                AssertCleared();
            }
            await delayed;
            AssertCleared();
        }
        finally { window.Close(); }
    });

    private sealed class CliEvents : SilentApi, IApi
    {
        private event Action<ApiEvent>? Events;
        event Action<ApiEvent>? IApi.BridgeEvent { add => Events += value; remove => Events -= value; }
        void IApi.RaiseEvent(ApiEvent ev) => Events?.Invoke(ev);
    }

    [Fact]
    public void OnlyActualCliLaunchRestoresTheReviewedSummaryAndRecordsTrustedElapsedTime()
    {
        if (OperatingSystem.IsWindows()) return;
        const string version = "1.20.1";
        string java = Path.Combine(Directory.CreateDirectory(Path.Combine(Root, "bin")).FullName, "java");
        File.WriteAllText(java, "#!/bin/sh\nif [ \"$1\" = -version ]; then echo 'openjdk version \"17.0.9\"' >&2; exit 0; fi\nsleep 1.2\n");
        File.SetUnixFileMode(java, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var game = new Instance(Instances.RootName());
        game.EnsureStandardDirs();
        string dir = Path.Combine(game.VersionsDir(), version);
        Directory.CreateDirectory(Path.Combine(dir, "natives"));
        File.WriteAllBytes(Path.Combine(dir, version + ".jar"), [80, 75, 3, 4]);
        File.WriteAllText(Path.Combine(dir, version + ".json"),
            """{"id":"1.20.1","type":"release","javaVersion":{"majorVersion":17},"mainClass":"example.Main","libraries":[],"arguments":{"jvm":[],"game":[]}}""");
        VersionSettings.Save(game, version, PyDict.Of("java", java, "isolation", "none", "memory_mb", 1024L));
        new AccountManager().AddAccount(PyDict.Of("name", "Fixture", "type", "offline"));
        var dirs = new PluginDirs(Root);
        var registry = new CompositionHost(Profile);
        string caption;
        using (CompositionHost.UseForTests(registry))
        using (new DefaultServiceBundle(registry))
        using (var host = new PluginHost(dirs))
        {
            Approve(host, registry);
            caption = Playtime.SummaryLabel;
        }

        string Cold(bool printOnly)
        {
            using var scope = CompositionHost.UseForTests(new CompositionHost(Profile));
            using var output = new StringWriter();
            string[] args = ["-i", game.name, "launch", version, "--account", "Fixture"];
            var command = CommandLine.Parse(printOnly ? [.. args, "--print-command"] : args);
            Assert.Equal(CliExit.Ok, CommandLine.Run(command, new CliEvents(), output));
            return output.ToString();
        }
        using var baseline = CompositionHost.UseForTests(new CompositionHost());
        var free = Preflight.FreeBytesHook;
        try
        {
            Preflight.FreeBytesHook = _ => 8L << 30;
            Assert.DoesNotContain(caption, Cold(true));
            Assert.False(File.Exists(Ledger));
            Assert.Contains(caption, Cold(false));
            var summary = Playtime.GetPlaytime(game.name);
            Assert.InRange(Py.Int(summary["total"]), 1L, 299L);
            Assert.Single(Assert.IsType<List<object>>(summary["sessions"]));
            File.AppendAllText(Path.Combine(dirs.PluginDir(Id), PluginManifest.FileName), " ");
            using (CompositionHost.UseForTests(new CompositionHost(Profile)))
            using (new DefaultServiceBundle(CompositionHost.Current))
            {
                string unavailable = Playtime.SummaryLabel;
                CheckUnavailable();
                Assert.Contains(unavailable, Cold(false));
            }
            Assert.Equal(2, Assert.IsType<List<object>>(Playtime.GetPlaytime(game.name)["sessions"]).Count);
        }
        finally { Preflight.FreeBytesHook = free; }
    }
#endif
}
