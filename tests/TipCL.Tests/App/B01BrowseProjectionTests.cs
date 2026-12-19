using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Version;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class B01BrowseProjectionTests
{
    private const string SampleId = "rule-save-presentation";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ApprovedSavePresentationRebindsTheOpenBrowserWithoutChangingTheWorld(bool startWithMissingSelection) =>
        TestApp.RunAsync(async () =>
        {
            using var fixture = new B01ReadFixture();
            fixture.RequireNoRecoveryArtifacts();
            var beforeHook = PluginHooks.OnFailure;
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(fixture.Home));
            if (startWithMissingSelection)
            {
                using (host.Register(BusinessServices.Saves, "fixture.b01-unavailable", SaveIndex.Latest))
                    host.Select(BusinessServices.Saves, "fixture.b01-unavailable");
                Assert.Contains(BusinessServices.Saves, host.Pending);
            }
            var beforeTasks = TaskStore.Rows.Select(row => row.Id).ToArray();
            var owner = new Window { Width = 1160, Height = 760 };
            owner.Show();
            Task opened = SaveManagerDialog.ShowForTestsAsync(B01ReadFixture.InstanceName, B01ReadFixture.IsolatedVersion,
                B01ReadFixture.IsolatedFolder, owner, fixture.ReadFixtureDetail);
            try
            {
                var panel = Assert.Single(owner.OwnedWindows);
                string flatLabel = B01ReadFixture.InstanceName + " · " + I18nCore.Tr("共享存档（未隔离的版本共用）");
                string locked = I18nCore.Tr("游戏正在使用");
                string worldPath = System.IO.Path.Combine(fixture.IsolatedGameDir, "saves", B01ReadFixture.IsolatedFolder);
                if (BusinessServices.SaveCatalog.Kind == "publisher")
                {
                    await Wait(() => TreeLabels(panel).Contains(B01ReadFixture.InstanceName) &&
                        IsBadge(panel, B01ReadFixture.IsolatedVersionLabel), "official group and version tag");
                    Assert.DoesNotContain(flatLabel, TreeLabels(panel));
                    AssertRowBefore(panel, B01ReadFixture.SharedFolder, B01ReadFixture.SameScopeFolder);
                }
                else
                {
                    await Wait(() => Has(panel, locked) && Has(panel, worldPath), "host emergency detail still visible");
                }

                Assert.Equal(!BusinessServices.SaveCatalog.Available, CatalogWarningVisible(panel));
                ApproveSample(fixture, host, plugins);
                await Wait(() => TreeLabels(panel).Contains(flatLabel) &&
                    Has(panel, B01ReadFixture.IsolatedVersionLabel) && !IsBadge(panel, B01ReadFixture.IsolatedVersionLabel) &&
                    IsBadge(panel, I18nCore.Tr("创造")),
                    "approved scope headings and version moved into details");
                Assert.False(CatalogWarningVisible(panel), "An approved presentation must hide the emergency warning without reopening.");
                Assert.DoesNotContain(B01ReadFixture.InstanceName, TreeLabels(panel));
                AssertRowBefore(panel, B01ReadFixture.SameScopeFolder, B01ReadFixture.SharedFolder);
                Assert.True(IsBadge(panel, I18nCore.Tr("创造")));
                Assert.True(IsBadge(panel, I18nCore.Tr("允许作弊")));
                Assert.True(Has(panel, B01ReadFixture.IsolatedTitle));
                Assert.True(Has(panel, locked));
                Assert.True(Has(panel, worldPath));
                Assert.True(Has(panel, B01ReadFixture.IsolatedSeed));
                Assert.True(Has(panel, I18nCore.Tr("操作")));

                plugins.SetEnabled(SampleId, false);
                Assert.Contains(BusinessServices.Saves, host.Pending);
                await Wait(() => Has(panel, B01ReadFixture.IsolatedVersionLabel) &&
                    !IsBadge(panel, I18nCore.Tr("创造")) && Has(panel, locked) && Has(panel, worldPath),
                    "disabled provider leaves readable emergency facts, not its former badges");
                Assert.True(CatalogWarningVisible(panel), "Disabling the selected presentation must show the emergency warning without reopening.");
                Assert.True(Has(panel, B01ReadFixture.IsolatedTitle));
                Assert.True(Has(panel, B01ReadFixture.IsolatedSeed));
                AssertRowBefore(panel, B01ReadFixture.SharedFolder, B01ReadFixture.SameScopeFolder);

                host.Select(BusinessServices.Saves, null);
                Assert.DoesNotContain(BusinessServices.Saves, host.Pending);
                if (SaveIndex.Standard.Kind == "publisher")
                    await Wait(() => TreeLabels(panel).Contains(B01ReadFixture.InstanceName) &&
                        IsBadge(panel, B01ReadFixture.IsolatedVersionLabel) && Has(panel, locked) && Has(panel, worldPath),
                        "explicit reset restores the physically present publisher presentation");
                Assert.Equal(!BusinessServices.SaveCatalog.Available, CatalogWarningVisible(panel));
                Assert.Equal(beforeTasks, TaskStore.Rows.Select(row => row.Id).ToArray());
            }
            finally
            {
                foreach (var panel in owner.OwnedWindows.ToArray()) panel.Close();
                await opened;
                owner.Close();
                PluginHooks.OnFailure = beforeHook;
            }

            fixture.RequireNoRecoveryArtifacts();
            AssertUnchanged(fixture);
        });

    [Fact]
    public Task ClassicAndLocalListSavesKeepTheOriginalScopedRows() =>
        TestApp.RunAsync(async () =>
        {
            using var fixture = new B01ReadFixture();
            fixture.RequireNoRecoveryArtifacts();
            var beforeHook = PluginHooks.OnFailure;
            var previousOwner = Dlg.Owner;
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(fixture.Home));
            var owner = new Window { Width = 920, Height = 600 };
            owner.Show();
            Dlg.Owner = owner;
            Task? classic = null;
            try
            {
                var shared = await Rows("");
                var isolated = Assert.Single(await Rows(B01ReadFixture.IsolatedVersion));
                Assert.Equal(B01ReadFixture.IsolatedFolder, Py.S(isolated.Get("name")));
                foreach (var row in shared.Append(isolated))
                    Assert.Equal(new[] { "bytes", "icon", "mtime", "name", "path" }, row.Keys.OrderBy(x => x, StringComparer.Ordinal));
                Assert.Equal(new[] { B01ReadFixture.SharedFolder, B01ReadFixture.SameScopeFolder },
                    shared.Select(row => Py.S(row.Get("name"))).OrderBy(x => x, StringComparer.Ordinal));

                ApproveSample(fixture, host, plugins);
                var after = await Rows("");
                Assert.Equal(new[] { B01ReadFixture.SameScopeFolder, B01ReadFixture.SharedFolder },
                    after.Select(row => Py.S(row.Get("name"))));
                var afterIsolated = Assert.Single(await Rows(B01ReadFixture.IsolatedVersion));
                Assert.Equal(Py.S(isolated.Get("path")), Py.S(afterIsolated.Get("path")));

                classic = SavesDialog.ShowClassicAsync(B01ReadFixture.InstanceName, B01ReadFixture.IsolatedVersion);
                await Wait(() => owner.OwnedWindows.Any(), "ordinary classic dialog");
                var panel = Assert.Single(owner.OwnedWindows);
                Assert.True(Has(panel, B01ReadFixture.IsolatedFolder));
                Assert.False(Has(panel, B01ReadFixture.SharedFolder));
                panel.Close();
                await classic;
            }
            finally
            {
                foreach (var panel in owner.OwnedWindows.ToArray()) panel.Close();
                if (classic != null) await classic;
                owner.Close();
                Dlg.Owner = previousOwner;
                PluginHooks.OnFailure = beforeHook;
            }

            fixture.RequireNoRecoveryArtifacts();
            AssertUnchanged(fixture);

            static async Task<PyDict[]> Rows(string version) =>
                Assert.IsType<System.Collections.Generic.List<object>>(await InProcessApi.Instance.CallAsync<System.Collections.Generic.List<object>>(
                    "list_saves", new { instance = B01ReadFixture.InstanceName, version })).OfType<PyDict>().ToArray();
        });

    private static void ApproveSample(B01ReadFixture fixture, CompositionHost host, PluginHost plugins)
    {
        var manager = plugins.Management();
        manager.Entries = () => throw new InvalidOperationException("This local fixture must not touch a marketplace.");
        using var install = manager.PrepareLocal(ReviewedPlan.Package(fixture.Home, SampleId));
        manager.Execute(install);
        var pending = plugins.StateStore.Get(SampleId);
        Assert.True(pending.RequiresConsent);
        Assert.Empty(pending.GrantedPermissions);
        var status = plugins.ApproveAndEnable(SampleId, new[] { BusinessServices.Saves },
            pending.ContentHash, ProviderReviewPurpose.SavePresentationV2);
        Assert.Equal("running", status.Get("state"));
        Assert.False(plugins.Runtime.HostRunning);
        host.Select(BusinessServices.Saves, "community." + SampleId);
    }

    private static bool CatalogWarningVisible(Control panel) =>
        panel.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
            text.Text == I18nCore.Tr("存档展示策略不可用，已切换为应急展示：分组、标签和排序可能有所不同。可在「扩展」里恢复默认，或选用一个自带存档展示的扩展。"));

    private static bool Has(Control tree, string label) =>
        tree.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.Text == label);

    private static bool IsBadge(Control tree, string value) =>
        tree.GetLogicalDescendants().OfType<Border>().Any(border => border.Child is TextBlock text && text.Text == value);

    private static string[] TreeLabels(Control panel)
    {
        var row = panel.GetLogicalDescendants().OfType<Border>().FirstOrDefault(control => control.Name == "SaveWorldRow");
        if (row?.GetLogicalParent() is not StackPanel tree) return Array.Empty<string>();
        return tree.GetLogicalDescendants().OfType<TextBlock>().Select(x => x.Text ?? "").ToArray();
    }

    private static void AssertRowBefore(Control panel, string first, string second)
    {
        var labels = TreeLabels(panel);
        int before = Array.IndexOf(labels, first), after = Array.IndexOf(labels, second);
        Assert.True(before >= 0 && after > before, "expected world row ordering before " + second);
    }

    private static void AssertUnchanged(B01ReadFixture fixture) =>
        Assert.Equal(fixture.OriginalGameState.OrderBy(x => x.Key, StringComparer.Ordinal),
            fixture.GameState().OrderBy(x => x.Key, StringComparer.Ordinal));

    private static async Task Wait(Func<bool> ready, string description)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.ElapsedMilliseconds < 6000)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(12);
        }
        Assert.True(ready(), description);
    }
}
