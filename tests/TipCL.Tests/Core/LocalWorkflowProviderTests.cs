using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Library;
using TipCL.Tests.App;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class LocalWorkflowProviderTests : IDisposable
{
    private const string Library = "rule-library", InstancesKey = "service.instances", SavesKey = "service.saves";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-local-workflows-").FullName;
    private readonly string _original = Utils.ROOT;

    public LocalWorkflowProviderTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
        Config.CONFIG.Set("instances_dir", Path.Combine(_home, "game"));
        Config.CONFIG.Set("default_instance", "Alpha");
        Directory.CreateDirectory(Instances.RootDir());
    }

    public void Dispose()
    {
        Utils.SetRoot(_original);
        Config.Reset();
        Directory.Delete(_home, true);
    }

    private static string Sample(string id)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "plugins", "examples", id, PluginManifest.FileName);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Missing example: " + id);
    }

    // Exercise the real local installer, consent check, persisted choice and shutdown on both hosts.
    private sealed class Session : IDisposable
    {
        internal readonly CompositionHost Host;
        private readonly IDisposable _scope, _bundle;
        private readonly PluginDirs _dirs;
#if WPF_CLIENT_TESTS
        private readonly PluginManager _plugins;
        private readonly Func<PluginDirs> _attachments = PluginAttachments.Dirs;
        private readonly Action<string, string> _hook = PluginHooks.OnError;
#else
        private readonly PluginHost _plugins;
        private readonly Action<string, string, string, PyDict> _hook = PluginHooks.OnFailure;
#endif
        internal Session(string home, bool safe = false)
        {
            Host = new CompositionHost(Path.Combine(home, "composition.json"), safeMode: safe);
            _dirs = new PluginDirs(home);
#if WPF_CLIENT_TESTS
            _scope = (IDisposable)typeof(CompositionHost).GetMethod("UseForTests", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object[] { Host })!;
            _plugins = new PluginManager(null, null, _dirs);
            _plugins.Discover();
#else
            _scope = CompositionHost.UseForTests(Host);
            _plugins = new PluginHost(_dirs);
#endif
            _bundle = new DefaultServiceBundle(Host);
            _plugins.LoadEnabled();
        }

        internal void Install(string id, params string[] capabilities)
        {
            var owner = "community." + id;
            string zip = Path.Combine(_dirs.Home, id + ".zip");
            ZipFile.CreateFromDirectory(Path.GetDirectoryName(Sample(id))!, zip);
#if WPF_CLIENT_TESTS
            _plugins.Market.InstallPackage(null, zip, new PluginMarket.InstallOptions { Verified = false, SkipConfirm = true });
            Assert.False(_plugins.State.Get(id).Enabled);
            Assert.Empty(_plugins.Granted(id));
            Assert.Throws<InvalidOperationException>(() => Host.Select(capabilities[0], owner));
            using var queue = _plugins.Bus.Subscribe();
            try
            {
                Assert.True(Py.Truthy(_plugins.SetEnabled(id, true).Get("pending")));
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    while (queue.TryTake(out var ev))
                    {
                        if (ev.Get("event") is not "plugins.confirm") continue;
                        var consent = Py.D(ev.Get("data"));
                        Assert.Equal("declarative", consent.Get("runtime"));
                        Assert.False(Py.Truthy(consent.Get("system")));
                        return _plugins.Reply(Py.S(consent.Get("request_id")), true);
                    }
                    return false;
                }, TimeSpan.FromSeconds(5)));
                Assert.True(SpinWait.SpinUntil(() => _plugins.Get(id).State == "running", TimeSpan.FromSeconds(5)), _plugins.Get(id).Error);
            }
            finally { _plugins.Bus.Unsubscribe(queue); }
            Assert.Equal(capabilities, _plugins.Granted(id));
            Assert.False(_plugins.HostRunning);
