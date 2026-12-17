using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class GlobalModPlanTests : IDisposable
{
    private const string Id = "curated-global-mods", Cap = GlobalModPlan.Capability, Version = "1.20.1";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-global-mods-").FullName;
    private readonly string _previous = Utils.ROOT;
    private readonly Instance _game;
    private string Profile => Path.Combine(_home, "composition.json");
    private string Source(string file) => Path.Combine(GlobalMods.Root(), file);
    private string Dest(string file) => Path.Combine(_game.path, "mods", file);

    public GlobalModPlanTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
        _game = new Instance(Instances.RootName());
        _game.EnsureStandardDirs();
        Directory.CreateDirectory(Path.Combine(_game.VersionsDir(), Version));
        VersionSettings.Save(_game, Version, PyDict.Of("isolation", "none", "memory_mb", 1024L));
        Directory.CreateDirectory(GlobalMods.Root());
        File.WriteAllText(Source("a.jar"), "global");
        File.WriteAllText(Source("z.jar.disabled"), "disabled");
        File.WriteAllText(Source("test-extra.jar"), "example");
        File.WriteAllText(Source("notes.disabled"), "leave alone");
    }

    public void Dispose()
    {
        Utils.SetRoot(_previous);
        Config.Reset();
        Directory.Delete(_home, true);
    }

#if WPF_CLIENT_TESTS
    private readonly RpcDispatcher _rpc = new(new BackendApi(new EventBus()));
    private Task<object> Call(string method, PyDict args) => Task.FromResult(_rpc.Call(method, args));
#else
    private async Task<object> Call(string method, PyDict args) =>
        (await InProcessApi.Instance.CallAsync<object>(method, args))!;
#endif
    private Task<object> Toggle(string file, object enabled) =>
        Call("set_global_mod_enabled", PyDict.Of("filename", file, "enabled", enabled));
    private async Task<string[]> Names()
    {
        var rows = Assert.IsType<List<object>>(await Call("list_global_mods", new PyDict())).Cast<PyDict>().ToList();
#if WPF_CLIENT_TESTS
        var dto = ReviewedPlan.ReadDto<TipCL.Models.GlobalModRow>(PyJson.Dumps(rows.Single(row => Py.S(row["filename"]) == "a.jar")));
        Assert.Equal(6L, dto.Bytes);
#endif
        return rows.Select(row => Py.S(row["filename"])).ToArray();
    }

    private long Prepare() => Assert.IsType<long>(LaunchFlow.Prepare(_game, Version)["global_mods"]);

    [Fact]
    public async Task PublisherUsesOneLeafAndDoesNotOverwriteTheOtherState()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async _ =>
        {
            var plan = GlobalModPlan.Current(host);
            Assert.Equal(ReviewedPlan.Expected("global-mods", "A946A0C90A78DEAB3E5C584B73094D55E2C7AE3E30BC9AD066C24D8B9BA6F296"), plan.Kind);
            if (!plan.Available)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(Names);
                await Assert.ThrowsAsync<InvalidOperationException>(() => Toggle("a.jar", false));
                await Assert.ThrowsAsync<InvalidOperationException>(() => Call("open_global_mods", new PyDict()));
                Assert.Equal(0L, Prepare());
                Assert.False(File.Exists(Dest("a.jar")));
                return;
            }
            Assert.Equal(new[] { "a.jar", "test-extra.jar", "z.jar.disabled" }, await Names());
            Assert.Equal("a.jar.disabled", await Toggle("a.jar", false));
            Assert.Equal("a.jar", await Toggle("a.jar.disabled", true));
            File.WriteAllText(Source("a.jar.disabled"), "local");
            await Assert.ThrowsAsync<OSError>(() => Toggle("a.jar", false));
            Assert.Equal("local", File.ReadAllText(Source("a.jar.disabled")));
            Assert.Equal("global", File.ReadAllText(Source("a.jar")));
            await Assert.ThrowsAsync<ModError>(() => Toggle("notes.disabled", true));
            await Assert.ThrowsAsync<ValueError>(() => Toggle("a.jar", "false"));
            string victim = Path.Combine(Directory.GetParent(GlobalMods.Root())!.FullName, "victim.jar");
            File.WriteAllText(victim, "outside");
            foreach (string path in new[] { "../victim.jar", @"..\victim.jar", victim })
                await Assert.ThrowsAsync<ModError>(() => Toggle(path, false));
            Assert.Equal("outside", File.ReadAllText(victim));
            Assert.Equal("leave alone", File.ReadAllText(Source("notes.disabled")));
        });
    }

    [Fact]
    public async Task DisablingAGlobalModAlsoWithdrawsTheHostCopyOnTheNextLaunch()
    {
        var host = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
            Assert.Equal(1L, Prepare());
            Assert.Equal("a.jar.disabled", await Toggle("a.jar", false));
            Assert.Equal(0L, Prepare());
            Assert.False(File.Exists(Dest("a.jar")));
            Assert.Equal("global", File.ReadAllText(Source("a.jar.disabled")));
        });
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("safe")]
    [InlineData("permission")]
    [InlineData("payload")]
    public async Task ReviewedSelectionIsColdLoadedAndNeitherRevokedNorMissingRulesBroadenIt(string state)
    {
        var first = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(first, _home, manager =>
        {
            ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(_home, Id));
            if (state == "permission")
#if WPF_CLIENT_TESTS
                manager.State.Update(Id, r => r.GrantedPermissions.Clear());
#else
                manager.StateStore.Update(Id, r => r.GrantedPermissions.Clear());
#endif
            if (state == "payload")
                File.AppendAllText(Path.Combine(new PluginDirs(_home).PluginDir(Id), PluginManifest.FileName), " ");
            return Task.CompletedTask;
        });

        var host = new CompositionHost(Profile, safeMode: state == "safe");
        byte[] before = File.ReadAllBytes(Profile);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
