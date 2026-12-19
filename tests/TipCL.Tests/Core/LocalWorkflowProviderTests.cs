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
using TipCL.Core.Launcher.Rollback;
using Xunit;
#if !WPF_CLIENT_TESTS
using Avalonia.Controls;
using Avalonia.LogicalTree;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Rollback.Nbt;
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
        Assert.Equal(new long[] { 6, 9 }, rows.Select(r => r.Bytes));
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
    public Task ActiveLibrarySidebarRefreshesWhenItsInstanceProviderChanges() => TestApp.RunAsync(async () =>
    {
        using var session = new Session(_home);
        Instances.CreateUniqueInstance("Alpha");
        Instances.CreateUniqueInstance("SMP Sea");
        Config.CONFIG.Save();
        byte[] config = File.ReadAllBytes(Config.CONFIG_FILE);

        var page = new LibraryPage();
        page.ShellAttach(null);
        try
        {
            var folders = (StackPanel)typeof(LibraryPage)
                .GetField("_folders", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var standard = new[] { "game", "Alpha", "SMP Sea" };
            var community = new[] { "game", "SMP Sea", "Alpha" };
            string[] RenderedNames() => folders.Children.Select(row => row.GetLogicalDescendants()
                .OfType<TextBlock>().Single(text => standard.Contains(text.Text)).Text!).ToArray();

            async Task WaitFor(string[] expected)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!expected.SequenceEqual(RenderedNames()) && watch.Elapsed < TimeSpan.FromSeconds(5))
                    await Task.Delay(10);
                Assert.Equal(expected, RenderedNames());
            }

            await WaitFor(standard);
            session.Install(Library, InstancesKey, SavesKey);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await WaitFor(community);
            session.Disable(Library);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            await WaitFor(standard);
            Assert.Equal(config, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal("Alpha", Instances.EffectiveDefault());
        }
        finally { page.ShellDetach(); }
    });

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

    [Fact]
    public Task OpenSaveManagerReordersOnSelectionAndRevocationWithoutChangingFocus() => TestApp.RunAsync(async () =>
    {
        using var session = new Session(_home);
        var instance = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(instance.path, "saves");
        string older = Path.Combine(saves, "Alpha Valley", "level.dat");
        string newer = Path.Combine(saves, "Zeta Valley", "level.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(older)!);
        byte[] oldLevel = NbtIo.WriteGzip(new NbtCompound().Set("Data", new NbtCompound()
            .Set("LevelName", new NbtString("Alpha Valley"))
            .Set("Version", new NbtCompound().Set("Name", new NbtString("1.21.5")))));
        File.WriteAllBytes(older, oldLevel);
        Write(newer, "untouched newer world");
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(older)!, DateTime.UtcNow.AddDays(-2));
        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(newer)!, DateTime.UtcNow.AddDays(-1));
        session.Install(Library, InstancesKey, SavesKey);
        session.Host.Select(SavesKey, null);
        var owner = new Window { Width = 920, Height = 650 };
        owner.Show();
        var opened = TipCL.App.Pages.Version.SaveManagerDialog.ShowAsync(instance.name, "", "Alpha Valley", owner);
        try
        {
            var panel = Assert.Single(owner.OwnedWindows);
            async Task Check(string first)
            {
                for (int i = 0; i < 200; i++)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    string? top = panel.GetLogicalDescendants().OfType<Border>()
                        .Where(row => row.Name == "SaveWorldRow")
                        .SelectMany(row => row.GetLogicalDescendants().OfType<TextBlock>())
                        .Select(text => text.Text)
                        .FirstOrDefault(text => !string.IsNullOrEmpty(text));
                    if (top == first && panel.GetLogicalDescendants().OfType<TextBlock>()
                        .Any(text => text.Text == "1.21.5")) return;
                    await Task.Delay(15);
                }
                Assert.Fail("Expected first world " + first + " with Alpha Valley still selected in details. Text: " +
                    string.Join(", ", panel.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)));
            }
            await Check("Alpha Valley");
            session.Host.Select(SavesKey, "community." + Library);
            await Check("Zeta Valley");
            session.Disable(Library);
            await Check("Alpha Valley");
        }
        finally
        {
            foreach (Window panel in owner.OwnedWindows.ToArray()) panel.Close();
            await opened;
            owner.Close();
        }
        session.Host.Select(SavesKey, null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal(oldLevel, File.ReadAllBytes(older));
        Assert.Equal("untouched newer world", File.ReadAllText(newer));
    });

    [Fact]
    public Task LibrarySaveSearchDropsHiddenWorldActionsAndBatchChecksWhenTheProviderChanges() => TestApp.RunAsync(async () =>
    {
        using var session = new Session(_home);
        var instance = Instances.CreateUniqueInstance("Alpha");
        Write(Path.Combine(instance.path, "saves", "Blue-Sky", "level.dat"), "world");
        var type = typeof(TipCL.App.Pages.Version.SaveManagerDialog);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var dialog = Activator.CreateInstance(type, flags, null,
            new object[] { instance.name, "", "Blue-Sky", (Func<string, string, WorldSummary>)((dir, folder) => SaveManager.Describe(dir, folder)) }, null)!;
        T Field<T>(string name) => (T)type.GetField(name, flags)!.GetValue(dialog)!;
        type.GetMethod("Build", flags)!.Invoke(dialog, null);
        var query = Field<TextBox>("_search");
        var tree = Field<StackPanel>("_tree");
        var buttons = Field<List<Button>>("_batchButtons");
        var selected = Field<HashSet<string>>("_checked");
        void Search(string text)
        {
            query.Text = text;
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        await (Task)type.GetMethod("ReloadAsync", flags)!.Invoke(dialog, new object[] { true })!;
        Search("Sky Blue");
        Assert.DoesNotContain(tree.Children, row => row.Name == "SaveWorldRow");
        session.Install(Library, InstancesKey, SavesKey);
        Search("Blue Sky");
        var row = Assert.Single(tree.Children, child => child.Name == "SaveWorldRow");
        var check = Assert.Single(row.GetLogicalDescendants().OfType<CheckBox>());
        check.IsChecked = true;
        check.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Single(selected);
        Assert.Contains(buttons, b => b.IsEnabled);
        session.Disable(Library);
        Search("Sky Blue");
        Assert.DoesNotContain(tree.Children, child => child.Name == "SaveWorldRow");
        Assert.Empty(selected);
        Assert.All(buttons, b => Assert.False(b.IsEnabled));
        Assert.Equal("", Field<string>("_world"));
        Search("");
        Assert.Single(tree.Children, child => child.Name == "SaveWorldRow");
        Assert.Empty(selected);
    });
#endif

    [Fact]
    public void BackupListRejectsMissingExplicitVersionRatherThanShowingSharedBackups()
    {
        Config.CONFIG.Set("default_isolation", "none");
        var inst = Instances.CreateUniqueInstance("Alpha");
        const string sharedArchive = "World-20261201-000000.zip";
        const string isolatedArchive = "World-20261202-000000.zip";
        string shared = Path.Combine(inst.path, "backups", sharedArchive);
        string isolated = Path.Combine(inst.VersionsDir(), "Isolated", "backups", isolatedArchive);
        Write(shared, "shared metadata");
        Write(isolated, "isolated metadata");
        Write(Path.Combine(inst.VersionsDir(), "Isolated", "tipcl.json"), """{"isolation":"all"}""");
        Write(Path.Combine(inst.VersionsDir(), "Shared", "tipcl.json"), """{"isolation":"none"}""");

        string ListName(object version = null) =>
            Py.S(Py.D(Assert.Single(Saves.ListBackups(inst, "World", version))).Get("name"));

        Assert.Equal(sharedArchive, ListName());
        Assert.Equal(sharedArchive, ListName(""));
        Assert.Equal(sharedArchive, ListName("Shared"));
        Assert.Equal(isolatedArchive, ListName("Isolated"));
        var error = Assert.Throws<SaveError>(() => Saves.ListBackups(inst, "World", "Missing"));
        Assert.Equal(I18nCore.Tr("存档目录已变更，请刷新后重试。"), error.Message);
        Assert.Equal("shared metadata", File.ReadAllText(shared));
        Assert.Equal("isolated metadata", File.ReadAllText(isolated));
    }

    private const string Archive = "rule-safekeeping", BackupKey = "service.saves.backup", RestoreKey = "service.saves.restore";

    private static async Task<PyDict> RestoreApi(Instance inst, string backup, bool overwrite, string version = "")
    {
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        return await Task.Run(() => Assert.IsType<PyDict>(api.restore_save_backup(inst.name, backup, version, overwrite)));
#else
        return Assert.IsType<PyDict>(await InProcessApi.Instance.CallAsync<PyDict>("restore_save_backup",
            new { instance = inst.name, backup_name = backup, version, overwrite }));
#endif
    }

    private const string PreferCopyPackage = "rule-copy-first-restore";

    [Fact]
    public async Task ReviewedRestoreDefaultSuggestsCopyWithoutGrantingOverwrite()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_RESTORE_PAYLOAD") ?? "publisher";
        Payload("save-restore", asset);
        bool trusted = asset == "publisher";
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        string live = Path.Combine(version, "saves", "World", "level.dat");
        string zipPath, zipName;
        using (var initial = new Session(_home))
        {
            Assert.Equal((trusted, trusted), SaveBackups.OverwriteOptions);
            var snapshot = Saves.BackupSave(inst, "World", "Original");
            zipName = Py.S(snapshot["name"]);
            zipPath = Py.S(snapshot["path"]);
            initial.Install(PreferCopyPackage, RestoreKey);
        }

        using var session = new Session(_home);
        Assert.Equal("community." + PreferCopyPackage, session.Host.Provider(RestoreKey));
        Assert.Equal((trusted, false), SaveBackups.OverwriteOptions);
        byte[] previous = File.ReadAllBytes(zipPath);
        Write(live, "current world");
        var copy = await RestoreApi(inst, zipName, SaveBackups.OverwriteOptions.Suggested, "Original");
        Assert.Equal("World-还原", Py.S(copy["name"]));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(Py.S(copy["path"]), "level.dat")));
        Assert.Equal("current world", File.ReadAllText(live));
        Assert.Equal(previous, File.ReadAllBytes(zipPath));

        if (trusted)
        {
            var overwrite = await RestoreApi(inst, zipName, true, "Original");
            Assert.Equal("private world", File.ReadAllText(live));
            using var safety = ZipFile.OpenRead(Py.S(overwrite["safety_backup_path"]));
            using var data = new StreamReader(safety.GetEntry("World/level.dat")!.Open());
            Assert.Equal("current world", data.ReadToEnd());
        }
        else
        {
            await Assert.ThrowsAsync<SaveError>(() => RestoreApi(inst, zipName, true, "Original"));
            Assert.Equal("current world", File.ReadAllText(live));
            Assert.Single(Directory.GetFiles(Path.Combine(version, "backups"), "*.zip"));
        }

        session.Disable(PreferCopyPackage);
        Assert.Equal((false, false), SaveBackups.OverwriteOptions);
        Assert.Contains(RestoreKey, session.Host.Pending);
        await Assert.ThrowsAsync<SaveError>(() => RestoreApi(inst, zipName, true, "Original"));
        Assert.Equal(previous, File.ReadAllBytes(zipPath));
        session.Host.Select(RestoreKey, null);
        Assert.Equal((trusted, trusted), SaveBackups.OverwriteOptions);
    }

    [Theory]
    [InlineData("\"preferCopy\": true", "\"preferCopy\": \"yes\"")]
    [InlineData("\"preferCopy\": true", "\"preferCopy\": true, \"authorizeOverwrite\": true")]
    public void RestoreSuggestionCannotCarryOverwritePermission(string field, string invalid)
    {
        string manifest = File.ReadAllText(Sample(PreferCopyPackage));
        Assert.Contains(field, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(field, invalid)));
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public Task SaveManagerRestorePickerUsesTheCopySuggestionWithoutDisablingExplicitChoice() => TestApp.RunAsync(async () =>
    {
        using var session = new Session(_home);
        session.Install(PreferCopyPackage, RestoreKey);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        Saves.BackupSave(inst, "World", "Original");
        string live = Path.Combine(version, "saves", "World", "level.dat");
        Write(live, "current");
        var owner = new Window { Width = 600, Height = 500 };
        owner.Show();
        var panelTask = TipCL.App.Pages.Version.SaveManagerDialog.ShowAsync(inst.name, "Original", "World", owner);
        try
        {
            var manager = Assert.Single(owner.OwnedWindows);
            static async Task Until(Func<bool> ready)
            {
                var end = DateTime.UtcNow.AddSeconds(8);
                while (!ready() && DateTime.UtcNow < end)
                {
                    Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }
                Assert.True(ready(), "Timed out waiting for the restore dialog.");
            }
            static void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Button? restore = null;
            await Until(() => (restore = manager.GetLogicalDescendants().OfType<Button>().SingleOrDefault(b =>
                Avalonia.Automation.AutomationProperties.GetName(b) == I18nCore.Tr("从备份恢复…"))) != null);
            Click(restore!);
            await Until(() => manager.OwnedWindows.Any());
            var picker = Assert.Single(manager.OwnedWindows);
            var overwrite = Assert.Single(picker.GetLogicalDescendants().OfType<CheckBox>());
            Assert.True(overwrite.IsEnabled);
            Assert.False(overwrite.IsChecked ?? true);
            Click(Assert.Single(picker.GetLogicalDescendants().OfType<Button>(), b => Equals(b.Content, I18nCore.Tr("恢复"))));
            string copy = Path.Combine(version, "saves", "World-还原", "level.dat");
            await Until(() => File.Exists(copy));
            Assert.Equal("private world", File.ReadAllText(copy));
            Assert.Equal("current", File.ReadAllText(live));
        }
        finally
        {
            foreach (var manager in owner.OwnedWindows.ToArray())
            {
                foreach (var picker in manager.OwnedWindows.ToArray()) picker.Close();
                manager.Close();
            }
            owner.Close();
            await panelTask;
        }
    });
