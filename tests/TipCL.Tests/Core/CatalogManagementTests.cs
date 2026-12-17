using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using System.Threading;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.Tests.App;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CatalogManagementTests : IDisposable
{
    private const string Id = "guard-installed", Cap = CatalogManagementPlan.Capability;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-installed-").FullName;
    private readonly string _previousRoot = Utils.ROOT;
    private readonly PyDict _original = Config.CONFIG.data.Copy();
    private readonly Instance _instance;
    private readonly string _version;
    private readonly string _mods;
    private string Profile => Path.Combine(_home, "composition.json");

    public CatalogManagementTests()
    {
        Utils.SetRoot(_home);
        Config.CONFIG.Set("instances_dir", "game");
        _instance = new Instance(Instances.RootName());
        _instance.Create();
        _instance.SetMeta("modpack", PyDict.Of("name", "Pack", "version", "3"));
        _version = Path.Combine(_instance.path, "versions", "V");
        _mods = Directory.CreateDirectory(Path.Combine(_version, "mods")).FullName;
        File.WriteAllText(Path.Combine(_version, "V.json"), "{}");
        File.WriteAllText(Path.Combine(_version, "tipcl.json"), "{\"isolation\":\"all\"}");
        foreach (string root in new[] { _instance.path, _version })
        {
            foreach (string sub in new[] { "datapacks", "shaderpacks", "resourcepacks", "mods" })
            {
                var dir = Directory.CreateDirectory(Path.Combine(root, sub));
                string ext = sub == "mods" ? ".jar" : ".zip";
                foreach (string file in new[] { "a" + ext, "z" + ext, "keep.txt" })
                    File.WriteAllText(Path.Combine(dir.FullName, file), root);
            }
        }
        File.WriteAllText(Path.Combine(_mods, "b.jar.disabled"), "disabled");
    }

    public void Dispose()
    {
        Utils.SetRoot(_previousRoot);
        Config.CONFIG.data = _original;
        Directory.Delete(_home, true);
    }

    private PyDict Target => PyDict.Of("instance", _instance.name, "version", "V");
    private PyDict Request(string file = "a.jar") => PyDict.Of("instance", _instance.name, "version", "V", "filename", file);
    private PyDict Pack(string name) => PyDict.Of("instance", _instance.name, "filename", name);

#if WPF_CLIENT_TESTS
    private readonly BackendApi _backend = new(new EventBus());
    private Task<object> Call(string method, PyDict args) =>
        Task.FromResult(new RpcDispatcher(_backend).Call(method, args));
#else
    private async Task<object> Call(string method, PyDict args) =>
        (await TipCL.App.Common.InProcessApi.Instance.CallAsync<object>(method, args))!;
#endif

    private async Task<string[]> Entries(string method)
    {
        var rows = Assert.IsType<List<object>>(await Call(method, method == "get_installed_modpacks" ? PyDict.Of("instance", _instance.name) : Target));
        return rows.Select(row => row is PyDict d ? Py.S(d["filename"]) : Py.S(row)).ToArray();
    }

    private const string SavesOnly = "SavesOnly";

    private void SeedSavesOnlyDatapack()
    {
        string folder = Path.Combine(_instance.VersionsDir(), SavesOnly);
        Directory.CreateDirectory(Path.Combine(folder, "datapacks"));
        File.WriteAllText(Path.Combine(folder, SavesOnly + ".json"), "{}");
        VersionSettings.Save(_instance, SavesOnly, PyDict.Of("isolation", "saves"));
        File.WriteAllText(Path.Combine(folder, "datapacks", "local.zip"), "version-only");
    }

    [Fact]
    public async Task DatapackTargetsIncludeSavesOnlyWithoutChangingModTargets()
    {
        SeedSavesOnlyDatapack();
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async _ =>
        {
            async Task<string[]> Targets(PyDict args) =>
                Assert.IsType<List<object>>(await Call("get_mods_targets", args)).Cast<PyDict>()
                    .Select(row => Py.S(row["value"])).ToArray();
            Assert.Equal(new[] { "", "V" }, await Targets(PyDict.Of("instance", _instance.name)));
            var datapacks = await Targets(PyDict.Of("instance", _instance.name, "datapacks", true));
            Assert.Equal(new[] { "", SavesOnly, "V" }, datapacks);

            var shared = Assert.IsType<List<object>>(await Call("get_installed_datapacks",
                PyDict.Of("instance", _instance.name, "version", "")));
            Assert.Equal(new[] { "a.zip", "z.zip" }, shared.Select(Py.S));
            var local = Assert.IsType<List<object>>(await Call("get_installed_datapacks",
                PyDict.Of("instance", _instance.name, "version", datapacks[1])));
            Assert.Equal("local.zip", Assert.Single(local));
        });
    }

    [Fact]
    public async Task PublisherUsesOnlyTheSelectedVersionAndRejectsUnlistedTargets()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async _ =>
        {
            var plan = CatalogManagementPlan.Current(host);
            Assert.Equal(ReviewedPlan.Expected("catalog-manage", "3188548B514DE9411E41A6491A6BE20A093B8FBAE7801F9483C471AF2F02FFD9"), plan.Kind);
            if (!plan.Available)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => Call("get_installed_mod_entries", Target));
                await Assert.ThrowsAsync<InvalidOperationException>(() => Call("disable_mod", Request()));
                Assert.True(File.Exists(Path.Combine(_mods, "a.jar")));
                return;
            }
            Assert.Equal(new[] { "a.jar", "b.jar.disabled", "z.jar" }, await Entries("get_installed_mod_entries"));
            Assert.Equal(new[] { "a.jar", "z.jar" }, await Entries("get_installed_mods"));
            await Call("disable_mod", Request());
            Assert.True(File.Exists(Path.Combine(_mods, "a.jar.disabled")));
            await Call("enable_mod", Request("a.jar.disabled"));
            await Call("delete_mod", Request());
            Assert.False(File.Exists(Path.Combine(_mods, "a.jar")));
            Assert.True(File.Exists(Path.Combine(_instance.path, "mods", "a.jar")));
            await Assert.ThrowsAsync<ModError>(() => Call("delete_mod", Request("keep.txt")));
            await Assert.ThrowsAsync<ModError>(() => Call("disable_mod", Request("keep.txt")));
            foreach (string kind in new[] { "resourcepack", "shader", "datapack" })
            {
                string sub = kind == "shader" ? "shaderpacks" : kind + "s";
                Assert.Equal(new[] { "a.zip", "z.zip" }, await Entries("get_installed_" + kind + "s"));
                await Call("delete_" + kind, Request("a.zip"));
                Assert.False(File.Exists(Path.Combine(_version, sub, "a.zip")));
                Assert.True(File.Exists(Path.Combine(_instance.path, sub, "a.zip")));
                await Assert.ThrowsAsync<ModError>(() => Call("delete_" + kind, Request("keep.txt")));
                Assert.True(File.Exists(Path.Combine(_version, sub, "keep.txt")));
            }
            Assert.Equal(new[] { "Pack 3" }, await Entries("get_installed_modpacks"));
            await Assert.ThrowsAsync<InstanceError>(() => Call("delete_modpack", Pack("Pack 2")));
            Assert.Equal(new[] { "Pack 3" }, await Entries("get_installed_modpacks"));
            await Call("delete_modpack", Pack("Pack 3"));
            Assert.Empty(await Entries("get_installed_modpacks"));
            Assert.True(File.Exists(Path.Combine(_mods, "z.jar")));
        });
    }

    [Theory]
    [InlineData("delete_resourcepack", "resourcepacks")]
    [InlineData("delete_shader", "shaderpacks")]
    [InlineData("delete_datapack", "datapacks")]
    public async Task InstalledArchiveRemovalIsIdempotentOnlyForValidMissingTargets(string method, string folder)
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async _ =>
        {
            string local = Path.Combine(_version, folder);
            string shared = Path.Combine(_instance.path, folder, "a.zip");
            await Call(method, Request("a.zip"));
            await Call(method, Request("a.zip"));
            Assert.False(File.Exists(Path.Combine(local, "a.zip")));
            Assert.Equal(_instance.path, File.ReadAllText(shared));

            await Call(method, PyDict.Of("instance", _instance.name, "filename", "absent.jar", "version", ""));
            await Assert.ThrowsAsync<ModError>(() => Call(method, Request("absent.txt")));
            await Assert.ThrowsAsync<ModError>(() => Call(method, Request("..\\absent.zip")));
            await Assert.ThrowsAsync<ModError>(() => Call(method, Request("NUL.zip")));
            await Assert.ThrowsAsync<ModError>(() => Call(method,
                PyDict.Of("instance", _instance.name, "filename", "absent.zip", "version", "NotInstalled")));

            string collision = Directory.CreateDirectory(Path.Combine(local, "same.zip")).FullName;
            string child = Path.Combine(collision, "keep.txt");
            File.WriteAllText(child, "not an archive");
            await Assert.ThrowsAsync<ModError>(() => Call(method, Request("same.zip")));
            Assert.Equal("not an archive", File.ReadAllText(child));

            if (!OperatingSystem.IsWindows())
            {
                string target = Path.Combine(local, "does-not-exist");
                string link = Path.Combine(local, "dangling.zip");
                File.CreateSymbolicLink(link, target);
                await Assert.ThrowsAsync<ModError>(() => Call(method, Request("dangling.zip")));
                Assert.Equal(target, new FileInfo(link).LinkTarget);
            }
        });
    }

    [Fact]
    public async Task SelectedWorldPackCannotFallBackToASharedNamesake()
    {
        var host = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
            var world = Directory.CreateDirectory(Path.Combine(_version, "saves", "Home")).FullName;
            File.WriteAllText(Path.Combine(world, "level.dat"), "world");
            var args = Request("a.zip");
            args["save_name"] = "Home";
            args["explicit_source"] = true;
            var target = Assert.IsType<string>(await Call("install_datapack_into_save", args));
            Assert.Equal(Path.Combine(world, "datapacks", "a.zip"), target);
            Assert.Equal(_version, File.ReadAllText(target));
            File.Delete(Path.Combine(_version, "datapacks", "a.zip"));
            await Assert.ThrowsAsync<SaveError>(() => Call("install_datapack_into_save", args));
            Assert.Equal(_version, File.ReadAllText(target));
        });
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("safe")]
    [InlineData("payload")]
    [InlineData("permission")]
    public async Task ReviewedManagementOrdersRowsAndOnlyNarrowsTheHostsActions(string state)
    {
        var first = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(first, _home, manager =>
        {
            ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(_home, Id));
            if (state == "payload")
                File.AppendAllText(Path.Combine(new PluginDirs(_home).PluginDir(Id), PluginManifest.FileName), " ");
            if (state == "permission")
#if WPF_CLIENT_TESTS
                manager.State.Update(Id, r => r.GrantedPermissions.Clear());
#else
                manager.StateStore.Update(Id, r => r.GrantedPermissions.Clear());
#endif
            return Task.CompletedTask;
        });

        var host = new CompositionHost(Profile, safeMode: state == "safe");
        byte[] profile = File.ReadAllBytes(Profile);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