#else
            var lifecycle = _plugins.Management();
            lifecycle.Entries = () => throw new InvalidOperationException("Offline only.");
            using var plan = lifecycle.PrepareLocal(zip);
            lifecycle.Execute(plan);
            Assert.True(_plugins.StateStore.Get(id).RequiresConsent);
            Assert.Empty(_plugins.StateStore.Get(id).GrantedPermissions);
            Assert.Throws<InvalidOperationException>(() => Host.Select(capabilities[0], owner));
            Assert.Throws<ValueError>(() => _plugins.ApproveAndEnable(id, ["system"]));
            Assert.Equal("running", _plugins.ApproveAndEnable(id, capabilities).Get("state"));
            Assert.False(_plugins.Runtime.HostRunning);
#endif
            foreach (string key in capabilities)
            {
                Assert.NotEqual(owner, Host.Provider(key));
                Host.Select(key, owner);
                Assert.Equal(owner, Host.Provider(key));
            }
        }

        internal void Disable(string id) => _plugins.SetEnabled(id, false);

        internal void RemoveGrant(string id)
        {
#if WPF_CLIENT_TESTS
            _plugins.State.Update(id, r => r.GrantedPermissions.Clear());
#else
            _plugins.StateStore.Update(id, r => r.GrantedPermissions.Clear());
#endif
        }

        public void Dispose()
        {
#if WPF_CLIENT_TESTS
            _plugins.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = _attachments;
            PluginHooks.OnError = _hook;
#else
            _plugins.Dispose();
            PluginHooks.OnFailure = _hook;
#endif
            _bundle.Dispose();
            _scope.Dispose();
        }
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Payload(string name, string expected)
    {
        string runtime = Path.Combine(AppContext.BaseDirectory, "official-runtime", name + ".json");
        string source = Path.Combine(Path.GetDirectoryName(Sample(Library))!, "..", "..", "..", "official", name, "default.json");
        Assert.Equal(expected != "missing", File.Exists(runtime));
        if (File.Exists(runtime))
            Assert.Equal(expected == "publisher", SHA256.HashData(File.ReadAllBytes(source))
                .SequenceEqual(SHA256.HashData(File.ReadAllBytes(runtime))));
    }

    [Fact]
    public async Task ReviewedLibraryReordersBothRealListsAndPreservesPathsAndFallback()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_LIBRARY_PAYLOAD") ?? "publisher";
        Payload("instance-library", asset);
        Payload("save-catalog", asset);
        var a = Instances.CreateUniqueInstance("Alpha");
        Instances.CreateUniqueInstance("Coop Sky");
        Instances.CreateUniqueInstance("SMP Sea");
        string saves = Path.Combine(a.path, "saves");
        string backups = Saves.BackupsDir(a);
        Write(Path.Combine(saves, "Alpha Valley", "level.dat"), "unchanged");
        Write(Path.Combine(saves, "Zeta Valley", "level.dat"), "second");
        Directory.SetLastWriteTimeUtc(Path.Combine(saves, "Alpha Valley"), DateTime.UtcNow.AddDays(-1));
        var old = Saves.BackupSave(a, "Zeta Valley");
        File.SetLastWriteTimeUtc(Py.S(old["path"]), DateTime.UtcNow.AddDays(-1));
        var recent = Saves.BackupSave(a, "Alpha Valley");
        Assert.Equal(2, Directory.GetFiles(backups, "*.zip").Length);
        using var session = new Session(_home);
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        Task<List<object>> Read(string method) => Task.FromResult((List<object>)(method switch
        {
            "get_instances" => api.get_instances(),
            "list_saves" => api.list_saves(a.name),
            _ => api.list_save_backups(a.name)
        }));
#else
        async Task<List<object>> Read(string method) =>
            Assert.IsType<List<object>>(await InProcessApi.Instance.CallAsync<List<object>>(method, new { instance = a.name }));