#endif

    [Fact]
    public async Task SelectedBackupRestoresCaseRenamedWorldButNeverItsDistinctCaseSibling()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        string saves = Path.Combine(version, "saves");
        string historical = Path.Combine(saves, "World");
        string selected = Path.Combine(saves, "world");
        string other = Path.Combine(saves, "Other", "level.dat");
        Write(other, "unconfirmed target");
        string shared = Path.Combine(inst.path, "saves", "world", "level.dat");
        Write(shared, "unselected shared world");
        var backup = Saves.BackupSave(inst, "World", "Original");
        string name = Py.S(backup["name"]);
        string archive = Py.S(backup["path"]);
        byte[] archiveBytes = File.ReadAllBytes(archive);

        // Two moves make the spelling physical even on case-insensitive filesystems.
        string staging = Path.Combine(saves, "rename-staging");
        Directory.Move(historical, staging);
        Directory.Move(staging, selected);
        Assert.Contains("world", Directory.EnumerateDirectories(saves).Select(Path.GetFileName));
        Assert.DoesNotContain("World", Directory.EnumerateDirectories(saves).Select(Path.GetFileName));
        string current = Path.Combine(selected, "level.dat");
        Write(current, "current renamed world");

#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        Task<List<object>> List() => Task.Run(() => Assert.IsType<List<object>>(api.list_save_backups(inst.name, "world", "Original")));
        Task<PyDict> Restore(string folder, bool overwrite = true) => Task.Run(() =>
            Assert.IsType<PyDict>(api.restore_selected_save_backup(inst.name, name, folder, saves, archive, "Original", overwrite)));
#else
        Assert.False(PluginLauncherCatalog.Supports("restore_selected_save_backup"));
        async Task<List<object>> List() => Assert.IsType<List<object>>(await InProcessApi.Instance.CallAsync<List<object>>(
            "list_save_backups", new { instance = inst.name, name = "world", version = "Original" }));
        async Task<PyDict> Restore(string folder, bool overwrite = true) => Assert.IsType<PyDict>(await InProcessApi.Instance.CallAsync<PyDict>(
            "restore_selected_save_backup", new { instance = inst.name, backup_name = name, version = "Original", world = folder, overwrite,
                saves_dir = saves, archive_path = archive }));
#endif
        Assert.Equal(name, Py.D(Assert.Single(await List()))["name"]);
        await Assert.ThrowsAsync<SaveError>(() => Restore("Other"));
        await Assert.ThrowsAsync<SaveError>(() => Restore("Missing"));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(archive)!, "*.zip"));
        Assert.Equal("unconfirmed target", File.ReadAllText(other));

        var copy = await Restore("world", overwrite: false);
        Assert.Equal("world-还原", Py.S(copy["name"]));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(Py.S(copy["path"]), "level.dat")));
        Assert.Equal("current renamed world", File.ReadAllText(current));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(archive)!, "*.zip"));

        var restored = await Restore("world");
        Assert.Equal(selected, Py.S(restored["path"]));
        Assert.Equal("private world", File.ReadAllText(current));
        Assert.DoesNotContain("World", Directory.EnumerateDirectories(saves).Select(Path.GetFileName));
        using (var old = ZipFile.OpenRead(Py.S(restored["safety_backup_path"])))
        using (var text = new StreamReader(old.GetEntry("world/level.dat")!.Open()))
            Assert.Equal("current renamed world", text.ReadToEnd());

        // On a case-sensitive volume a new sibling with the old spelling
        // must immediately make the same historical archive ineligible here.
        if (!Directory.Exists(historical))
        {
            string sibling = Path.Combine(historical, "level.dat");
            Write(sibling, "distinct sibling");
            Write(current, "protected current world");
            Assert.DoesNotContain(await List(), row => Py.S(Py.D(row)["name"]) == name);
            await Assert.ThrowsAsync<SaveError>(() => Restore("world", overwrite: false));
            await Assert.ThrowsAsync<SaveError>(() => Restore("world"));
            Assert.Equal("protected current world", File.ReadAllText(current));
            Assert.Equal("distinct sibling", File.ReadAllText(sibling));
        }
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(archive)!, "*.zip").Length);
        Assert.Equal("unselected shared world", File.ReadAllText(shared));
        Assert.Equal(archiveBytes, File.ReadAllBytes(archive));
        Assert.Empty(Directory.GetDirectories(saves, ".restore-*"));
    }

    [Fact]
    public async Task RestorePickerRejectsSharedArchiveAfterSelectedVersionStopsIsolatingSaves()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        const string version = "Original";
        string saves = Path.Combine(VersionFixture(inst), "saves");
        string sharedSaves = Path.Combine(inst.path, "saves");
        string live = Path.Combine(saves, "World", "level.dat");
        string sharedLive = Path.Combine(sharedSaves, "World", "level.dat");
        Write(sharedLive, "historical shared data");
        string selected = Py.S(Saves.BackupSave(inst, "World", version)["path"]);
        string name = Path.GetFileName(selected);
        string shared = Path.Combine(Saves.BackupsDir(inst), name);
        string sharedSnapshot = Py.S(Saves.BackupSave(inst, "World")["path"]);
        if (sharedSnapshot != shared) File.Move(sharedSnapshot, shared);
        byte[] selectedBytes = File.ReadAllBytes(selected), sharedBytes = File.ReadAllBytes(shared);
        Write(live, "private live world");
        Write(sharedLive, "shared live world");

#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        Task<PyDict> ListRow() => Task.Run(() => Assert.IsType<PyDict>(
            Assert.Single(Assert.IsType<List<object>>(api.list_save_backups(inst.name, "World", version)))));
        Task ChangeScope(string isolation) => Task.Run(() =>
            api.save_version_settings(inst.name, version, PyDict.Of("isolation", isolation)));
        Task<PyDict> Restore(string archive, bool overwrite) => Task.Run(() =>
            Assert.IsType<PyDict>(api.restore_selected_save_backup(inst.name, name, "World", saves, archive, version, overwrite)));
#else
        async Task<PyDict> ListRow() => Assert.IsType<PyDict>(Assert.Single(Assert.IsType<List<object>>(
            await InProcessApi.Instance.CallAsync<List<object>>("list_save_backups", new { instance = inst.name, name = "World", version }))));
        Task ChangeScope(string isolation) => InProcessApi.Instance.CallAsync<PyDict>(
            "save_version_settings", new { instance = inst.name, version, data = new { isolation } });
        async Task<PyDict> Restore(string archive, bool overwrite) => Assert.IsType<PyDict>(
            await InProcessApi.Instance.CallAsync<PyDict>("restore_selected_save_backup", new
            {
                instance = inst.name, backup_name = name, version, world = "World", overwrite,
                saves_dir = saves, archive_path = archive
            }));
#endif
        // The open picker has a version-scoped row and immutable saves directory.
        var chosen = await ListRow();
        Assert.Equal(name, Py.S(chosen["name"]));
        string chosenPath = Py.S(chosen["path"]);
        Assert.Equal(selected, chosenPath);
        await ChangeScope("none");
        var moved = await ListRow();
        Assert.Equal(name, Py.S(moved["name"]));
        Assert.Equal(shared, Py.S(moved["path"]));
        Assert.Equal(sharedSaves, Worlds.SavesRoot(inst, version));
        await Assert.ThrowsAsync<SaveError>(() => Restore(chosenPath, overwrite: false));
        await Assert.ThrowsAsync<SaveError>(() => Restore(chosenPath, overwrite: true));
        Assert.Single(Directory.GetDirectories(sharedSaves));
        Assert.Single(Directory.GetDirectories(saves));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(shared)!, "*.zip"));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(selected)!, "*.zip"));
        Assert.Equal("private live world", File.ReadAllText(live));
        Assert.Equal("shared live world", File.ReadAllText(sharedLive));

        await ChangeScope("all");
        // A row listed only during the shared interval cannot authorize a private read either.
        await Assert.ThrowsAsync<SaveError>(() => Restore(Py.S(moved["path"]), overwrite: false));
        var result = await Restore(chosenPath, overwrite: false);
        Assert.Equal("private world", File.ReadAllText(Path.Combine(Py.S(result["path"]), "level.dat")));
        Assert.Equal(saves, Path.GetDirectoryName(Py.S(result["path"])));
        Assert.Equal("private live world", File.ReadAllText(live));
        Assert.Equal("shared live world", File.ReadAllText(sharedLive));
        Assert.Equal(selectedBytes, File.ReadAllBytes(selected));
        Assert.Equal(sharedBytes, File.ReadAllBytes(shared));
    }

    [Fact]
    public async Task ClassicRestoreCanRecoverAnAbsentWorldButNotFromADifferentBackupDirectory()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        const string version = "Original";
        string versionDir = VersionFixture(inst);
        string saves = Path.Combine(versionDir, "saves");
        var row = Assert.IsType<PyDict>(Saves.BackupSave(inst, "World", version));
        string name = Py.S(row["name"]), archive = Py.S(row["path"]);
        string sharedSaves = Path.Combine(inst.path, "saves");
        string sharedLive = Path.Combine(sharedSaves, "World", "level.dat");
        Write(sharedLive, "the shared world is not selected");
        string sharedZip = Py.S(Saves.BackupSave(inst, "World")["path"]);
        string homonym = Path.Combine(Path.GetDirectoryName(sharedZip)!, name);
        if (sharedZip != homonym) File.Move(sharedZip, homonym);
        Directory.Move(Path.Combine(saves, "World"), Path.Combine(versionDir, "world-before-restore"));
        Assert.Empty(Directory.GetDirectories(saves));

#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        Task<PyDict> Confirm() => Task.Run(() => Assert.IsType<PyDict>(
            api.restore_classic_save_backup(inst.name, name, saves, archive, version, false)));
#else
        Task<PyDict> Confirm() => TipCL.App.Pages.Version.SavesRestore.RestoreAsync(
            inst.name, version, name, overwrite: false, shown: (saves, archive));
#endif
        // The list row was chosen before confirming. The displayed version still
        // exists, but the same name now resolves to a different backup directory.
        VersionSettings.Save(inst, version, PyDict.Of("isolation", "none"));
        Assert.Equal(inst.path, VersionSettings.GameDir(inst, version));
        await Assert.ThrowsAsync<SaveError>(Confirm);
        Assert.Equal("the shared world is not selected", File.ReadAllText(sharedLive));
        Assert.Single(Directory.GetDirectories(sharedSaves));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(homonym)!, "*.zip"));
        Assert.Empty(Directory.GetDirectories(saves));

        VersionSettings.Save(inst, version, PyDict.Of("isolation", "all"));
        var restored = await Confirm();
        Assert.Equal(Path.Combine(saves, "World"), Py.S(restored["path"]));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(saves, "World", "level.dat")));
        Assert.Equal("the shared world is not selected", File.ReadAllText(sharedLive));
        Assert.Equal("", Py.S(restored["safety_backup"]));
    }

    [Fact]
    public async Task DesktopArchiveFallbackKeepsTheSelectedVersionAndNeverReplacesALiveWorld()
    {
        string backupAsset = Environment.GetEnvironmentVariable("TIPCL_TEST_BACKUP_PAYLOAD") ?? "publisher";
        string restoreAsset = Environment.GetEnvironmentVariable("TIPCL_TEST_RESTORE_PAYLOAD") ?? "publisher";
        Payload("save-backup", backupAsset);
        Payload("save-restore", restoreAsset);
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        string saves = Path.Combine(version, "saves");
        string live = Path.Combine(saves, "World", "level.dat");
        string shared = Path.Combine(inst.path, "saves", "World", "level.dat");
        const string selected = "Original";
        string region = new string('r', 131072);
        Write(Path.Combine(saves, "World", "region", "r.0.0.mca"), region);
        Write(shared, "shared untouched");

#if WPF_CLIENT_TESTS
        await AwaitTask(api => api.backup_save(inst.name, "World", selected));
#else
        await AwaitTask("backup_save", new { instance = inst.name, name = "World", version = selected });
#endif
        string dir = Path.Combine(version, "backups");
        string archivePath = Assert.Single(Directory.GetFiles(dir, "*.zip"));
        using (var archive = ZipFile.OpenRead(archivePath))
        {
            using var input = new StreamReader(archive.GetEntry("World/level.dat")!.Open());
            Assert.Equal("private world", input.ReadToEnd());
            var entry = archive.GetEntry("World/region/r.0.0.mca")!;
            Assert.True(entry.CompressedLength < 4096);
            using var chunks = new StreamReader(entry.Open());
            Assert.Equal(region, chunks.ReadToEnd());
        }
        byte[] original = File.ReadAllBytes(archivePath);
        string backup = Path.GetFileName(archivePath);
        Write(live, "newer live world");
        string occupied = Path.Combine(saves, "World-Recovery");
        Write(Path.Combine(occupied, "level.dat"), "already here");

        if (restoreAsset != "publisher")
        {
            await Assert.ThrowsAsync<SaveError>(() => RestoreApi(inst, backup, true, selected));
            Assert.Single(Directory.GetFiles(dir, "*.zip"));
        }
        string target = Path.Combine(saves, restoreAsset == "publisher" ? "World-还原" : "World-Recovery2");
        Assert.Equal(target, Py.S(SaveBackups.PlanRestore(inst, backup, selected, false)["target_path"]));
        Assert.Equal(target, Py.S((await RestoreApi(inst, backup, false, selected))["path"]));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(target, "level.dat")));
        Assert.Equal(region, File.ReadAllText(Path.Combine(target, "region", "r.0.0.mca")));
        Assert.Equal("newer live world", File.ReadAllText(live));
        Assert.Equal("already here", File.ReadAllText(Path.Combine(occupied, "level.dat")));
        Assert.Equal("shared untouched", File.ReadAllText(shared));
        Assert.Equal(original, File.ReadAllBytes(archivePath));
        Assert.Single(Directory.GetFiles(dir, "*.zip"));
        Assert.Empty(Directory.GetDirectories(saves, ".restore-*"));
    }

    [Fact]
    public async Task ReviewedArchiveRulesChangeZipEntriesAndRealRestoreWithoutGainingOverwrite()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_ARCHIVE_PAYLOAD") ?? "publisher";
        Payload("save-backup", asset);
        Payload("save-restore", asset);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(inst.path, "saves");
        string data = Path.Combine(saves, "Sky", "level.dat");
        Write(data, "first");
        string region = new string('z', 131072);
        Write(Path.Combine(saves, "Sky", "region", "r.0.0.mca"), region);
        Write(Path.Combine(saves, "Sky", "region", "small.mca"), region.Substring(0, 8192));
        static long Packed(PyDict info, string name)
        {
            using var archive = ZipFile.OpenRead(Py.S(info["path"]));
            Assert.Equal(3, archive.Entries.Count);
            return archive.GetEntry("Sky/region/" + name)!.CompressedLength;
        }

        using (var initial = new Session(_home))
        {
            var original = Saves.BackupSave(inst, "Sky");
            Assert.True(Packed(original, "r.0.0.mca") < 4096);
            initial.Install(Archive, BackupKey, RestoreKey);
        }
        using var session = new Session(_home);
        Assert.Equal("community." + Archive, session.Host.Provider(BackupKey));
        Assert.False(SaveBackups.AllowsOverwrite);
        bool observed = false;
        var backup = Saves.BackupSave(inst, "Sky", on_progress: (_, _, _) =>
        {
            observed = true;
            Assert.Throws<InvalidOperationException>(() => session.Host.Select(BackupKey, null));
        });
        Assert.True(observed);
        Assert.True(Packed(backup, "r.0.0.mca") >= region.Length);
        Assert.True(Packed(backup, "small.mca") < 4096);
        string name = Py.S(backup["name"]);
        File.WriteAllText(data, "current");
        string copy = Path.Combine(saves, "Sky-副本");
        var args = PyDict.Of("instance", inst.name, "backup_name", name, "overwrite", false);