#if WPF_CLIENT_TESTS
            manager.Discover();
#endif
            manager.LoadEnabled();
            Assert.Equal(before, File.ReadAllBytes(Profile));
            if (state == "safe")
            {
                Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter);
                Assert.NotEqual("rules", GlobalModPlan.Current(host).Kind);
                return;
            }
            if (state == "valid")
            {
                Assert.Equal(new[] { "z.jar.disabled", "a.jar", "test-extra.jar" }, await Names());
                await Assert.ThrowsAsync<InvalidOperationException>(() => Toggle("z.jar.disabled", true));
                Assert.Equal(1L, Prepare());
                Assert.Equal("global", File.ReadAllText(Dest("a.jar")));
                Assert.False(File.Exists(Dest("test-extra.jar")));
                Assert.Equal(0L, Prepare());
                using (host.Acquire(Cap))
                    Assert.Throws<InvalidOperationException>(() => host.Select(Cap, null));
                manager.SetEnabled(Id, false);
            }
            Assert.Contains(Cap, host.Pending);
            await Assert.ThrowsAsync<InvalidOperationException>(Names);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Toggle("a.jar", false));
            Assert.Equal(0L, Prepare());
            Assert.False(File.Exists(Dest("a.jar")));
            Assert.False(File.Exists(Dest("test-extra.jar")));
            Assert.Equal("global", File.ReadAllText(Source("a.jar")));
            Assert.Equal(before, File.ReadAllBytes(Profile));
            host.Select(Cap, null);
            Assert.Equal(GlobalModPlan.Default.Available ? 2L : 0L, Prepare());
        });
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public Task RealDialogRefreshesAfterTogglesAndRevocation() => TipCL.Tests.App.TestApp.RunAsync(async () =>
    {
        var host = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            File.Delete(Source("test-extra.jar"));
            File.Delete(Source("z.jar.disabled"));
            string manifest = File.ReadAllText(ReviewedPlan.Sample(Id)).Replace("[\"disable\", \"open\"]", "[\"disable\", \"enable\"]");
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id, manifest));
            var previous = Dlg.Owner;
            var window = new Window { Width = 720, Height = 460, Content = new Border() };
            window.Show();
            Dlg.Owner = window;
            try
            {
                var showing = TipCL.App.Pages.Version.GlobalModsDialog.ShowAsync();
                async Task<CheckBox> Row(string name, bool enabled)
                {
                    var limit = DateTime.UtcNow.AddSeconds(5);
                    while (DateTime.UtcNow < limit)
                    {
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                        Dispatcher.UIThread.RunJobs();
                        var dialog = window.OwnedWindows.FirstOrDefault();
                        if (dialog != null && dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == name))
                        {
                            var box = dialog.GetVisualDescendants().OfType<CheckBox>().Single();
                            Assert.Equal(enabled, box.IsChecked);
                            return box;
                        }
                        await Task.Delay(15);
                    }
                    throw new TimeoutException("Missing row " + name);
                }

                (await Row("a.jar", true)).IsChecked = false;
                (await Row("a.jar.disabled", false)).IsChecked = true;
                var stale = await Row("a.jar", true);
                manager.SetEnabled(Id, false);
                // The old handler must also refuse a click before the dispatcher redraws.
                stale.IsChecked = false;
                var dialog = window.OwnedWindows.Single();
                string unavailable = I18nCore.Tr("全局模组扩展不可用，请在扩展系统中恢复或重新选择。");
                var limit = DateTime.UtcNow.AddSeconds(5);
                while (!dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == unavailable)
                    && DateTime.UtcNow < limit)
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(15);
                }
                Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == unavailable);
                Assert.Empty(dialog.GetVisualDescendants().OfType<CheckBox>());
                Assert.Equal("global", File.ReadAllText(Source("a.jar")));
                Assert.False(File.Exists(Source("a.jar.disabled")));

                host.Select(Cap, null);
                await Row("a.jar", true);
                dialog.Close();
                await showing.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                window.Close();
                Dlg.Owner = previous;
            }
        });
    });