#if WPF_CLIENT_TESTS
            manager.Discover();
#endif
            manager.LoadEnabled();
            Assert.Equal(profile, File.ReadAllBytes(Profile));
            if (state == "safe")
            {
                Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter);
                Assert.NotEqual("rules", CatalogManagementPlan.Current(host).Kind);
                return;
            }
            if (state == "valid")
            {
                Assert.Equal("community." + Id, host.Provider(Cap));
                Assert.Equal(new[] { "b.jar.disabled", "z.jar", "a.jar" }, await Entries("get_installed_mod_entries"));
                Assert.Equal(new[] { "z.jar", "a.jar" }, await Entries("get_installed_mods"));
                foreach (string kind in new[] { "resourcepack", "shader", "datapack" })
                {
                    Assert.Equal(new[] { "z.zip", "a.zip" }, await Entries("get_installed_" + kind + "s"));
                    await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_" + kind, Request("a.zip")));
                    await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_" + kind, Request("absent.zip")));
                }
                await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_modpack", Pack("Pack 3")));
                await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_mod", Request()));
                await Assert.ThrowsAsync<InvalidOperationException>(() => Call("open_mods_folder", Target));
                await Call("disable_mod", Request());
                Assert.True(File.Exists(Path.Combine(_mods, "a.jar.disabled")));
                await Call("enable_mod", Request("a.jar.disabled"));
                Assert.Equal(new[] { "Pack 3" }, await Entries("get_installed_modpacks"));
                manager.SetEnabled(Id, false);
            }
            Assert.Contains(Cap, host.Pending);
            Assert.False(CatalogManagementPlan.Current(host).Available);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_mod", Request()));
            Assert.True(File.Exists(Path.Combine(_mods, "a.jar")));
            Assert.Equal(profile, File.ReadAllBytes(Profile));
            host.Select(Cap, null);
            if (CatalogManagementPlan.Current(host).Available)
                Assert.Equal(new[] { "a.jar", "z.jar" }, await Entries("get_installed_mods"));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReopenedCatalogProfileRejectsRetainedRowsUntilItsSelectionResolves(bool enabledOnDisk)
    {
        const string provider = "community." + Id;
        const string pin = provider + "@1.0.0";
        var first = new CompositionHost(Profile);
        string disabled = Path.Combine(_mods, "b.jar.disabled");
        string enabled = Path.Combine(_mods, "b.jar");
        string isolated = Path.Combine(_version, "resourcepacks", "a.zip");
        string shared = Path.Combine(_instance.path, "resourcepacks", "a.zip");
        string retainedId = "";
        await ReviewedPlan.WithManager(first, _home, async manager =>
        {
            ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(_home, Id));
            first.Select(Cap, pin);
            retainedId = (await Entries("get_installed_mod_entries"))[0];
            Assert.Equal("b.jar.disabled", retainedId);
            if (!enabledOnDisk) manager.SetEnabled(Id, false);
        });

        byte[] selectedProfile = File.ReadAllBytes(Profile);
        var reopened = new CompositionHost(Profile);
        Assert.Contains(Cap, reopened.Pending);
        async Task AssertPending()
        {
            Assert.Contains(Cap, reopened.Pending);
            Assert.False(CatalogManagementPlan.Current(reopened).Available);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("get_installed_mod_entries", Target));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("enable_mod", Request(retainedId)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_resourcepack", Request("a.zip")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_modpack", Pack("Pack 3")));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("open_mods_folder", Target));
            Assert.True(File.Exists(disabled));
            Assert.False(File.Exists(enabled));
            Assert.Equal(_version, File.ReadAllText(isolated));
            Assert.Equal(_instance.path, File.ReadAllText(shared));
            Assert.Equal(selectedProfile, File.ReadAllBytes(Profile));
        }

        await ReviewedPlan.WithManager(reopened, _home, async manager =>
        {
            // Stock has registered, but discovery has not registered the selected receipt.
            await AssertPending();
#if WPF_CLIENT_TESTS
            manager.Discover();
#endif
            manager.LoadEnabled();
            if (enabledOnDisk)
            {
                Assert.DoesNotContain(Cap, reopened.Pending);
                Assert.Equal(provider, reopened.Provider(Cap));
                Assert.Equal(retainedId, (await Entries("get_installed_mod_entries"))[0]);
                await Call("enable_mod", Request(retainedId));
                Assert.True(File.Exists(enabled));
                await Call("disable_mod", Request("b.jar"));
                manager.SetEnabled(Id, false);
            }
            await AssertPending();
            reopened.Select(Cap, null);
            Assert.DoesNotContain(Cap, reopened.Pending);
            Assert.DoesNotContain(provider, reopened.ExportJson());
        });

        byte[] defaultProfile = File.ReadAllBytes(Profile);
        var defaults = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(defaults, _home, async _ =>
        {
            Assert.DoesNotContain(Cap, defaults.Pending);
            Assert.Equal("tipcl.catalog.manage", defaults.Provider(Cap));
            if (CatalogManagementPlan.Default.Available)
            {
                Assert.Equal(new[] { "a.jar", "b.jar.disabled", "z.jar" }, await Entries("get_installed_mod_entries"));
                await Call("delete_resourcepack", Request("a.zip"));
                Assert.False(File.Exists(isolated));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => Call("delete_resourcepack", Request("a.zip")));
                Assert.True(File.Exists(isolated));
            }
            Assert.Equal(_instance.path, File.ReadAllText(shared));
            Assert.Equal(defaultProfile, File.ReadAllBytes(Profile));
        });
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public async Task StaleMediaFileNeverBecomesARecursiveDelete()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, _ =>
        {
            if (!CatalogManagementPlan.Current(host).Available) return Task.CompletedTask;
            const string kind = "resourcepacks";
            string file = Path.Combine(_version, kind, "a.zip");
            File.Delete(file);
            string dir = Directory.CreateDirectory(file).FullName;
            File.WriteAllText(Path.Combine(dir, "keep.txt"), "kept");
            void Delete(string version, bool directory) =>
                TipCL.App.Pages.Library.InstanceDetailPage.DeleteMedia(_instance.name, kind, version, file, directory);
            Assert.Throws<ModError>(() => Delete("V", false));
            Assert.Throws<ModError>(() => Delete("", true));
            Assert.True(File.Exists(Path.Combine(dir, "keep.txt")));
            Delete("V", true);
            Assert.False(Directory.Exists(dir));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task MountedInstalledListRedrawsOnRevocationWithoutManualReload() =>
        TipCL.Tests.App.TestApp.RunAsync(async () =>
        {
            var host = new CompositionHost(Profile);
            await ReviewedPlan.WithManager(host, _home, async manager =>
            {
                ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
                var page = new TipCL.App.Pages.Download.CatalogPage(TipCL.App.Pages.Download.CatalogKind.Mod);
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                T Field<T>(string name) => (T)page.GetType().GetField(name, flags)!.GetValue(page)!;
                var installed = Field<Avalonia.Controls.Primitives.ToggleButton>("_modeInstalled");
                var picker = Field<Avalonia.Controls.ComboBox>("_installedVer");
                var results = Field<Avalonia.Controls.StackPanel>("_results");
                var placeholder = Field<Avalonia.Controls.StackPanel>("_placeholder");
                var window = new Avalonia.Controls.Window { Width = 760, Height = 600, Content = page };

                async Task Until(Func<bool> ready)
                {
                    var limit = DateTime.UtcNow.AddSeconds(5);
                    while (!ready() && DateTime.UtcNow < limit)
                    {
                        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                        await Task.Delay(15);
                    }
                    Assert.True(ready(), "Installed catalog did not update");
                }
                bool HasVersion() => Field<object?>("_exports") is ValueTuple<string, string, List<string>> rows
                    && rows.Item2 == "V";

                // Enter Installed through the actual tab before attaching so startup never searches online.
                installed.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                window.Show();
                page.ShellAttach(null);
                try
                {
                    await Until(() => picker.Items.Count > 1);
                    picker.SelectedIndex = 1;
                    await Until(HasVersion);
                    var rows = Field<(string Instance, string Version, List<string> Names)>("_exports");
                    Assert.Equal(new[] { "b.jar.disabled", "z.jar", "a.jar" }, rows.Names);
                    Assert.Equal(3, results.Children.Count);

                    manager.SetEnabled(Id, false);
                    string off = I18nCore.Tr("已装内容管理扩展不可用，请在扩展系统中恢复或重新选择。");
                    await Until(() => placeholder.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Any(t => t.Text == off));
                    Assert.Null(Field<object?>("_exports"));
                    Assert.Empty(results.Children);
                    Assert.False(Field<Avalonia.Controls.ScrollViewer>("_resultsScroll").IsVisible);
                    Assert.False(picker.IsEnabled);
                    Assert.Equal(1, picker.SelectedIndex);

                    host.Select(Cap, null);
                    await Until(HasVersion);
                    Assert.True(picker.IsEnabled);
                    Assert.Equal(new[] { "a.jar", "b.jar.disabled", "z.jar" },
                        Field<(string Instance, string Version, List<string> Names)>("_exports").Names);
                }
                finally
                {
                    page.ShellDetach();
                    window.Close();
                }
            });
        });

    [Fact]
    public Task InstalledDatapackPickerReadsTheSavesOnlyVersionNotTheSharedFolder() =>
        TipCL.Tests.App.TestApp.RunAsync(async () =>
        {
            SeedSavesOnlyDatapack();
            var host = new CompositionHost();
            await ReviewedPlan.WithManager(host, _home, async _ =>
            {
                var page = new TipCL.App.Pages.Download.CatalogPage(TipCL.App.Pages.Download.CatalogKind.Datapack);
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                T Field<T>(string name) => (T)page.GetType().GetField(name, flags)!.GetValue(page)!;
                var load = page.GetType().GetMethod("LoadInstalledAsync", flags)!;
                var instance = Field<Avalonia.Controls.ComboBox>("_inst");
                page.GetType().GetField("_sync", flags)!.SetValue(page, true);
                instance.Items.Add(_instance.name);
                instance.SelectedIndex = 0;

                await (Task)load.Invoke(page, null)!;
                Assert.Equal(new[] { "a.zip", "z.zip" },
                    Field<(string Instance, string Version, List<string> Names)>("_exports").Names);
                var picker = Field<Avalonia.Controls.ComboBox>("_installedVer");
                Assert.StartsWith(SavesOnly + " · ", Assert.IsType<string>(picker.Items[1]));
                picker.SelectedIndex = 1;
                await (Task)load.Invoke(page, null)!;
                var shown = Field<(string Instance, string Version, List<string> Names)>("_exports");
                Assert.Equal(SavesOnly, shown.Version);
                Assert.Equal("local.zip", Assert.Single(shown.Names));
            });
        });

    [Theory]
    [InlineData("get_mods_targets")]
    [InlineData("get_installed_mod_entries")]
    public Task LateInstalledReadCannotRepaintOrUseARevokedRow(string method) =>
        TestApp.RunAsync(async () =>
        {
            var host = new CompositionHost(Profile);
            await ReviewedPlan.WithManager(host, _home, async manager =>
            {
                ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
                host.Select(Cap, null);
                var api = new DelayedInstalledReader();
                var page = new CatalogPage(CatalogKind.Mod, api);
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                T Field<T>(string name) => (T)page.GetType().GetField(name, flags)!.GetValue(page)!;
                var installed = Field<ToggleButton>("_modeInstalled");
                var picker = Field<ComboBox>("_installedVer");
                var results = Field<StackPanel>("_results");
                var window = new Window { Width = 760, Height = 600, Content = page };
                void OpenInstalled() => installed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                static async Task Until(Func<bool> ready)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!ready()) await Task.Delay(15, timeout.Token);
                }

                (string Instance, string Version, List<string> Names)? Snapshot() =>
                    Field<(string, string, List<string>)?>("_exports");

                OpenInstalled();
                window.Show();
                page.ShellAttach(null);
                try
                {
                    await Until(() => picker.Items.Count > 1 && Snapshot()?.Version == "");
                    picker.SelectedIndex = 1;
                    await Until(() => Snapshot()?.Version == "V" && results.Children.Count == 3);
                    Assert.Equal(new[] { "a.jar", "b.jar.disabled", "z.jar" }, Snapshot()!.Value.Names);
                    var oldRow = results.Children[1];
                    var oldSwitch = Assert.Single(oldRow.GetLogicalDescendants().OfType<CheckBox>());
                    // Return to the very same default provider before the dispatcher refreshes.
                    // This is the still-rendered row, not a detached row rejected by a newer load.
                    host.Select(Cap, "community." + Id);
                    host.Select(Cap, null);
                    oldSwitch.IsChecked = true;
                    Assert.True(oldSwitch.IsEnabled);
                    Assert.True(File.Exists(Path.Combine(_mods, "b.jar.disabled")));
                    await Until(() => results.Children.Count == 3 && !ReferenceEquals(results.Children[1], oldRow));

                    // Keep an actual old-version RPC reply suspended after the backend has read it.
                    api.DelayNext(method);
                    OpenInstalled();
                    await api.Captured.Task.WaitAsync(TimeSpan.FromSeconds(5));

                    string extraDir = Directory.CreateDirectory(Path.Combine(_instance.path, "versions", "Z")).FullName;
                    File.WriteAllText(Path.Combine(extraDir, "Z.json"), "{}");
                    File.WriteAllText(Path.Combine(extraDir, "tipcl.json"), "{\"isolation\":\"all\"}");
                    File.Delete(Path.Combine(_mods, "z.jar"));
                    host.Select(Cap, "community." + Id);
                    host.Select(Cap, null);

                    await Until(() => picker.Items.Count == 3 && Snapshot()?.Version == "V" && results.Children.Count == 2);
                    var freshPicker = picker.Items.OfType<string>().ToArray();
                    int reads = api.ModReads;
                    api.Resume.TrySetResult();
                    await api.Returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    Assert.Equal(reads, api.ModReads);
                    Assert.Equal(freshPicker, picker.Items.OfType<string>().ToArray());
                    Assert.Equal(new[] { "a.jar", "b.jar.disabled" }, Snapshot()!.Value.Names);

                    var freshSwitch = Assert.Single(results.Children[1].GetLogicalDescendants().OfType<CheckBox>());
                    freshSwitch.IsChecked = true;
                    await Until(() => Snapshot()?.Names.Contains("b.jar") == true);
                    Assert.True(File.Exists(Path.Combine(_mods, "b.jar")));
                    Assert.False(File.Exists(Path.Combine(_mods, "b.jar.disabled")));
                    Assert.False(File.Exists(Path.Combine(_instance.path, "mods", "b.jar")));
                }
                finally
                {
                    api.Resume.TrySetResult();
                    page.ShellDetach();
                    window.Close();
                }
            });
        });

    [Fact]
    public Task FailedInstalledTargetReadKeepsVersionAndRetryDoesNotUseSharedScope() =>
        TestApp.RunAsync(async () =>
        {
            var host = new CompositionHost();
            File.WriteAllText(Path.Combine(_mods, "isolated-only.jar"), "isolated");
            File.WriteAllText(Path.Combine(_instance.path, "mods", "shared-only.jar"), "shared");
            await ReviewedPlan.WithManager(host, _home, async _ =>
            {
                var api = new DelayedInstalledReader();
                var page = new CatalogPage(CatalogKind.Mod, api);
                const System.Reflection.BindingFlags flags =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                T Field<T>(string name) => (T)page.GetType().GetField(name, flags)!.GetValue(page)!;
                var installed = Field<ToggleButton>("_modeInstalled");
                var picker = Field<ComboBox>("_installedVer");
                var results = Field<StackPanel>("_results");
                var placeholder = Field<StackPanel>("_placeholder");
                var exporter = Field<Button>("_exportAll");
                var window = new Window { Width = 760, Height = 600, Content = page };
                void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                (string Instance, string Version, List<string> Names)? Snapshot() =>
                    Field<(string, string, List<string>)?>("_exports");

                static async Task Until(Func<bool> ready)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    while (!ready()) await Task.Delay(15, timeout.Token);
                }

                Click(installed);
                window.Show();
                page.ShellAttach(null);
                try
                {
                    await Until(() => picker.Items.Count > 1 && Snapshot()?.Version == "");
                    picker.SelectedIndex = 1;
                    await Until(() => Snapshot()?.Version == "V");
                    Assert.Contains("isolated-only.jar", Snapshot()!.Value.Names);
                    var selection = picker.SelectedItem;
                    int modReads = api.ModReads;
                    const string error = "synthetic installed-target lookup failure";
                    api.DelayNext("get_mods_targets", new IOException(error));
                    Click(installed);
                    await api.Captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.False(picker.IsEnabled);
                    Assert.Equal(selection, picker.SelectedItem);

                    api.Resume.TrySetResult();
                    await api.Returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Until(() => placeholder.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == error));
                    Assert.Equal(selection, picker.SelectedItem);
                    Assert.False(picker.IsEnabled);
                    Assert.Empty(results.Children);
                    Assert.Null(Snapshot());
                    Assert.False(exporter.IsVisible);
                    Assert.Equal(modReads, api.ModReads);

                    var retry = Assert.Single(placeholder.GetLogicalDescendants().OfType<Button>().Where(b =>
                        Avalonia.Automation.AutomationProperties.GetName(b) == I18nCore.Tr("重试")));
                    Click(retry);
                    await Until(() => picker.IsEnabled && Snapshot()?.Version == "V");
                    Assert.Equal(selection, picker.SelectedItem);
                    Assert.Contains("isolated-only.jar", Snapshot()!.Value.Names);
                    Assert.DoesNotContain("shared-only.jar", Snapshot()!.Value.Names);
                    Assert.Equal("shared", File.ReadAllText(Path.Combine(_instance.path, "mods", "shared-only.jar")));
                }
                finally
                {
                    api.Resume.TrySetResult();
                    page.ShellDetach();
                    window.Close();
                }
            });
        });

    private sealed class DelayedInstalledReader : IApi
    {
        private static readonly IApi Live = InProcessApi.Instance;
        private string? _nextMethod;
        private IOException? _nextFailure;
        public readonly TaskCompletionSource Captured = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Returned = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ModReads { get; private set; }

        public void DelayNext(string method, IOException? failure = null)
        {
            _nextFailure = failure;
            _nextMethod = method;
        }

        private async Task<T?> Read<T>(string method, Task<T?> reply)
        {
            if (method == "get_installed_mod_entries") ++ModReads;
            bool delay = _nextMethod == method;
            var failure = delay ? _nextFailure : null;
            if (delay)
            {
                _nextMethod = null;
                _nextFailure = null;
            }
            T? value = await reply;
            if (delay)
            {
                Captured.TrySetResult();
                await Resume.Task;
                Returned.TrySetResult();
                if (failure != null) throw failure;
            }
            return value;
        }

        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default) =>
            Read(method, Live.CallAsync<T>(method, args, ct));

        public async Task<T?> TryCallAsync<T>(string method, T? fallback = default, object? args = null, CancellationToken ct = default)
        {
            // Match the production API's best-effort contract when exercising the old path.
            try { return await Read(method, Live.TryCallAsync(method, fallback, args, ct)); }
            catch (IOException) { return fallback; }
        }

        public event Action<ApiEvent>? BridgeEvent
        {
            add => Live.BridgeEvent += value;
            remove => Live.BridgeEvent -= value;
        }

        public Task<TaskRow> StartTaskAsync(string title, Func<TaskProgress, CancellationToken, Task> work, CancellationToken ct = default) =>
            Live.StartTaskAsync(title, work, ct);

        public void RaiseEvent(ApiEvent ev) => Live.RaiseEvent(ev);
        public bool CancelTask(string taskId) => Live.CancelTask(taskId);
    }

    private sealed class ApiBackend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, System.Threading.CancellationToken ct = default)
            => TipCL.App.Common.InProcessApi.Instance.CallAsync<T>(method, args, ct);
    }