#if WPF_CLIENT_TESTS
        var targets = TipCL.Core.Launcher.Ai.Tools.AffectedPaths("restore_save_backup", args, inst.name);
#else
        var targets = TipCL.Core.Launcher.Ai.PerfSavesTools.AffectedPaths("restore_save_backup", args, inst.name);
#endif
        Assert.Equal(copy, Assert.Single(targets!));
        Assert.False(Directory.Exists(copy));
        Assert.Throws<SaveError>(() => SaveBackups.PlanRestore(inst, name, null, true));
        await Assert.ThrowsAsync<SaveError>(() => RestoreApi(inst, name, true));
        Assert.Equal("current", File.ReadAllText(data));
        Assert.Equal(copy, (await RestoreApi(inst, name, false))["path"]);
        Assert.Equal("first", File.ReadAllText(Path.Combine(copy, "level.dat")));
        Assert.Equal(region, File.ReadAllText(Path.Combine(copy, "region", "r.0.0.mca")));
        Assert.Equal("Sky-副本2", SaveBackups.PlanRestore(inst, name, null, false)["target"]);
        Assert.Equal(2, Saves.ListBackups(inst, "Sky").Count);
        session.Disable(Archive);
        Assert.Contains(RestoreKey, session.Host.Pending);
        Assert.Throws<SaveError>(() => Saves.RestoreBackup(inst, name, overwrite: true));
        Assert.Equal("Sky-Recovery", SaveBackups.PlanRestore(inst, name, null, false)["target"]);
        Assert.True(Packed(Saves.BackupSave(inst, "Sky"), "r.0.0.mca") < 4096);
        session.Host.Select(RestoreKey, null);
        Assert.Equal(asset == "publisher" ? "Sky-还原" : "Sky-Recovery", SaveBackups.PlanRestore(inst, name, null, false)["target"]);
        Assert.Equal("current", File.ReadAllText(data));
    }

    [Theory]
    [InlineData("approved")]
    [InlineData("receipt")]
    [InlineData("one-grant")]
    [InlineData("revoked")]
    public async Task ArchiveReceiptSurvivesColdStartOnlyWithBothOriginalGrants(string state)
    {
        Payload("save-backup", "publisher");
        Payload("save-restore", "publisher");
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        const string selected = "Original";
        string world = Path.Combine(version, "saves", "World");
        string original = Path.Combine(world, "level.dat");
        string shared = Path.Combine(inst.path, "saves", "World", "level.dat");
        string region = new string('r', 131072);
        Write(Path.Combine(world, "region", "r.0.0.mca"), region);
        Write(shared, "unselected world");
        string backups = Path.Combine(version, "backups");
        string profile = Path.Combine(_home, "composition.json");
        var dirs = new PluginDirs(_home);
        string manifest = Path.Combine(dirs.PluginDir(Archive), PluginManifest.FileName);
        const string owner = "community." + Archive;

        async Task<string> Backup()
        {
            string[] before = Directory.Exists(backups) ? Directory.GetFiles(backups, "*.zip") : Array.Empty<string>();
#if WPF_CLIENT_TESTS
            await AwaitTask(api => api.backup_save(inst.name, "World", selected));
#else
            await AwaitTask("backup_save", new { instance = inst.name, name = "World", version = selected });
#endif
            return Assert.Single(Directory.GetFiles(backups, "*.zip").Except(before, StringComparer.Ordinal));
        }

        long VerifyZip(string path, string level)
        {
            using var zip = ZipFile.OpenRead(path);
            using var summary = new StreamReader(zip.GetEntry("World/level.dat")!.Open());
            Assert.Equal(level, summary.ReadToEnd());
            var regionEntry = zip.GetEntry("World/region/r.0.0.mca")!;
            using var chunks = new StreamReader(regionEntry.Open());
            Assert.Equal(region, chunks.ReadToEnd());
            return regionEntry.CompressedLength;
        }

        static PyDict Review(PyDict document) => Py.D(Py.D(document["plugins"])[Archive]);
        byte[] choice, payload, stockBytes;
        string stock;
        using (var first = new Session(_home))
        {
            Assert.Equal((true, true), SaveBackups.OverwriteOptions);
            stock = await Backup();
            Assert.True(VerifyZip(stock, "private world") < 4096);
            stockBytes = File.ReadAllBytes(stock);

            first.Install(Archive, BackupKey, RestoreKey);
            choice = File.ReadAllBytes(profile);
            payload = File.ReadAllBytes(manifest);
            if (state == "revoked") first.Disable(Archive);
            Assert.Equal(choice, File.ReadAllBytes(profile));
        }

        // Corrupt only the stored approval, not the reviewed package or the
        // world. An omitted grant cannot mount the remaining half of this ZIP.
        var savedState = Assert.IsType<PyDict>(Utils.ReadJson(dirs.StateFile));
        var review = Review(savedState);
        string correctReceipt = Py.S(review["manifestHash"]);
        Assert.NotEmpty(correctReceipt);
        Assert.Equal(new[] { BackupKey, RestoreKey }, Py.ListOr(review["grantedPermissions"]).Select(Py.S).ToArray());
        Assert.Equal(state != "revoked", Py.Truthy(review["enabled"]));
        if (state == "receipt")
        {
            review["manifestHash"] = new string('0', correctReceipt.Length);
            Utils.WriteJson(dirs.StateFile, savedState);
        }
        else if (state == "one-grant")
        {
            review["grantedPermissions"] = Py.L(BackupKey);
            Utils.WriteJson(dirs.StateFile, savedState);
        }

        bool approved = state == "approved";
        using var cold = new Session(_home);
        Assert.Equal(approved, cold.Host.Provider(BackupKey) == owner);
        Assert.Equal(approved, cold.Host.Provider(RestoreKey) == owner);
        Assert.Equal(approved ? 2 : 0, cold.Host.Describe().Count(e => e.IsAdapter && e.Provider == owner));
        Assert.Equal(!approved, cold.Host.Pending.Contains(BackupKey));
        Assert.Equal(!approved, cold.Host.Pending.Contains(RestoreKey));
        Assert.Equal((false, false), SaveBackups.OverwriteOptions);
        Write(original, "playing world");
        string archive = await Backup();
        long bytes = VerifyZip(archive, "playing world");
        Assert.True(approved ? bytes >= region.Length : bytes < 4096);

        string name = Path.GetFileName(stock);
        string[] before = Directory.GetFiles(backups, "*.zip");
        await Assert.ThrowsAsync<SaveError>(() => RestoreApi(inst, name, true, selected));
        Assert.Equal(before.OrderBy(x => x), Directory.GetFiles(backups, "*.zip").OrderBy(x => x));
        var copy = await RestoreApi(inst, name, false, selected);
        Assert.Equal(approved ? "World-副本" : "World-Recovery", Py.S(copy["name"]));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(Py.S(copy["path"]), "level.dat")));
        Assert.Equal("playing world", File.ReadAllText(original));
        Assert.Equal("unselected world", File.ReadAllText(shared));
        Assert.Equal(stockBytes, File.ReadAllBytes(stock));
        Assert.Equal(payload, File.ReadAllBytes(manifest));
        Assert.Equal(choice, File.ReadAllBytes(profile));
        var loaded = Review(Assert.IsType<PyDict>(Utils.ReadJson(dirs.StateFile)));
        Assert.Equal(Py.S(review["manifestHash"]), Py.S(loaded["manifestHash"]));
        Assert.Equal(Py.ListOr(review["grantedPermissions"]).Select(Py.S).OrderBy(x => x),
            Py.ListOr(loaded["grantedPermissions"]).Select(Py.S).OrderBy(x => x));

        if (state == "revoked")
        {
            cold.Host.Select(BackupKey, null);
            cold.Host.Select(RestoreKey, null);
            Assert.Equal((true, true), SaveBackups.OverwriteOptions);
            var restored = await RestoreApi(inst, name, true, selected);
            Assert.Equal("private world", File.ReadAllText(original));
            Assert.True(VerifyZip(Py.S(restored["safety_backup_path"]), "playing world") < 4096);
            Assert.Equal(stockBytes, File.ReadAllBytes(stock));
            Assert.Equal("unselected world", File.ReadAllText(shared));
        }
    }

    [Fact]
    public async Task OverwriteCreatesExactlyOneSafetyZipAfterValidationOrLeavesTheWorldUntouched()
    {
        using var session = new Session(_home);
        session.Install(Archive, BackupKey, RestoreKey);
        session.Host.Select(BackupKey, null);
        session.Host.Select(RestoreKey, null);
        string before = session.Host.ExportJson();
        var inst = Instances.CreateUniqueInstance("Alpha");
        string world = Path.Combine(inst.path, "saves", "Sky");
        string data = Path.Combine(world, "level.dat");
        Write(data, "previous");
        var source = Saves.BackupSave(inst, "Sky");
        string name = Py.S(source["name"]);
        Write(data, "current");
        Assert.Throws<OperationCanceledException>(() => SaveBackups.RestoreWithSafetyBackup(inst, name, null, true,
            (_, _, _) =>
            {
                Assert.True(WorldLocks.IsBusy(world));
                Assert.Throws<InvalidOperationException>(() => session.Host.Select(RestoreKey, "community." + Archive));
                throw new OperationCanceledException();
            }));
        Assert.Equal(before, session.Host.ExportJson());
        session.Host.Select(RestoreKey, "community." + Archive);
        Assert.Equal("community." + Archive, session.Host.Provider(RestoreKey));
        session.Host.Select(RestoreKey, null);
        Assert.Equal("current", File.ReadAllText(data));
        Assert.Single(Saves.ListBackups(inst));
        Assert.True(SaveBackups.AllowsOverwrite);
        Assert.Empty(Directory.GetFiles(Saves.BackupsDir(inst), "*.part"));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(world)!, ".restore-*"));
        using (var bad = ZipFile.Open(Path.Combine(Saves.BackupsDir(inst), "bad.zip"), ZipArchiveMode.Create))
        {
            bad.CreateEntry("Sky/level.dat");
            bad.CreateEntry("../outside");
        }
        Assert.Throws<InvalidDataException>(() => Saves.RestoreBackup(inst, "bad.zip", target_name: "Sky", overwrite: true));
        Assert.Equal("current", File.ReadAllText(data));
        Assert.Single(Saves.ListBackups(inst, "Sky"));
        Assert.False(File.Exists(Path.Combine(inst.path, "outside")));
        var result = await RestoreApi(inst, name, true);
        Assert.Equal("previous", File.ReadAllText(data));
        Assert.Equal(2, Saves.ListBackups(inst, "Sky").Count);
        Assert.NotEqual(name, result["safety_backup"]);
        using var safety = ZipFile.OpenRead(Py.S(result["safety_backup_path"]));
        using var read = new StreamReader(safety.GetEntry("Sky/level.dat")!.Open());
        Assert.Equal("current", read.ReadToEnd());
        Assert.False(WorldLocks.IsBusy(world));
    }

    [Theory]
    [InlineData("level.dat")]
    [InlineData("region/late.mca")]
    public void ArchiveChangesWhileWritingAbortTheSafetyZipBeforeReplacement(string changed)
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string world = Path.Combine(inst.path, "saves", "Sky");
        string level = Path.Combine(world, "level.dat");
        Write(level, "before");
        var backup = Saves.BackupSave(inst, "Sky");
        Write(level, "current");
        string late = Path.Combine(world, changed);
        Assert.Throws<IOException>(() => SaveBackups.RestoreWithSafetyBackup(inst, Py.S(backup["name"]), null, true,
            (_, done, total) =>
            {
                if (done == total) Write(late, "still playing");
            }));
        Assert.Equal("still playing", File.ReadAllText(late));
        Assert.Equal(changed == "level.dat" ? "still playing" : "current", File.ReadAllText(level));
        Assert.Single(Saves.ListBackups(inst));
        Assert.Empty(Directory.GetFiles(Saves.BackupsDir(inst), "*.part"));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(world)!, ".restore-*"));
        Assert.False(WorldLocks.IsBusy(world));
    }

    [Fact]
    public void ArchiveCancellationDuringTheLastProgressEventNeverPublishesTheZip()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string world = Path.Combine(inst.path, "saves", "Sky");
        Write(Path.Combine(world, "level.dat"), "save");
        using var cts = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => Saves.BackupSave(inst, "Sky", null, (_, done, total) =>
        {
            if (done == total) cts.Cancel();
        }, cts.Token));
        Assert.True(cts.IsCancellationRequested);
        Assert.Empty(Saves.ListBackups(inst));
        Assert.Empty(Directory.GetFiles(Saves.BackupsDir(inst), "*.part"));
        Assert.False(WorldLocks.IsBusy(world));
        Assert.Equal("save", File.ReadAllText(Path.Combine(world, "level.dat")));
    }

    [Fact]
    public void ArchiveAmbiguityAndRealSessionLocksRejectRestoresWithoutCreatingASafetyZip()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string root = Path.Combine(inst.path, "saves");
        string world = Path.Combine(root, "Sky");
        string level = Path.Combine(world, "level.dat");
        Write(level, "before");
        var backup = Saves.BackupSave(inst, "Sky");
        Write(level, "live");
        using (var held = File.Open(Path.Combine(world, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => Saves.BackupSave(inst, "Sky"));
            Assert.Throws<IOException>(() => Saves.RestoreBackup(inst, backup["name"], overwrite: true));
        }
        using (var zip = ZipFile.Open(Path.Combine(Saves.BackupsDir(inst), "ambiguous.zip"), ZipArchiveMode.Create))
        {
            zip.CreateEntry("One/level.dat");
            zip.CreateEntry("Two/level.dat");
        }
        Assert.Throws<SaveError>(() => Saves.RestoreBackup(inst, "ambiguous.zip", target_name: "Sky", overwrite: true));
        Assert.Single(Saves.ListBackups(inst, "Sky"));
        Assert.Equal("live", File.ReadAllText(level));
        Assert.Single(Directory.GetDirectories(root));
        Assert.False(WorldLocks.IsBusy(world));
    }

    [Fact]
    public void ReviewedAiRestoreRejectsRetargetingBeforeItWritesOrBacksUp()
    {
        using var session = new Session(_home);
        session.Install(Archive, BackupKey, RestoreKey);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string world = Path.Combine(inst.path, "saves", "Sky");
        Write(Path.Combine(world, "level.dat"), "before");
        var source = Saves.BackupSave(inst, "Sky");
        Write(Path.Combine(world, "level.dat"), "after");
        const string tool = "restore_save_backup";
        var args = PyDict.Of("instance", inst.name, "backup_name", source.Get("name"), "overwrite", false);
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        var preview = TipCL.Core.Launcher.Ai.Preview.ChangePreview(api, tool, args);
        object Restore() => TipCL.Core.Launcher.Ai.ExtraTools.Run(api, tool, args);
#else
        var preview = TipCL.Core.Launcher.Ai.PerfSavesPreview.ChangePreview(tool, args, inst.name);
        object Restore() => TipCL.Core.Launcher.Ai.PerfSavesTools.Restore(args, inst.name);
#endif
        Assert.NotNull(preview);
        Assert.Contains(Py.ListOr(preview!.Get("lines")), line => Py.S(line).Contains("Sky-副本"));
        Assert.DoesNotContain(_home, PyJson.Dumps(args));
        Write(Path.Combine(world + "-副本", "marker"), "late");
        Assert.Throws<SaveError>(() => Restore());
        Assert.Equal("late", File.ReadAllText(Path.Combine(world + "-副本", "marker")));
        Assert.False(Directory.Exists(world + "-副本2"));
        Assert.Single(Saves.ListBackups(inst));
        Assert.Equal("after", File.ReadAllText(Path.Combine(world, "level.dat")));
        Directory.Move(world + "-副本", world + "-occupied");
        Restore();
        Assert.Equal("before", File.ReadAllText(Path.Combine(world + "-副本", "level.dat")));
        Assert.Equal(2, Saves.ListBackups(inst, "Sky").Count);
    }

    [Fact]
    public void LateCollisionAndInterruptedRecoveryNeverEraseAnOccupiedDestination()
    {
        using var session = new Session(_home);
        session.Install(Archive, BackupKey, RestoreKey);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(inst.path, "saves");
        string data = Path.Combine(saves, "Sky", "level.dat");
        Write(data, "before");
        string zip = Py.S(Saves.BackupSave(inst, "Sky")["name"]);
        Write(data, "after");
        string target = Path.Combine(saves, "Sky-副本");
        Assert.Throws<IOException>(() => SaveBackups.RestoreWithSafetyBackup(inst, zip, null, false, (_, _, _) =>
        {
            Assert.True(WorldLocks.IsBusy(target));
            Assert.True(WorldLocks.IsBusy(Path.GetDirectoryName(data)!));
            Write(Path.Combine(target, "other.txt"), "late");
        }));
        Assert.Equal("late", File.ReadAllText(Path.Combine(target, "other.txt")));
        Assert.Equal("after", File.ReadAllText(data));
        Assert.False(Directory.Exists(target + "2"));
        Assert.False(WorldLocks.IsBusy(target));
        string journal = Path.Combine(saves, ".restore-interrupted");
        Write(Path.Combine(journal, "p", "level.dat"), "recoverable");
        Write(Path.Combine(journal, "u", "candidate"), "retain");
        Write(Path.Combine(journal, "restore.json"), """{"target":"Sky-副本","started":42}""");
        Assert.Equal(0, Saves.RecoverInterruptedRestores(saves));
        Directory.Move(target, target + "-occupied");
        using (new FileStream(WorldLocks.LockFilePath(target), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(0, Saves.RecoverInterruptedRestores(saves));
        Assert.Equal(1, Saves.RecoverInterruptedRestores(saves));
        Assert.Equal("recoverable", File.ReadAllText(Path.Combine(target, "level.dat")));
        Assert.Equal("retain", File.ReadAllText(Path.Combine(journal, "u", "candidate")));
    }

    [Theory]
    [InlineData("\"副本\"", "\"../other\"")]
    [InlineData("\"copyOnly\": true", "\"overwrite\": true")]
    [InlineData("\"minBytes\": 32768", "\"minBytes\": -1")]
    [InlineData("\"store\"", "\"exclude\"")]
    [InlineData("\"require\": \"world\"", "\"skipValidation\": true")]
    public void ArchiveManifestCannotChoosePathsSkipContentOrGrantOverwrite(string original, string replacement)
    {
        string text = File.ReadAllText(Sample(Archive));
        Assert.Contains(original, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(original, replacement)));
    }

    private const string Lifecycle = "rule-local-instance";
    private const string CopyKey = "service.instances.copy", RepairKey = "service.instances.repair";
    private const string Jar = "verified-local-client";

    private static string VersionFixture(Instance inst)
    {
        string folder = Path.Combine(inst.VersionsDir(), "Original");
        string client = Path.Combine(folder, "Original.jar");
        Write(client, Jar);
        Utils.WriteJson(Path.Combine(folder, "Original.json"), PyDict.Of(
            "id", "Original", "type", "release", "libraries", new List<object>(),
            "downloads", PyDict.Of("client", PyDict.Of("url", "offline:verified-client",
                "sha1", Utils.Sha1File(client), "size", new FileInfo(client).Length))));
        Write(Path.Combine(folder, "tipcl.json"), """{"hidden":true,"isolation":"all"}""");
        Write(Path.Combine(folder, "logs", "latest.log"), "history");
        Write(Path.Combine(folder, "screenshots", "play.png"), "image");
        Write(Path.Combine(folder, "saves", "World", "level.dat"), "private world");
        Write(Path.Combine(folder, "config", "logs", "settings.txt"), "keep");
        return folder;
    }

    private static async Task<string> CopyApi(Instance inst, string id)
    {
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        return await Task.Run(() => Assert.IsType<string>(api.copy_version(inst.name, "Original", id)));
#else
        return Assert.IsType<string>(await InProcessApi.Instance.CallAsync<string>("copy_version",
            new { instance = inst.name, version = "Original", new_id = id }));
#endif
    }

#if WPF_CLIENT_TESTS
    private static Task RepairApi(Instance inst, string version) => AwaitTask(api => api.repair_version(inst.name, version));
    internal static async Task AwaitTask(Func<BackendApi, object> start)
    {
        var bus = new EventBus();
        using var queue = bus.Subscribe();
        try
        {
            string id = Assert.IsType<string>(start(new BackendApi(bus)));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Task.Run(() =>
            {
                foreach (PyDict ev in queue.GetConsumingEnumerable(timeout.Token))
                {
                    if (ev.Get("event") is not "finished") continue;
                    var data = Py.D(ev.Get("data"));
                    if (Py.S(data.Get("task_id")) != id) continue;
                    Assert.True(Py.Truthy(data.Get("success")), Py.S(data.Get("message")));
                    return;
                }
                Assert.Fail("Backend task did not emit a completion.");
            });
        }
        finally { bus.Unsubscribe(queue); }
    }
#else
    private static Task RepairApi(Instance inst, string version)
        => AwaitTask("repair_version", new { instance = inst.name, version });
    private static async Task AwaitTask(string method, object args)
    {
        string id = Assert.IsType<string>(await InProcessApi.Instance.CallAsync<string>(method, args));
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (TaskStore.Get(id)?.Finished != true) await Task.Delay(10, timeout.Token);
            var row = Assert.IsType<TaskRow>(TaskStore.Get(id));
            Assert.True(row.Success, row.Status + " " + row.LogText);
        }
        finally { TaskStore.Remove(id); }
    }