#endif
        async Task<string[]> Names(string method) => (await Read(method)).Select(o => Py.S(Py.D(o)["name"])).ToArray();
        Assert.Equal(new[] { "game", "Alpha", "Coop Sky", "SMP Sea" }, await Names("get_instances"));
        Assert.Equal("Alpha Valley", (await Names("list_saves"))[0]);
        Assert.Equal(recent["name"], (await Names("list_save_backups"))[0]);
        session.Install(Library, InstancesKey, SavesKey);
        Assert.Equal(new[] { "game", "SMP Sea", "Coop Sky", "Alpha" }, await Names("get_instances"));
        Assert.Equal("Alpha", Instances.EffectiveDefault());
        Assert.Equal("Alpha-2", Instances.UniqueInstanceName("Alpha"));
        var worlds = await Names("list_saves");
        Assert.Equal(new[] { "Zeta Valley", "Alpha Valley" }, worlds);
        Assert.Equal(worlds, SaveManager.GroupsOf(a, a.name).Single().Worlds);
        Assert.Equal(old["name"], (await Names("list_save_backups"))[0]);
        Assert.Empty(Saves.ListBackups(a, "Valley"));
#if WPF_CLIENT_TESTS
        var rows = System.Text.Json.JsonSerializer.Deserialize<List<TipCL.Models.SaveRow>>(PyJson.Dumps(await Read("list_saves")),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal(worlds, rows!.Select(r => r.Name));
        Assert.All(rows, r => Assert.True(r.Mtime > 0));
#endif
        session.Disable(Library);
        Assert.Contains(InstancesKey, session.Host.Pending);
        Assert.Equal("Alpha", (await Names("get_instances"))[1]);
        Assert.Equal("Alpha Valley", (await Names("list_saves"))[0]);
        session.Host.Select(InstancesKey, null);
        session.Host.Select(SavesKey, null);
        Assert.Empty(session.Host.Pending);
        Assert.Equal("unchanged", File.ReadAllText(Path.Combine(saves, "Alpha Valley", "level.dat")));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("permission")]
    [InlineData("payload")]
    [InlineData("safe")]
    public void ColdLibraryUsesAReviewedPackageOnly(string state)
    {
        Instances.CreateUniqueInstance("Alpha");
        Instances.CreateUniqueInstance("SMP Sea");
        using (var install = new Session(_home))
        {
            install.Install(Library, InstancesKey, SavesKey);
            if (state == "permission") install.RemoveGrant(Library);
        }
        if (state == "payload") File.AppendAllText(Path.Combine(new PluginDirs(_home).PluginDir(Library), PluginManifest.FileName), " ");
        string path = Path.Combine(_home, "composition.json");
        byte[] original = File.ReadAllBytes(path);
        using var cold = new Session(_home, state == "safe");
        Assert.Equal(state == "valid" ? "SMP Sea" : "Alpha", Instances.ListInstances()[1]);
        Assert.Equal(state == "valid", cold.Host.Describe().Any(e => e.IsAdapter));
        if (state is "permission" or "payload") Assert.Contains(InstancesKey, cold.Host.Pending);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("\"tokens\"", "\"command\"")]
    [InlineData("\"SMP\", \"Coop\"", "\"SMP\", \"smp\"")]
    [InlineData("\"newest\"", "\"delete\"")]
    [InlineData("\"prioritize\":", "\"path\":")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"entry.js\"")]
    public void LibraryRulesNeverAcceptScriptFileOrMutationFields(string original, string replacement)
    {
        string text = File.ReadAllText(Sample(Library));
        Assert.Contains(original, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(original, replacement)));
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public Task LibrarySearchTextBoxUsesSelectedRulesThenDropsThemOnRevoke() => TestApp.RunAsync(async () =>
    {
        using var session = new Session(_home);
        var instance = Instances.CreateUniqueInstance("Alpha");
        Write(Path.Combine(instance.VersionsDir(), "blue-sky-fabric", "blue-sky-fabric.json"),
            """{"id":"blue-sky-fabric","type":"release","libraries":[]}""");
        var page = new LibraryPage();
        page.ShellAttach(null);
        await page.RefreshAsync();
        T Control<T>(string name) => (T)typeof(LibraryPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
        var query = Control<TextBox>("_search");
        var groups = Control<StackPanel>("_groupsHost");
        void Search(string text)
        {
            query.Text = text;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        Search("fabric blue");
        Assert.Empty(groups.Children);
        session.Install(Library, InstancesKey, SavesKey);
        Search("blue fabric");
        Assert.Single(groups.Children);
        session.Disable(Library);
        Search("fabric blue");
        Assert.Empty(groups.Children);
    });
#endif
}