#endif

    [Fact]
    public async Task AgentInventoryActionsAndUndoUseTheSameVersion()
    {
        var host = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
            var request = Request("b.jar.disabled");
            Assert.Equal(new[] { Path.Combine(_mods, "b.jar"), Path.Combine(_mods, "b.jar.disabled") },
                Tools.AffectedPaths("enable_mod", request, _instance.name));
            var args = PyDict.Of("instance", _instance.name, "version", "V");
#if WPF_CLIENT_TESTS
            var rows = Assert.IsType<List<object>>(Tools.ExecuteTool(_backend, "list_mods", args));
            Assert.Equal("b.jar.disabled", ((PyDict)rows[0])["filename"]);
            Tools.ExecuteTool(_backend, "enable_mod", request);
            Assert.True(File.Exists(Path.Combine(_mods, "b.jar")));
            Tools.ExecuteTool(_backend, "disable_mod", Request("b.jar"));
            Assert.Throws<InvalidOperationException>(() => Tools.ExecuteTool(_backend, "delete_mod", Request()));
#else
            var runner = new ToolRunner(new ApiBackend())
            {
                PermissionMode = "default",
                Confirm = (_, _, _, _) => Task.FromResult((true, false))
            };
            var listed = new ToolCall("read", "list_mods", args);
            var rows = Assert.IsType<List<object>>(PyJson.Loads(await runner.RunAsync(listed)));
            Assert.Equal("b.jar.disabled", ((PyDict)rows[0])["filename"]);
            var on = new ToolCall("on", "enable_mod", request);
            await runner.RunAsync(on);
            Assert.Equal(ToolCallStatus.COMPLETED, on.status);
            Assert.True(File.Exists(Path.Combine(_mods, "b.jar")));
            var off = new ToolCall("off", "disable_mod", Request("b.jar"));
            await runner.RunAsync(off);
            Assert.Equal(ToolCallStatus.COMPLETED, off.status);
            var delete = new ToolCall("remove", "delete_mod", Request());
            await runner.RunAsync(delete);
            Assert.Equal(ToolCallStatus.FAILED, delete.status);
#endif
            Assert.True(File.Exists(Path.Combine(_mods, "b.jar.disabled")));
            Assert.True(File.Exists(Path.Combine(_mods, "a.jar")));
            Assert.False(File.Exists(Path.Combine(_instance.path, "mods", "b.jar")));
            Assert.Equal(new[] { "b.jar.disabled", "z.jar", "a.jar" }, await Entries("get_installed_mod_entries"));
        });
    }

    [Theory]
    [InlineData("\"reverse\"", "\"path\"")]
    [InlineData("\"disable\"", "\"enable\"")]
    [InlineData("\"disable\"", "\"run\"")]
    [InlineData("\"disabledFirst\": true", "\"disabledFirst\": 1")]
    [InlineData("\"order\"", "\"directory\"")]
    [InlineData("\"runtime\": \"declarative\"", "\"runtime\": \"node\", \"main\": \"a.js\"")]
    public void InvalidRulesCannotSupplyOperationsOrDirectories(string before, string after)
    {
        string sample = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(before, sample);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(sample.Replace(before, after)));
    }
}