#endif

    [Fact]
    public async Task ReviewedInstanceRulesChangeWhatIsCopiedAndRepairTheRealClientOffline()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_INSTANCE_PAYLOAD") ?? "publisher";
        Payload("instance-copy", asset);
        Payload("instance-repair", asset);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string original = VersionFixture(inst);
        string clone = Path.Combine(inst.VersionsDir(), "Full");
        using (var setup = new Session(_home))
        {
            if (asset == "publisher")
            {
                Assert.Equal("Full", await CopyApi(inst, "Full"));
                Assert.Equal("history", File.ReadAllText(Path.Combine(clone, "logs", "latest.log")));
                Assert.Equal("image", File.ReadAllText(Path.Combine(clone, "screenshots", "play.png")));
                await RepairApi(inst, "Full");
            }
            else
            {
                await Assert.ThrowsAsync<VersionOpError>(() => CopyApi(inst, "Full"));
                Assert.Throws<InstallError>(() => Repair.RepairVersion(new Installer(inst), "Original"));
                Assert.False(Directory.Exists(clone));
            }
            setup.Install(Lifecycle, CopyKey, RepairKey);
        }
        using var session = new Session(_home);
        Assert.Equal("community." + Lifecycle, session.Host.Provider(CopyKey));
        Assert.Equal("community." + Lifecycle, session.Host.Provider(RepairKey));
        Assert.Equal("Lite", await CopyApi(inst, "Lite"));
        string lite = Path.Combine(inst.VersionsDir(), "Lite");
        Assert.False(Directory.Exists(Path.Combine(lite, "logs")));
        Assert.False(Directory.Exists(Path.Combine(lite, "screenshots")));
        Assert.True(File.Exists(Path.Combine(original, "screenshots", "play.png")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(lite, "config", "logs", "settings.txt")));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(lite, "saves", "World", "level.dat")));
        Assert.Equal("Lite", Py.D(inst.VersionJson("Lite")).Get("id"));
        Assert.False(VersionOps.IsHidden(inst, "Lite"));
        Assert.True(VersionOps.IsHidden(inst, "Original"));
        string client = Path.Combine(lite, "Lite.jar");
        Assert.Equal(Jar, File.ReadAllText(client));
        File.Delete(client);
        await RepairApi(inst, "Lite");
        Assert.Equal(Jar, File.ReadAllText(client));
        Assert.Equal("Lite", inst.Meta().Get("mc_version"));
        Assert.Empty(Directory.GetFiles(lite, "*.part"));
        Assert.Equal(Jar, File.ReadAllText(Path.Combine(original, "Original.jar")));
        session.Disable(Lifecycle);
        Assert.Contains(CopyKey, session.Host.Pending);
        Assert.Contains(RepairKey, session.Host.Pending);
        Assert.Throws<VersionOpError>(() => VersionOps.CopyVersion(inst, "Original", "Unavailable"));
        Assert.Throws<InstallError>(() => Repair.RepairVersion(new Installer(inst), "Lite"));
        Assert.False(Directory.Exists(Path.Combine(inst.VersionsDir(), "Unavailable")));
        session.Host.Select(CopyKey, null);
        if (asset == "publisher") Assert.Equal("Reset", await CopyApi(inst, "Reset"));
        else await Assert.ThrowsAsync<VersionOpError>(() => CopyApi(inst, "Reset"));
    }

    [Fact]
    public void FailedCopiesNeverPublishPartialVersionsAndUncheckedSiblingsDoNotRepair()
    {
        using var session = new Session(_home);
        session.Install(Lifecycle, CopyKey, RepairKey);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string original = VersionFixture(inst);
        string target = Path.Combine(inst.VersionsDir(), "Broken");
        Write(Path.Combine(original, "Broken.json"), "{}");
        Assert.ThrowsAny<IOException>(() => VersionOps.CopyVersion(inst, "Original", "Broken"));
        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.GetDirectories(inst.VersionsDir(), ".copy-*"));
        Assert.Throws<VersionOpError>(() => VersionOps.CopyVersion(inst, "../Original", "Broken"));
        Assert.Throws<VersionOpError>(() => VersionOps.CopyVersion(inst, "Original", "Original"));
        string jar = Path.Combine(original, "Original.jar");
        File.Delete(jar);
        string sibling = Path.Combine(inst.VersionsDir(), "Cache", "Cache.jar");
        Write(sibling, new string('x', Jar.Length));
        var repair = new Installer(inst, on_progress: (_, _, _) =>
            Assert.Throws<InvalidOperationException>(() => session.Host.Select(RepairKey, null)));
        Assert.Throws<InstallError>(() => Repair.RepairVersion(repair, "Original"));
        Assert.False(File.Exists(jar));
        Write(sibling, Jar);
        int checks = 0;
        Assert.Throws<TaskCancelled>(() => Repair.RepairVersion(new Installer(inst, cancel: () => ++checks == 3), "Original"));
        Assert.False(File.Exists(jar));
        Assert.Empty(Directory.GetFiles(original, "*.part"));
        Write(jar, "old");
        Assert.Throws<InstallError>(() => Repair.RepairVersion(repair, "Original"));
        Assert.Equal("old", File.ReadAllText(jar));
        Assert.True(File.Exists(Path.Combine(original, "Original.json")));
        if (OperatingSystem.IsWindows()) return; // Creating an unprivileged symlink is optional on Windows.
        string outside = Path.Combine(_home, "outside");
        Write(Path.Combine(outside, "private"), "untouched");
        Directory.CreateSymbolicLink(Path.Combine(original, "config", "unknown"), outside);
        Assert.ThrowsAny<IOException>(() => VersionOps.CopyVersion(inst, "Original", "Escape"));
        Assert.False(Directory.Exists(Path.Combine(inst.VersionsDir(), "Escape")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(outside, "private")));
        Assert.Empty(Directory.GetDirectories(inst.VersionsDir(), ".copy-*"));
    }

    [Theory]
    [InlineData("\"logs\"", "\"saves\"")]
    [InlineData("\"screenshots\"", "\"../elsewhere\"")]
    [InlineData("\"upgradeExtras\": [\"options\"]", "\"upgradeExtras\": [\"mods\"]")]
    [InlineData("\"requireLocal\"", "\"skipValidation\"")]
    [InlineData("\"maxCandidates\": 16", "\"maxCandidates\": 500")]
    [InlineData("\"maxCandidates\": 16", "\"url\": \"file:///client.jar\"")]
    public void CloneAndRepairRulesHaveNoPathNetworkOrValidationBypass(string original, string replacement)
    {
        string text = File.ReadAllText(Sample(Lifecycle));
        Assert.Contains(original, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(original, replacement)));
    }