#endif

    [Fact]
    public async Task WorkflowOptOutRetiresOnlyOwnedUnchangedFiles()
    {
        var host = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(host, _home, manager =>
        {
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
            File.WriteAllText(Source("mine.jar"), "global");
            File.WriteAllText(Source("private.jar"), "global");
            File.WriteAllText(Source("disabled.jar"), "global");
            File.WriteAllText(Dest("mine.jar"), "personal");
            File.WriteAllText(Dest("disabled.jar.disabled"), "paused");
            Assert.Equal(2L, Prepare());
            Assert.Equal("personal", File.ReadAllText(Dest("mine.jar")));
            Assert.False(File.Exists(Dest("disabled.jar")));
            // Replace the managed entry with a new, same-length user file. Do not write through a link.
            File.Delete(Dest("private.jar"));
            File.WriteAllText(Dest("private.jar"), "edited");
            File.SetLastWriteTimeUtc(Dest("private.jar"), File.GetLastWriteTimeUtc(Source("private.jar")));
            const string local = "local-first-launch";
            ReviewedPlan.Install(manager, host, local, "service.launch.workflow", ReviewedPlan.Package(_home, local));
            Assert.Equal(0L, Prepare());
            Assert.False(File.Exists(Dest("a.jar")));
            Assert.Equal("personal", File.ReadAllText(Dest("mine.jar")));
            Assert.Equal("edited", File.ReadAllText(Dest("private.jar")));
            Assert.Equal("paused", File.ReadAllText(Dest("disabled.jar.disabled")));
            Assert.Equal("global", File.ReadAllText(Source("a.jar")));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task PreflightUsesTheSameRealJarsWithoutInjectingThem()
    {
        static void WriteMod(string file, string id)
        {
            using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open());
            writer.Write(PyJson.Dumps(PyDict.Of("schemaVersion", 1L, "id", id, "version", "1.0.0")));
        }
        bool HasDuplicate() => Py.ListOr(Preflight.CheckLaunch(_game, Version)["items"])
            .Cast<PyDict>().Any(item => item.Get("code") is "mod_duplicate");
        var host = new CompositionHost(Profile);
        await ReviewedPlan.WithManager(host, _home, manager =>
        {
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
            WriteMod(Dest("local.jar"), "testsame");
            WriteMod(Source("test-filtered.jar"), "testsame");
            Assert.False(HasDuplicate());
            WriteMod(Source("included.jar"), "testsame");
            Assert.True(HasDuplicate());
            Assert.False(File.Exists(Dest("included.jar")));
            Assert.Equal(2L, Prepare());
            Assert.True(File.Exists(Dest("included.jar")));
            Assert.False(File.Exists(Dest("test-filtered.jar")));
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData("\"test-\"", "\"../outside\"")]
    [InlineData("\"test-\"", "\"demo-\", \"DEMO-\"")]
    [InlineData("\"enabled\"", "\"always\"")]
    [InlineData("\"disable\"", "\"install\"")]
    [InlineData("\"open\"", "\"open\", \"open\"")]
    [InlineData("\"order\":", "\"root\": \"elsewhere\", \"order\":")]
    [InlineData("\"declarative\"", "\"node\", \"main\": \"index.js\"")]
    public void NoExtraPermissionsPathsOrExecutablePackages(string before, string after)
    {
        string manifest = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(before, manifest);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(manifest.Replace(before, after)));
    }
}