#if !WPF_CLIENT_TESTS
    private sealed class NoNetwork : IUpgradeSource
    {
        public PyDict? Identify(string jarPath) => throw new InvalidOperationException();
        public PyDict? FindVersion(PyDict ident, string mcVersion, string loader) => throw new InvalidOperationException();
        public List<object> Alternatives(string name, string mcVersion, string loader, int limit) => throw new InvalidOperationException();
        public void Download(PyDict version, string destPath) => throw new InvalidOperationException();
    }

    [Fact]
    public void UpgradeCopiesTheReviewedSelectionToItsCheckpointOrRejectsAChangedPlan()
    {
        using var session = new Session(_home);
        var inst = new Instance(Instances.RootName());
        inst.Create();
        Write(Path.Combine(inst.path, "config", "mod.cfg"), "preserved");
        Write(Path.Combine(inst.path, "saves", "Sky", "level.dat"), "world");
        Write(Path.Combine(inst.path, "shaderpacks", "light.zip"), "optional");
        Write(Path.Combine(inst.path, "options.txt"), "settings");
        Write(Path.Combine(inst.path, "servers.dat"), "private");
        const string tool = "apply_instance_upgrade";
        PyDict Args(string name) => PyDict.Of("instance", inst.name, "target_version", "1.21.4", "new_name", name);
        int installs = 0;
        PyDict Apply(PyDict args) => InstanceUpgrade.Apply(inst, args, (mc, _, name) =>
        {
            installs++;
            Assert.Equal(args.Get("new_name"), name);
            Assert.True(File.Exists(Path.Combine(Instances.GetInstancePath(name), "saves", "Sky", "level.dat")));
            return PyDict.Of("ok", true, "version", mc);
        }, source: new NoNetwork());
        var stale = Args("Stale");
        var defaults = Preview.Flatten(NewFeatureEffects.Preview(tool, stale, inst.name));
        Assert.Contains(defaults, line => line.Contains("shaderpacks") && line.Contains("servers.dat"));
        session.Install(Lifecycle, CopyKey, RepairKey);
        Assert.Throws<InstanceError>(() => Apply(stale));
        Assert.False(Directory.Exists(Instances.GetInstancePath("Stale")));
        var changed = Args("Reviewed");
        NewFeatureEffects.Preview(tool, changed, inst.name);
        changed["_new_name"] = "Redirected";
        Assert.Throws<InstanceError>(() => Apply(changed));
        Assert.False(Directory.Exists(Instances.GetInstancePath("Redirected")));
        foreach (bool inPlace in new[] { false, true })
        {
            var mode = Args("Mode");
            mode["in_place"] = inPlace;
            NewFeatureEffects.Preview(tool, mode, inst.name);
            mode["in_place"] = !inPlace;
            Assert.Throws<InstanceError>(() => Apply(mode));
            Assert.False(Directory.Exists(Instances.GetInstancePath("Mode")));

            var pinned = Args("Pinned");
            pinned["in_place"] = inPlace;
            pinned["loader"] = "Fabric";
            pinned["loader_version"] = "0.16.8";
            NewFeatureEffects.Preview(tool, pinned, inst.name);
            pinned["loader_version"] = "0.16.9";
            Assert.Throws<InstanceError>(() => Apply(pinned));
            Assert.False(Directory.Exists(Instances.GetInstancePath("Pinned")));

            var skip = Args("Skipped");
            skip["in_place"] = inPlace;
            NewFeatureEffects.Preview(tool, skip, inst.name);
            skip["skip"] = Py.L("unreviewed.jar");
            Assert.Throws<InstanceError>(() => Apply(skip));
            Assert.False(Directory.Exists(Instances.GetInstancePath("Skipped")));
        }
        var conflict = Args("Conflict");
        NewFeatureEffects.Preview(tool, conflict, inst.name);
        string occupied = Assert.Single(NewFeatureEffects.AffectedPaths(tool, conflict, inst.name));
        Write(Path.Combine(occupied, "marker"), "late");
        Assert.Throws<InstanceError>(() => Apply(conflict));
        Assert.Equal("late", File.ReadAllText(Path.Combine(occupied, "marker")));
        Assert.False(Directory.Exists(occupied + "-2"));
        Assert.Equal(0, installs);
        var selected = Args("Selected");
        var preview = Preview.Flatten(NewFeatureEffects.Preview(tool, selected, inst.name));
        Assert.Contains(preview, line => line.Contains("options.txt"));
        Assert.DoesNotContain(preview, line => line.Contains("shaderpacks") || line.Contains("servers.dat"));
        string target = Assert.Single(NewFeatureEffects.AffectedPaths(tool, selected, inst.name));
        var result = Apply(selected);
        Assert.True(Py.Truthy(result.Get("ok")), PyJson.Dumps(result));
        Assert.Equal("Selected", result.Get("target_instance"));
        Assert.Equal(1, installs);
        Assert.Equal("preserved", File.ReadAllText(Path.Combine(target, "config", "mod.cfg")));
        Assert.Equal("settings", File.ReadAllText(Path.Combine(target, "options.txt")));
        Assert.False(File.Exists(Path.Combine(target, "servers.dat")));
        Assert.False(File.Exists(Path.Combine(target, "shaderpacks", "light.zip")));
        Assert.Equal("private", File.ReadAllText(Path.Combine(inst.path, "servers.dat")));
        Assert.Empty(Directory.GetDirectories(inst.path, ".clone-*"));
    }
#endif

    private const string ImportPackage = "rule-world-import", ImportKey = "service.saves.import";

    private string WorldZip(string prefix, string? extra = null, bool link = false)
    {
        string path = Path.Combine(_home, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text, bool symlink = false)
        {
            var entry = archive.CreateEntry(name);
            if (symlink) entry.ExternalAttributes = 0xA1FF << 16;
            using var writer = new StreamWriter(entry.Open());
            writer.Write(text);
        }
        Add(prefix + "level.dat", "new");
        Add(prefix + "region/new.mca", "new region");
        Add(prefix + "session.lock", "transient");
        Add(prefix + "tipcl/tm.busy", "busy");
        Add(prefix + "tipcl/world-id", "cb2c0260-c945-49ec-ba5d-640390e8998a");
        Add("readme.txt", "not in world");
        if (extra != null) Add(extra, "outside", link);
        return path;
    }

    [Fact]
    public async Task ReviewedWorldRulesChangeManualAndCatalogDecisionsAtTheSelectedVersion()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_WORLD_PAYLOAD") ?? "publisher";
        Payload("world-import", asset);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        string root = Path.Combine(version, "saves");
        string original = Path.Combine(root, "Visible");
        string old = Path.Combine(original, "level.dat");
        Write(old, "original");
        Write(Path.Combine(original, "region", "old.mca"), "old region");
        string shared = Path.Combine(inst.path, "saves");
        string sharedWorld = Path.Combine(shared, "Visible", "level.dat");
        Write(sharedWorld, "shared");
        string chosen = WorldZip("Visible/");
        string nested = WorldZip("outer/Nested/");
        string region = Path.Combine(_home, "OnlyRegion");
        Write(Path.Combine(region, "region", "map.mca"), "region");
        using (var initial = new Session(_home))
        {
            if (asset == "publisher")
            {
                Assert.Equal("Nested", Path.GetFileName(SaveManager.Import(nested, root)));
                Assert.Equal("OnlyRegion", Path.GetFileName(SaveManager.Import(region, root)));
            }
            else
            {
                Assert.Throws<WorldError>(() => SaveManager.Import(nested, root));
                Assert.Throws<WorldError>(() => Worlds.InstallWorld(new DownloadManager(1L), PyDict.Of("path", chosen), inst));
            }
            initial.Install(ImportPackage, ImportKey);
        }

        using var session = new Session(_home);
        Assert.Equal("community." + ImportPackage, session.Host.Provider(ImportKey));
        Assert.Throws<InvalidDataException>(() => SaveManager.Import(nested, root));
        Assert.Throws<InvalidDataException>(() => SaveManager.Import(region, root));
        Assert.Throws<IOException>(() => SaveManager.Import(chosen, root));
#if WPF_CLIENT_TESTS
        await AwaitTask(api => api.install_world("Visible", inst.name, PyDict.Of("version", "Original", "path", chosen)));
#else
        await AwaitTask("install_world", new { name = "Visible", instance = inst.name, extra = new { version = "Original", path = chosen } });
#endif
        string copy = Path.Combine(root, "Visible (2)");
        Assert.Equal("new", File.ReadAllText(Path.Combine(copy, "level.dat")));
        Assert.Equal("new region", File.ReadAllText(Path.Combine(copy, "region", "new.mca")));
        Assert.False(File.Exists(Path.Combine(copy, "session.lock")));
        Assert.False(File.Exists(Path.Combine(copy, "tipcl", "tm.busy")));
        Assert.False(File.Exists(Path.Combine(copy, "readme.txt")));
        string? identity = TipCL.Core.Launcher.Rollback.Companion.WorldId.TryRead(copy);
        Assert.NotNull(identity);
        Assert.NotEqual("cb2c0260-c945-49ec-ba5d-640390e8998a", identity);
        Assert.Equal("original", File.ReadAllText(old));
        Assert.Equal("shared", File.ReadAllText(sharedWorld));
        Assert.Empty(Directory.GetDirectories(root, "Visible.bak-*"));

        var options = PyDict.Of("path", chosen, "version", "Original");
        var selected = new Worlds.Selection(inst, options, "");
        options["path"] = nested;
        var installed = Worlds.InstallWorld(new DownloadManager(1L), selected);
        Assert.Equal("Visible (2)", Assert.Single(Py.ListOr(installed["files"])));
        Assert.True(File.Exists(Path.Combine(shared, "Visible (2)", "level.dat")));
        session.Disable(ImportPackage);
        Assert.Contains(ImportKey, session.Host.Pending);
        Assert.Throws<WorldError>(() => SaveManager.Import(chosen, root));
        session.Host.Select(ImportKey, null);
        Assert.Throws<WorldError>(() => Worlds.InstallWorld(new DownloadManager(1L), selected));
        if (asset == "publisher")
        {
            Worlds.InstallWorld(new DownloadManager(1L), PyDict.Of("path", chosen, "version", "Original"), inst);
            string backup = Assert.Single(Directory.GetDirectories(root, "Visible.bak-*"));
            Assert.Equal("original", File.ReadAllText(Path.Combine(backup, "level.dat")));
            Assert.Equal("new", File.ReadAllText(old));
            Assert.False(File.Exists(Path.Combine(original, "region", "old.mca")));
            Assert.Equal("Visible (3)", Path.GetFileName(SaveManager.Import(chosen, root)));
        }
        else Assert.Throws<WorldError>(() => SaveManager.Import(chosen, root));
    }

    [Fact]
    public void CancelledLockedAndLateConflictsNeverReplaceAnUnreviewedWorld()
    {
        using var session = new Session(_home);
        session.Install(ImportPackage, ImportKey);
        session.Host.Select(ImportKey, null);
        string before = session.Host.ExportJson();
        var inst = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(inst.path, "saves");
        string live = Path.Combine(saves, "Live");
        string previous = Path.Combine(live, "level.dat");
        Write(previous, "safe");
        var extra = PyDict.Of("path", WorldZip("Live/"));
        bool cancelled = false;
        var dm = new DownloadManager(1L, cancel: () => cancelled);
        Assert.Throws<TaskCancelled>(() => Worlds.InstallWorld(dm, extra, inst, (_, _, _) =>
        {
            Assert.True(WorldLocks.IsBusy(live));
            Assert.Throws<InvalidOperationException>(() => session.Host.Select(ImportKey, "community." + ImportPackage));
            cancelled = true;
        }));
        Assert.Equal(before, session.Host.ExportJson());
        session.Host.Select(ImportKey, "community." + ImportPackage);
        Assert.Equal("community." + ImportPackage, session.Host.Provider(ImportKey));
        session.Host.Select(ImportKey, null);
        using (var occupied = File.Open(Path.Combine(live, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<IOException>(() => Worlds.InstallWorld(new DownloadManager(1L), extra, inst));
        Assert.Equal("safe", File.ReadAllText(previous));
        Assert.Empty(Directory.GetDirectories(saves, "Live.bak-*"));
        string late = Path.Combine(saves, "Late", "level.dat");
        Assert.Throws<IOException>(() => SaveManager.Import(WorldZip("Late/"), saves, (_, _, _) => Write(late, "occupied")));
        Assert.Equal("occupied", File.ReadAllText(late));
        Assert.Empty(Directory.GetDirectories(saves, ".tipcl-import-*"));
    }

    [Theory]
    [InlineData("../escape", false)]
    [InlineData("Elsewhere/level.dat", false)]
    [InlineData("Visible/db/CURRENT", false)]
    [InlineData("Visible/region/new.MCA", false)]
    [InlineData("Visible/link", true)]
    public void WorldImportsValidateEveryMemberBeforeTouchingExistingSaves(string invalid, bool symlink)
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string root = Path.Combine(inst.path, "saves");
        string before = Path.Combine(root, "Visible", "level.dat");
        Write(before, "keep");
        string zip = WorldZip("Visible/", invalid, symlink);
        Assert.Throws<InvalidDataException>(() => SaveManager.Import(zip, root));
        Assert.Throws<WorldError>(() => Worlds.InstallWorld(new DownloadManager(1L), PyDict.Of("path", zip), inst));
        Assert.Equal("keep", File.ReadAllText(before));
        Assert.Single(Directory.GetDirectories(root));
        Assert.False(File.Exists(Path.Combine(inst.path, "escape")));
    }

    [Theory]
    [InlineData("\"number\"", "\"protect\"")]
    [InlineData("\"maxDepth\": 1", "\"maxDepth\": 65")]
    [InlineData("\"directory\": \"level\"", "\"target\": \"../other\"")]
    public void WorldRulesCannotNameFilesOrAuthorizeReplacement(string original, string replacement)
    {
        string manifest = File.ReadAllText(Sample(ImportPackage));
        Assert.Contains(original, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(original, replacement)));
    }

    private const string TransferPackage = "rule-world-copy", TransferKey = "service.saves.copy";

    [Fact]
    public void ReviewedTransferRulesChangeDuplicateNamesAndAdmissionWithoutChangingExplicitNames()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_TRANSFER_PAYLOAD") ?? "publisher";
        Payload("world-copy", asset);
        string world = Path.Combine(_home, "game", "saves", "Sky");
        string target = Path.Combine(_home, "game", "versions", "Private", "saves");
        string original = Path.Combine(target, "Sky", "level.dat");
        Write(original, "other version");
        Write(Path.Combine(world, "level.dat"), "world");
        Write(Path.Combine(world, "region", "r.0.0.mca"), "region");
        Write(Path.Combine(world, "session.lock"), "temporary");
        Write(Path.Combine(world, "tipcl", "tm.busy"), "temporary");
        Directory.CreateDirectory(Path.Combine(world, "empty"));
        string oldId = SaveManager.ResetWorldId(world);
        using (var initial = new Session(_home))
        {
            if (asset == "publisher") Assert.Equal("Sky (2)", Path.GetFileName(SaveManager.Copy(world, target)));
            else Assert.Throws<SaveError>(() => SaveManager.Copy(world, target));
            initial.Install(TransferPackage, TransferKey);
        }
        using var session = new Session(_home);
        Assert.Equal("community." + TransferPackage, session.Host.Provider(TransferKey));
        string marked = Path.Combine(target, "Sky-副本");
        string copied = SaveManager.Copy(world, target, progress: (_, _, _) =>
        {
            Assert.True(WorldLocks.IsBusy(world));
            Assert.True(WorldLocks.IsBusy(marked));
            Assert.False(Directory.Exists(marked));
            Assert.Throws<InvalidOperationException>(() => session.Host.Select(TransferKey, null));
        });
        Assert.Equal(marked, copied);
        Assert.Equal("other version", File.ReadAllText(original));
        Assert.Equal("region", File.ReadAllText(Path.Combine(copied, "region", "r.0.0.mca")));
        Assert.True(Directory.Exists(Path.Combine(copied, "empty")));
        Assert.False(File.Exists(Path.Combine(copied, "session.lock")));
        Assert.False(File.Exists(Path.Combine(copied, "tipcl", "tm.busy")));
        string? id = TipCL.Core.Launcher.Rollback.Companion.WorldId.TryRead(copied);
        Assert.NotNull(id);
        Assert.NotEqual(oldId, id);
        Assert.Equal(oldId, TipCL.Core.Launcher.Rollback.Companion.WorldId.TryRead(world));
        Assert.Equal("Explicit", Path.GetFileName(SaveManager.Copy(world, target, "Explicit")));
        Assert.Throws<IOException>(() => SaveManager.Copy(world, target, "Explicit"));
        string damaged = Directory.CreateDirectory(Path.Combine(_home, "damaged")).FullName;
        Assert.Throws<SaveError>(() => SaveManager.Copy(damaged, target));
        session.Disable(TransferPackage);
        Assert.Throws<SaveError>(() => SaveManager.Copy(world, target));
        session.Host.Select(TransferKey, null);
        if (asset == "publisher") Assert.Equal("Sky (3)", Path.GetFileName(SaveManager.Copy(world, target)));
        else Assert.Throws<SaveError>(() => SaveManager.Copy(world, target));
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public Task SaveManagerBatchCopyUsesTheApprovedRulesAtTheTargetPicker() => TestApp.RunAsync(async () =>
    {
        using var session = new Session(_home);
        session.Install(TransferPackage, TransferKey);
        var instance = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(instance.path, "saves");
        Write(Path.Combine(saves, "Sky", "level.dat"), "source");
        string map = Path.Combine("region", "r.0.0.mca");
        Write(Path.Combine(saves, "Sky", map), "original map");
        var owner = new Window { Width = 600, Height = 500 };
        owner.Show();
        var panelTask = TipCL.App.Pages.Version.SaveManagerDialog.ShowAsync(instance.name, "", "Sky", owner);
        try
        {
            var manager = Assert.Single(owner.OwnedWindows);
            static async Task Until(Func<bool> ready)
            {
                var deadline = DateTime.UtcNow.AddSeconds(8);
                while (!ready() && DateTime.UtcNow < deadline)
                {
                    Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    await Task.Delay(10);
                }
                Assert.True(ready(), "Timed out waiting for the save manager.");
            }
            var copy = Assert.Single(manager.GetLogicalDescendants().OfType<Button>(),
                b => Avalonia.Automation.AutomationProperties.GetName(b) == I18nCore.Tr("复制所选到…"));
            static void Click(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var rows = () => manager.GetLogicalDescendants().OfType<Control>().Where(c => c.Name == "SaveWorldRow");
            await Until(() => rows().Any());
            var check = Assert.Single(Assert.Single(rows()).GetLogicalDescendants().OfType<CheckBox>());
            check.IsChecked = true;
            Click(check);
            Assert.True(copy.IsEnabled);
            Click(copy);
            await Until(() => manager.OwnedWindows.Any());
            var picker = Assert.Single(manager.OwnedWindows);
            var choice = Assert.Single(picker.GetLogicalDescendants().OfType<ComboBox>());
            Assert.Contains(instance.name, Assert.IsType<string>(choice.SelectedItem));
            Click(Assert.Single(picker.GetLogicalDescendants().OfType<Button>(), b => Equals(b.Content, I18nCore.Tr("继续"))));
            await Until(() => rows().Count() == 2 && copy.IsEnabled);
            Assert.Equal("original map", File.ReadAllText(Path.Combine(saves, "Sky-副本", map)));
            Assert.Equal("source", File.ReadAllText(Path.Combine(saves, "Sky", "level.dat")));
        }
        finally
        {
            foreach (var manager in owner.OwnedWindows.ToArray())
            {
                foreach (var picker in manager.OwnedWindows.ToArray()) picker.Close();
                manager.Close();
            }
            owner.Close();
            await panelTask;
        }
    });
#endif

    [Fact]
    public void TransferVersionCloneRequiresIdleWorldAndIssuesIndependentIdentityBeforePublication()
    {
        using var session = new Session(_home);
        session.Install(Lifecycle, CopyKey, RepairKey);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string original = VersionFixture(inst);
        string world = Path.Combine(original, "saves", "World");
        string identity = SaveManager.ResetWorldId(world);
        string sessionLock = Path.Combine(world, "session.lock");
        using (var occupied = File.Open(sessionLock, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            Assert.Throws<IOException>(() => VersionOps.CopyVersion(inst, "Original", "Blocked"));
        Assert.False(Directory.Exists(Path.Combine(inst.VersionsDir(), "Blocked")));
        Assert.Empty(Directory.GetDirectories(inst.VersionsDir(), ".copy-*"));
        string id = VersionOps.CopyVersion(inst, "Original", "Independent");
        string copy = Path.Combine(inst.VersionsDir(), id, "saves", "World");
        string? fresh = TipCL.Core.Launcher.Rollback.Companion.WorldId.TryRead(copy);
        Assert.NotNull(fresh);
        Assert.NotEqual(identity, fresh);
        Assert.Equal(identity, TipCL.Core.Launcher.Rollback.Companion.WorldId.TryRead(world));
        Assert.False(File.Exists(Path.Combine(copy, "session.lock")));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(copy, "level.dat")));
    }

    [Fact]
    public void TransferRejectsChangesToWorldFilesEvenIfTheTopDirectoryTimestampIsUnchanged()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(inst.path, "saves");
        string source = Path.Combine(saves, "Live");
        string level = Path.Combine(source, "level.dat");
        string region = Path.Combine(source, "region", "r.0.0.mca");
        Write(level, "world");
        Write(region, "old");
        var stamp = Directory.GetLastWriteTimeUtc(source);
        void ChangeRegion(string value)
        {
            Write(region, value);
            Directory.SetLastWriteTimeUtc(source, stamp);
        }
        Assert.Throws<IOException>(() => SaveManager.Copy(source, saves, "Duplicate",
            progress: (_, done, total) => { if (done == total) ChangeRegion("external write"); }));
        Assert.False(Directory.Exists(Path.Combine(saves, "Duplicate")));
        Assert.Empty(Directory.GetDirectories(saves, ".tipcl-copy-*"));
        Assert.Equal("external write", File.ReadAllText(region));
        var request = PyDict.Of("path", WorldZip("Live/"));
        Assert.Throws<IOException>(() => Worlds.InstallWorld(new DownloadManager(1L), request, inst,
            (_, _, _) => ChangeRegion("newer external write")));
        Assert.Equal("world", File.ReadAllText(level));
        Assert.Equal("newer external write", File.ReadAllText(region));
        Assert.Empty(Directory.GetDirectories(saves, "Live.bak-*"));
        Assert.Empty(Directory.GetDirectories(saves, ".tipcl-import-*"));
        Assert.False(WorldLocks.IsBusy(source));
    }

    [Fact]
    public void TransferAbortLateConflictOrUnknownLinkNeverPublishesAPartialWorld()
    {
        using var session = new Session(_home);
        string saves = Path.Combine(_home, "game", "saves");
        string source = Path.Combine(saves, "Original");
        Write(Path.Combine(source, "level.dat"), "current");
        Assert.Throws<OperationCanceledException>(() => SaveManager.Copy(source, saves, "Cancelled",
            progress: (_, _, _) => throw new OperationCanceledException()));
        Assert.False(Directory.Exists(Path.Combine(saves, "Cancelled")));
        string late = Path.Combine(saves, "Late", "owner");
        Assert.Throws<IOException>(() => SaveManager.Copy(source, saves, "Late", progress: (_, _, _) => Write(late, "keep")));
        Assert.Equal("keep", File.ReadAllText(late));
        Assert.Throws<IOException>(() => SaveManager.Copy(source, Path.Combine(source, "child")));
        if (!OperatingSystem.IsWindows())
        {
            string outside = Path.Combine(_home, "other");
            Write(Path.Combine(outside, "data"), "private");
            Directory.CreateSymbolicLink(Path.Combine(source, "escape"), outside);
            Assert.ThrowsAny<IOException>(() => SaveManager.Copy(source, saves, "Linked"));
            Assert.False(Directory.Exists(Path.Combine(saves, "Linked")));
            Assert.Equal("private", File.ReadAllText(Path.Combine(outside, "data")));
        }
        Assert.False(WorldLocks.IsBusy(source));
        Assert.Empty(Directory.GetDirectories(saves, ".tipcl-copy-*"));
    }

    [Theory]
    [InlineData("\"副本\"", "\"../other\"")]
    [InlineData("\"conflict\": \"suffix\"", "\"conflict\": \"overwrite\"")]
    [InlineData("\"source\": \"level\"", "\"exclude\": \"region\"")]
    public void TransferManifestCannotExcludeFilesAuthorizeOverwriteOrSupplyPaths(string original, string replacement)
    {
        string manifest = File.ReadAllText(Sample(TransferPackage));
        Assert.Contains(original, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(original, replacement)));
    }

    private static async Task DeleteWorldApi(string instance, string name, string version = "")
    {
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        await Task.Run(() => api.delete_save(instance, name, version));
#else
        await InProcessApi.Instance.CallAsync<object>("delete_save", new { instance, name, version });
#endif
    }

    [Fact]
    public async Task RemovalRequiresTheExactSelectedInstanceAndVersionAndAnIdleWorld()
    {
        using var session = new Session(_home);
        var root = new Instance(Instances.RootName());
        root.Create();
        string shared = Path.Combine(root.path, "saves", "World", "level.dat");
        Write(shared, "shared");
        await Assert.ThrowsAsync<InstanceError>(() => DeleteWorldApi("Detached", "World"));
        Assert.False(Directory.Exists(Path.Combine(root.path, "Detached")));
        await Assert.ThrowsAsync<SaveError>(() => DeleteWorldApi(root.name, "World", "Gone"));
        Assert.Throws<SaveError>(() => Saves.OpenSave(root, "../elsewhere"));
        Assert.Equal("shared", File.ReadAllText(shared));

        string version = VersionFixture(root);
        string world = Path.Combine(version, "saves", "World");
        using (File.Open(Path.Combine(world, "session.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<IOException>(() => DeleteWorldApi(root.name, "World", "Original"));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(world, "level.dat")));
        Assert.False(WorldLocks.IsBusy(world));
        await DeleteWorldApi(root.name, "World", "Original");
        Assert.False(Directory.Exists(world));
        Assert.Equal("shared", File.ReadAllText(shared));
    }

    private static async Task<string> FromPicker(Instance inst, string filename, string world = "World", bool exact = false)
    {
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        return await Task.Run(() => Assert.IsType<string>(api.install_datapack_into_save(inst.name, filename, world, "Original", exact)));
#else
        return Assert.IsType<string>(await InProcessApi.Instance.CallAsync<string>("install_datapack_into_save",
            new { instance = inst.name, filename, save_name = world, version = "Original", explicit_source = exact }));
#endif
    }

    private const string DatapackKey = "service.saves.datapack", DatapackPackage = "rule-world-datapack";

    [Fact]
    public async Task ReviewedDatapackRulesRefuseSharedFallbackAndLeaveExistingFilesUntouched()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_DATAPACK_PAYLOAD") ?? "publisher";
        Payload("world-datapack", asset);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        string packs = Path.Combine(version, "saves", "World", "datapacks");
        Write(Path.Combine(inst.path, "datapacks", "shared.zip"), "shared");
        Write(Path.Combine(version, "datapacks", "local.zip"), "local");
        string shared = Path.Combine(packs, "shared.zip"), local = Path.Combine(packs, "local.zip");
        using (var initial = new Session(_home))
        {
            Write(shared, "existing");
            if (asset == "publisher")
            {
                Assert.Equal(shared, await FromPicker(inst, "shared.zip"));
                Assert.Equal("shared", File.ReadAllText(shared));
                await Assert.ThrowsAsync<SaveError>(() => FromPicker(inst, "shared.zip", exact: true));
                Assert.Equal("shared", File.ReadAllText(shared));
            }
            else
            {
                await Assert.ThrowsAsync<SaveError>(() => FromPicker(inst, "shared.zip"));
                Assert.Equal("existing", File.ReadAllText(shared));
            }
            initial.Install(DatapackPackage, DatapackKey);
        }
        using var session = new Session(_home);
        Assert.Equal("community." + DatapackPackage, session.Host.Provider(DatapackKey));
        File.Delete(shared);
        await Assert.ThrowsAsync<SaveError>(() => FromPicker(inst, "shared.zip"));
        Assert.False(File.Exists(shared));
        Assert.Equal(local, await FromPicker(inst, "local.zip"));
        Assert.Equal("local", File.ReadAllText(local));
        Write(local, "player version");
        await Assert.ThrowsAsync<SaveError>(() => FromPicker(inst, "local.zip"));
        Assert.Equal("player version", File.ReadAllText(local));
        var reviewed = new Saves.DatapackTarget(inst, "World", "Original");
        session.Disable(DatapackPackage);
        Assert.Throws<SaveError>(() => reviewed.Install("local.zip"));
        await Assert.ThrowsAsync<SaveError>(() => FromPicker(inst, "local.zip"));
        session.Host.Select(DatapackKey, null);
        if (asset == "publisher")
        {
            Assert.Equal(local, await FromPicker(inst, "local.zip", exact: true));
            Assert.Equal("local", File.ReadAllText(local));
        }
        else
        {
            await Assert.ThrowsAsync<SaveError>(() => FromPicker(inst, "local.zip"));
            Assert.Equal("player version", File.ReadAllText(local));
        }
    }

    [Theory]
    [InlineData("\"refuse\"", "\"replace\"")]
    [InlineData("\"sharedFallback\": false", "\"sharedFallback\": true, \"world\": \"Other\"")]
    public void DatapackPackagesCannotChooseWorldsOrGrantAnOverwrite(string old, string replacement)
    {
        string manifest = File.ReadAllText(Sample(DatapackPackage));
        Assert.Contains(old, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(old, replacement)));
    }

    [Fact]
    public async Task DatapackActionsInstallToTheSameSelectedWorldOnBothDesktops()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        string shared = Path.Combine(inst.path, "saves", "World", "datapacks", "pack.zip");
        string target = Path.Combine(version, "saves", "World", "datapacks", "pack.zip");
        Write(Path.Combine(inst.path, "datapacks", "pack.zip"), "shared source");
        Write(Path.Combine(version, "datapacks", "pack.zip"), "version source");
        Write(shared, "do not replace");
        Assert.Equal(target, await FromPicker(inst, "pack.zip", exact: true));
        Assert.Equal("version source", File.ReadAllText(target));
        await Assert.ThrowsAsync<SaveError>(() => FromPicker(inst, "pack.zip", "Removed"));
        Assert.False(Directory.Exists(Path.Combine(version, "saves", "Removed")));

        string input = Path.Combine(_home, "download", "pack.zip");
        Write(input, "new package");
        var options = PyDict.Of("path", input, "save", "World", "version", "Original");
#if WPF_CLIENT_TESTS
        await AwaitTask(api => api.install_datapack("pack.zip", inst.name, options));
#else
        await AwaitTask("install_datapack", new { instance = inst.name, name = "pack.zip", extra = options });
#endif
        Assert.Equal("new package", File.ReadAllText(target));
        Assert.Equal("do not replace", File.ReadAllText(shared));

        var queued = new Saves.DatapackTarget(inst, "World", "Original");
        Write(Path.Combine(version, "tipcl.json"), """{"isolation":"none"}""");
        Assert.Throws<SaveError>(() => queued.Install("pack.zip"));
        Assert.Equal("new package", File.ReadAllText(target));
        Assert.Equal("do not replace", File.ReadAllText(shared));
    }

    [Fact]
    public void QueuedBackupsStayAtTheOriginalVersionAcrossIsolationChanges()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        string shared = Path.Combine(inst.path, "saves", "World", "level.dat");
        Write(shared, "shared");
        var queued = new Saves.BackupSelection(inst, "World", "Original");
        Write(Path.Combine(version, "tipcl.json"), """{"isolation":"none"}""");
        var result = queued.Run(null, CancellationToken.None);
        string path = Py.S(result["path"]);
        Assert.Equal(Path.Combine(version, "backups"), Path.GetDirectoryName(path));
        using var zip = ZipFile.OpenRead(path);
        using var input = new StreamReader(zip.GetEntry("World/level.dat")!.Open());
        Assert.Equal("private world", input.ReadToEnd());
        Assert.Empty(Saves.ListBackups(inst));
        Assert.Equal("shared", File.ReadAllText(shared));
    }

    [Fact]
    public void RemovalCannotRedirectThroughASavesOrBackupLinkOrEraseNonArchiveMetadata()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string backups = Saves.BackupsDir(inst);
        string sentinel = Path.Combine(backups, "metadata.json");
        Write(sentinel, "metadata");
        Assert.Throws<SaveError>(() => Saves.DeleteBackup(inst, "metadata.json"));
        Assert.Equal("metadata", File.ReadAllText(sentinel));
        if (OperatingSystem.IsWindows()) return;
        string outside = Path.Combine(_home, "outside");
        string keep = Path.Combine(outside, "World", "level.dat");
        string zip = Path.Combine(outside, "World.zip");
        Write(keep, "outside");
        Write(zip, "outside archive");
        string saves = Path.Combine(inst.path, "saves");
        if (Directory.Exists(saves)) Directory.Move(saves, saves + ".held");
        Directory.Move(backups, backups + ".held");
        Directory.CreateSymbolicLink(saves, outside);
        Directory.CreateSymbolicLink(backups, outside);
        Assert.Throws<IOException>(() => Saves.DeleteSave(inst, "World"));
        Assert.Throws<IOException>(() => Saves.BackupSave(inst, "World"));
        Assert.Throws<IOException>(() => Saves.DeleteBackup(inst, "World.zip"));
        Assert.Throws<IOException>(() => SaveManager.Delete(Path.Combine(saves, "World"), permanent: true));
        Assert.Equal("outside", File.ReadAllText(keep));
        Assert.Equal("outside archive", File.ReadAllText(zip));
    }

    private const string ExportPackage = "rule-world-export", ExportKey = "service.saves.export";

    private static async Task<string> ExportWorldApi(Instance instance, string dest)
    {
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        return await Task.Run(() => Assert.IsType<string>(api.export_save(instance.name, "World", dest, "Original")));
#else
        return Assert.IsType<string>(await InProcessApi.Instance.CallAsync<string>("export_save",
            new { instance = instance.name, name = "World", dest, version = "Original" }));
#endif
    }

    [Fact]
    public async Task ReviewedExportRulesKeepEarlierArchivesAtTheActualDesktopEntryPoint()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_EXPORT_PAYLOAD") ?? "publisher";
        Payload("world-export", asset);
        var instance = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(instance);
        string source = Path.Combine(version, "saves", "World", "level.dat");
        Write(Path.Combine(instance.path, "saves", "World", "level.dat"), "different world");
        string destination = Directory.CreateDirectory(Path.Combine(_home, "export")).FullName;
        string initialPath = Path.Combine(destination, "World.zip");
        string numbered = Path.Combine(destination, "World (2).zip");
        static string Level(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            using var input = new StreamReader(zip.GetEntry("World/level.dat")!.Open());
            return input.ReadToEnd();
        }

        using (var initial = new Session(_home))
        {
            Assert.Equal(initialPath, await ExportWorldApi(instance, destination));
            Assert.Equal("private world", Level(initialPath));
            byte[] previous = File.ReadAllBytes(initialPath);
            Write(source, "newer");
            if (asset == "publisher")
            {
                Assert.Equal(initialPath, await ExportWorldApi(instance, destination));
                Assert.Equal("newer", Level(initialPath));
            }
            else
            {
                await Assert.ThrowsAsync<SaveError>(() => ExportWorldApi(instance, destination));
                Assert.Equal(previous, File.ReadAllBytes(initialPath));
                Assert.False(File.Exists(numbered));
                Assert.Equal("newer", Level(await ExportWorldApi(instance, Path.Combine(destination, "Fresh.zip"))));
            }
            initial.Install(ExportPackage, ExportKey);
        }

        using var session = new Session(_home);
        Assert.Equal("community." + ExportPackage, session.Host.Provider(ExportKey));
        byte[] old = File.ReadAllBytes(initialPath);
        Write(source, "community export");
        Assert.Equal(numbered, await ExportWorldApi(instance, destination));
        Assert.Equal("community export", Level(numbered));
        await Assert.ThrowsAsync<SaveError>(() => ExportWorldApi(instance, initialPath));
        Assert.Equal(old, File.ReadAllBytes(initialPath));
        string late = Path.Combine(destination, "Late.zip");
        Assert.Throws<IOException>(() => Saves.ExportSave(instance, "World", late, "Original", (_, _, _) =>
        {
            Assert.Throws<InvalidOperationException>(() => session.Host.Select(ExportKey, null));
            Write(late, "other process");
        }));
        Assert.Equal("other process", File.ReadAllText(late));
        Assert.Empty(Directory.GetFiles(destination, "*.part"));

        session.Disable(ExportPackage);
        await Assert.ThrowsAsync<SaveError>(() => ExportWorldApi(instance, destination));
        Assert.False(File.Exists(Path.Combine(destination, "World (3).zip")));
        Assert.Equal(old, File.ReadAllBytes(initialPath));
        session.Host.Select(ExportKey, null);
        if (asset == "publisher")
        {
            Assert.Equal(initialPath, await ExportWorldApi(instance, destination));
            Assert.Equal("community export", Level(initialPath));
        }
        else
        {
            await Assert.ThrowsAsync<SaveError>(() => ExportWorldApi(instance, destination));
            Assert.Equal(old, File.ReadAllBytes(initialPath));
        }
    }

    [Theory]
    [InlineData("\"numberUnnamed\"", "\"replace\"")]
    [InlineData("\"numberUnnamed\"", "\"numberUnnamed\", \"destination\": \"other.zip\"")]
    public void ExportPolicyCannotChooseTheDestinationOrAllowOverwriting(string old, string replacement)
    {
        string manifest = File.ReadAllText(Sample(ExportPackage));
        Assert.Contains(old, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(old, replacement)));
    }

    private const string BackupRemovePackage = "rule-protect-manual-backups", BackupRemoveKey = "service.saves.backup.remove";

    private static async Task DeleteBackupApi(Instance instance, string backupName, string version)
    {
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        await Task.Run(() => api.delete_save_backup(instance.name, backupName, version));
#else
        await InProcessApi.Instance.CallAsync<object>("delete_save_backup",
            new { instance = instance.name, backup_name = backupName, version });
#endif
    }

    [Fact]
    public async Task ReviewedBackupRemovalRulesProtectManualArchivesAndKeepRestoreWorking()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_BACKUP_REMOVAL_PAYLOAD") ?? "publisher";
        Payload("backup-removal", asset);
        var instance = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(instance);
        string source = Path.Combine(version, "saves", "World", "level.dat");
        const string selectedVersion = "Original";
        string manualName, automaticName, manualPath, automaticPath;
        byte[] manualBytes;
        using (var initial = new Session(_home))
        {
            var manual = Saves.BackupSave(instance, "World", selectedVersion);
            manualName = Py.S(manual["name"]);
            manualPath = Py.S(manual["path"]);
            manualBytes = File.ReadAllBytes(manualPath);
            var automatic = Saves.BackupBeforeRollback(instance, "World", selectedVersion);
            automaticName = Py.S(automatic["name"]);
            automaticPath = Py.S(automatic["path"]);
            string disposable = Path.Combine(version, "backups", "Disposable.zip");
            File.Copy(manualPath, disposable);
            if (asset == "publisher")
            {
                await DeleteBackupApi(instance, "Disposable.zip", selectedVersion);
                Assert.False(File.Exists(disposable));
            }
            else
            {
                await Assert.ThrowsAsync<SaveError>(() => DeleteBackupApi(instance, "Disposable.zip", selectedVersion));
                Assert.Equal(manualBytes, File.ReadAllBytes(disposable));
            }
            initial.Install(BackupRemovePackage, BackupRemoveKey);
        }
        string shared = Path.Combine(instance.path, "backups", automaticName);
        Directory.CreateDirectory(Path.GetDirectoryName(shared)!);
        File.Copy(automaticPath, shared);
        using var session = new Session(_home);
        Assert.Equal("community." + BackupRemovePackage, session.Host.Provider(BackupRemoveKey));
        await Assert.ThrowsAsync<SaveError>(() => DeleteBackupApi(instance, manualName, selectedVersion));
        Assert.Equal(manualBytes, File.ReadAllBytes(manualPath));

        // A real restore of the ZIP owns the same per-archive operation lock used by delete.
        string archiveKey = WorldLocks.Key(automaticPath);
        bool heldDuringRestore = false;
        void Observe(string key)
        {
            if (key == archiveKey && WorldLocks.IsBusy(key)) heldDuringRestore = true;
        }
        WorldLocks.Changed += Observe;
        try
        {
            Write(source, "working world");
            PyDict restored = await RestoreApi(instance, automaticName, false, selectedVersion);
            Assert.Equal("private world", File.ReadAllText(Path.Combine(Py.S(restored["path"]), "level.dat")));
            Assert.Equal("working world", File.ReadAllText(source));
        }
        finally { WorldLocks.Changed -= Observe; }
        Assert.True(heldDuringRestore);
        Assert.False(WorldLocks.IsBusy(automaticPath));
        await DeleteBackupApi(instance, automaticName, selectedVersion);
        Assert.False(File.Exists(automaticPath));
        Assert.True(File.Exists(shared));

        session.Disable(BackupRemovePackage);
        await Assert.ThrowsAsync<SaveError>(() => DeleteBackupApi(instance, manualName, selectedVersion));
        PyDict fallback = await RestoreApi(instance, manualName, false, selectedVersion);
        Assert.Equal("private world", File.ReadAllText(Path.Combine(Py.S(fallback["path"]), "level.dat")));
        session.Host.Select(BackupRemoveKey, null);
        if (asset == "publisher")
        {
            await DeleteBackupApi(instance, manualName, selectedVersion);
            Assert.False(File.Exists(manualPath));
        }
        else
        {
            await Assert.ThrowsAsync<SaveError>(() => DeleteBackupApi(instance, manualName, selectedVersion));
            Assert.Equal(manualBytes, File.ReadAllBytes(manualPath));
        }
    }

    [Fact]
    public async Task RealBackupListAndDeletionAgreeOnTaggedArchivesAndProtectLegacyZip()
    {
        using var session = new Session(_home);
        session.Install(BackupRemovePackage, BackupRemoveKey);
        var instance = Instances.CreateUniqueInstance("Alpha");
        VersionFixture(instance);
        const string selected = "Original";
        var manual = Saves.BackupSave(instance, "World", selected);
        var automatic = Saves.BackupBeforeRollback(instance, "World", selected);
        string name = Py.S(automatic["name"]), source = Py.S(automatic["path"]);
        string dir = Path.GetDirectoryName(source)!;
        const string legacy = "World.tm-rollback.zip";
        const string renamed = "World-20261201-120000.tm-rollback.zip";
        const string malformed = "World-20261201-120001.tm-rollback.zip";
        const string wrongWorld = "Other-20261201-120002.tm-rollback.zip";
        File.Copy(Py.S(manual["path"]), Path.Combine(dir, legacy));
        File.Copy(Py.S(manual["path"]), Path.Combine(dir, renamed));
        Write(Path.Combine(dir, malformed), "not a ZIP");
        File.Copy(source, Path.Combine(dir, wrongWorld));
        var unknown = new[] { legacy, renamed, malformed, wrongWorld };
        var payloads = unknown.ToDictionary(n => n, n => File.ReadAllBytes(Path.Combine(dir, n)));
#if WPF_CLIENT_TESTS
        var api = new BackendApi(new EventBus());
        var list = await Task.Run(() => Assert.IsType<List<object>>(api.list_save_backups(instance.name, "", selected)));
#else
        var list = Assert.IsType<List<object>>(await InProcessApi.Instance.CallAsync<List<object>>("list_save_backups",
            new { instance = instance.name, version = selected }));
#endif
        var rows = list.OfType<PyDict>().ToDictionary(d => Py.S(d["name"]));
        Assert.Equal("rollback", rows[name]["kind"]);
        Assert.Equal(I18nCore.Tr("自动回滚备份"), rows[name]["kind_label"]);
        foreach (string backup in unknown)
        {
            Assert.Equal("manual", rows[backup]["kind"]);
            Assert.Equal(I18nCore.Tr("手动或旧备份"), rows[backup]["kind_label"]);
            await Assert.ThrowsAsync<SaveError>(() => DeleteBackupApi(instance, backup, selected));
            Assert.Equal(payloads[backup], File.ReadAllBytes(Path.Combine(dir, backup)));
        }

        // Real ZIP restore ignores the comment; no metadata file can leak into a world.
        PyDict taggedCopy = await RestoreApi(instance, name, false, selected);
        PyDict legacyCopy = await RestoreApi(instance, renamed, false, selected);
        foreach (PyDict restored in new[] { taggedCopy, legacyCopy })
        {
            string path = Py.S(restored["path"]);
            Assert.Equal("private world", File.ReadAllText(Path.Combine(path, "level.dat")));
            Assert.False(File.Exists(Path.Combine(path, "TipCL.RollbackBackup.v1")));
        }
        await DeleteBackupApi(instance, name, selected);
        Assert.False(File.Exists(source));
        Assert.All(unknown, backup => Assert.Equal(payloads[backup], File.ReadAllBytes(Path.Combine(dir, backup))));
    }

    [Fact]
    public async Task ReviewedBackupRemovalRespectsTheArchiveMarkerBeforeDeleting()
    {
        using var session = new Session(_home);
        session.Install(BackupRemovePackage, BackupRemoveKey);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string version = VersionFixture(inst);
        var backup = Saves.BackupBeforeRollback(inst, "World", "Original");
        string name = Py.S(backup["name"]), path = Py.S(backup["path"]);
        byte[] image = File.ReadAllBytes(path);
        string marker = WorldLocks.LockFilePath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        // Reserve the on-disk marker directly: there is no in-process WorldLocks
        // owner here to block on. Another launcher would use the same marker.
        using (File.Open(marker, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAsync<TimeoutException>(() => DeleteBackupApi(inst, name, "Original"));
            Assert.Equal(image, File.ReadAllBytes(path));
        }
        PyDict restored = await RestoreApi(inst, name, false, "Original");
        Assert.Equal("private world", File.ReadAllText(Path.Combine(Py.S(restored["path"]), "level.dat")));
        Assert.Equal("private world", File.ReadAllText(Path.Combine(version, "saves", "World", "level.dat")));
        await DeleteBackupApi(inst, name, "Original");
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("\"rollbackOnly\"", "\"all\"")]
    [InlineData("\"rollbackOnly\"", "\"rollbackOnly\", \"backup_name\": \"other.zip\"")]
    public void BackupRemovalPackagesCannotChooseArchivesOrPermitMoreDeletion(string old, string replacement)
    {
        string manifest = File.ReadAllText(Sample(BackupRemovePackage));
        Assert.Contains(old, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(old, replacement)));
    }

    private const string RemovalPackage = "rule-safe-remove", RemovalKey = "service.saves.remove";

    [Fact]
    public async Task ReviewedRemovalRulesRequireARecoveryZipAndNeverAllowPermanentDeletion()
    {
        string asset = Environment.GetEnvironmentVariable("TIPCL_TEST_REMOVAL_PAYLOAD") ?? "publisher";
        Payload("world-removal", asset);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string saves = Path.Combine(inst.path, "saves");
        string world = Path.Combine(saves, "Protected");
        string data = Path.Combine(world, "level.dat");
        Write(data, "world");
        Write(Path.Combine(world, "region", "r.0.0.mca"), "map");
        using (var initial = new Session(_home))
        {
            if (asset == "publisher")
            {
                Write(Path.Combine(saves, "Temporary", "level.dat"), "fixture");
                await DeleteWorldApi(inst.name, "Temporary");
                Assert.False(Directory.Exists(Path.Combine(saves, "Temporary")));
            }
            else await Assert.ThrowsAsync<SaveError>(() => DeleteWorldApi(inst.name, "Protected"));
            Assert.Empty(Saves.ListBackups(inst));
            initial.Install(RemovalPackage, RemovalKey);
        }

        using var session = new Session(_home);
        Assert.Equal("community." + RemovalPackage, session.Host.Provider(RemovalKey));
        var request = new SaveManager.RemovalSelection(world);
        Assert.False(request.AllowPermanent);
        Assert.Contains("ZIP", request.Notice);
        await Assert.ThrowsAsync<SaveError>(() => DeleteWorldApi(inst.name, "Protected"));
        string before = session.Host.ExportJson();
        Assert.Throws<OperationCanceledException>(() => request.Apply(progress: (_, _, _) =>
        {
            Assert.True(WorldLocks.IsBusy(world));
            Assert.Throws<InvalidOperationException>(() => session.Host.Select(RemovalKey, null));
            throw new OperationCanceledException();
        }));
        Assert.Equal(before, session.Host.ExportJson());
        Assert.Equal("world", File.ReadAllText(data));
        Assert.Empty(Saves.ListBackups(inst));
        Assert.Empty(Directory.GetFiles(Saves.BackupsDir(inst), "*.part"));
        Assert.False(WorldLocks.IsBusy(world));

        if (OperatingSystem.IsLinux())
        {
            // Force an isolated freedesktop trash. Do not send fixtures to a user's recycle bin.
            string? previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            string local = Path.Combine(_home, "desktop");
            try
            {
                Environment.SetEnvironmentVariable("XDG_DATA_HOME", local);
                Assert.True(request.Apply());
                Assert.False(Directory.Exists(world));
                string trash = Path.Combine(local, "Trash");
                Assert.Equal("world", File.ReadAllText(Path.Combine(trash, "files", "Protected", "level.dat")));
                Assert.True(File.Exists(Path.Combine(trash, "info", "Protected.trashinfo")));
                string archive = Py.S(Assert.IsType<PyDict>(Assert.Single(Saves.ListBackups(inst)))["name"]);
                var restored = Saves.RestoreBackup(inst, archive);
                Assert.Equal("map", File.ReadAllText(Path.Combine(Py.S(restored["path"]), "region", "r.0.0.mca")));
                Assert.Equal("world", File.ReadAllText(data));
            }
            finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous); }
        }
        var reviewed = new SaveManager.RemovalSelection(world);
        session.Disable(RemovalPackage);
        Assert.Throws<SaveError>(() => reviewed.Apply());
        Assert.Throws<SaveError>(() => SaveManager.Delete(world, permanent: true));
        Assert.Equal("world", File.ReadAllText(data));
        session.Host.Select(RemovalKey, null);
        if (asset == "publisher") Assert.True(new SaveManager.RemovalSelection(world).AllowPermanent);
        else Assert.Throws<SaveError>(() => new SaveManager.RemovalSelection(world));
    }

    [Fact]
    public void RemovalRechecksTheWorldAfterConfirmationAndKeepsItWhenRecyclingFails()
    {
        using var session = new Session(_home);
        var inst = Instances.CreateUniqueInstance("Alpha");
        string world = Path.Combine(inst.path, "saves", "Live");
        string data = Path.Combine(world, "level.dat");
        Write(data, "original");
        var stale = new SaveManager.RemovalSelection(world);
        Write(data, "changed by a player");
        Assert.Throws<SaveError>(() => stale.Apply(permanent: true));
        Assert.Equal("changed by a player", File.ReadAllText(data));
        if (!OperatingSystem.IsLinux()) return;
        session.Install(RemovalPackage, RemovalKey);
        string? previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        string blocked = Path.Combine(_home, "blocked-desktop");
        Write(blocked, "not a directory");
        try
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", blocked);
            Assert.Throws<SaveError>(() => SaveManager.Delete(world));
            Assert.Equal("changed by a player", File.ReadAllText(data));
            Assert.Single(Saves.ListBackups(inst));
            Assert.False(WorldLocks.IsBusy(world));
        }
        finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous); }
    }

    [Theory]
    [InlineData("\"keep\"", "\"confirm\"")]
    [InlineData("\"keep\"", "\"delete\"")]
    [InlineData("\"backupBeforeRecycle\": true", "\"backupBeforeRecycle\": false")]
    [InlineData("\"backupBeforeRecycle\": true", "\"path\": \"../world\"")]
    public void RemovalRulesCannotChooseTargetsGrantPermanentDeletionOrDropTheBackup(string original, string replacement)
    {
        string text = File.ReadAllText(Sample(RemovalPackage));
        Assert.Contains(original, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(original, replacement)));
    }
}
