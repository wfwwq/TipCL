using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Pages.Layout;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class ExtensionPageTests
{
    [Fact]
    public void LegacyLauncherBridgeCanOnlyReadActiveCapabilities()
    {
        using var packs = ExtensionPacks.UseForTests();
        var bridge = new PluginLauncherBackend(new RecordingApi());
        Assert.True(PluginHostApi.IsLauncherMethod("extension_capabilities"));
        Assert.Empty(Py.ListOr(bridge.Call("extension_capabilities", new PyDict())));
        Assert.False(bridge.Supports("extensions_install"));
        Assert.False(bridge.Supports("extensions_enable"));
    }

    [Fact]
    public void OfficialTabOpensOnCleanLaunchAndBlockedDevLinksReturnToIt() => TestApp.Run(() =>
    {
        using var packs = ExtensionPacks.UseForTests();
        using var offline = TestNetworkIsolation.Fake(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest));
        string previous = I18nCore.CurrentLang;
        I18nCore.CurrentLang = "zh_CN";
        var window = new Window { Width = 1060, Height = 740 };
        try
        {
            Assert.Equal("扩展", ShellTabs.Label("plugins"));
            var page = new PluginsPage();
            window.Content = page;
            window.Show();
            void AssertCards()
            {
                window.UpdateLayout();
                var labels = page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Contains("官方扩展", labels);
                foreach (var pack in ExtensionPacks.Store.Catalog) Assert.Contains(pack.Name, labels);
            }
            AssertCards();
            page.ShowTab("installed");
            page.ShowTab("dev");
            AssertCards();
        }
        finally
        {
            window.Close();
            I18nCore.CurrentLang = previous;
        }
    });

    [Fact]
    public void MarketplaceShowsPinnedListingsBeforeCommunityResultsAndKeepsSourcesSeparate() => TestApp.Run(() =>
    {
        using var context = new MarketplaceUiContext();
        using var packs = ExtensionPacks.UseForTests();
        using var offline = TestNetworkIsolation.Fake(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest));
        string previous = I18nCore.CurrentLang;
        object? indexes = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        string path = Path.GetTempFileName();
        I18nCore.CurrentLang = "zh_CN";
        var window = new Window { Width = 1060, Height = 740 };
        try
        {
            object Row(string id, string name) => new
            {
                id, name, version = "1.0.0", verified = true,
                download = new { url = "https://example.invalid/sample.zip", sha256 = new string('0', 64) }
            };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                schema = 1, plugins = new[] { Row("community.sample", "Community sample"), Row("tipcl.mcp", "False official") }
            }));
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { path });
            var page = new PluginsPage();
            page.ShowTab("market");
            window.Content = page;
            window.Show();
            List<string?> Labels()
            {
                window.UpdateLayout();
                return page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            }
            // Keep the bounded wait on the headless session's UI thread. An awaited
            // timer can strand its continuation when Dispatch resets the test dispatcher.
            void PumpUntil(Func<bool> ready)
            {
                var elapsed = Stopwatch.StartNew();
                while (!ready() && elapsed.Elapsed < TimeSpan.FromSeconds(5))
                {
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                Assert.True(ready(), "The marketplace did not update within the UI deadline.");
            }
            void Source(string name)
            {
                var button = page.GetVisualDescendants().OfType<Button>().Single(
                    b => b.Content is TextBlock text && text.Text == name && b is not Avalonia.Controls.Primitives.ToggleButton);
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
            var labels = Labels();
            Assert.Contains("官方来源", labels);
            foreach (var pack in ExtensionPacks.Store.Catalog) Assert.Contains(pack.Name, labels);

            PumpUntil(() => Labels().Contains("Community sample"));
            Assert.Contains("Community sample", Labels());
            Assert.DoesNotContain("False official", Labels());
            Source("第三方扩展");
            Assert.Contains("Community sample", Labels());
            Assert.DoesNotContain("官方来源", Labels());
            Source("官方扩展");
            Assert.DoesNotContain("Community sample", Labels());
            var search = page.GetVisualDescendants().OfType<TextBox>().Single();
            search.Text = ExtensionPacks.Mcp;
            PumpUntil(() => !Labels().Contains(ExtensionPacks.Store.Catalog.First(p => p.Id != ExtensionPacks.Mcp).Name));
            var matched = ExtensionPacks.Store.Catalog.Where(p => Labels().Contains(p.Name));
            Assert.Equal(ExtensionPacks.Mcp, Assert.Single(matched).Id);
        }
        finally
        {
            window.Close();
            I18nCore.CurrentLang = previous;
            if (indexes == null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
            else Config.CONFIG.Set(PluginMarket.SettingIndexes, indexes);
            File.Delete(path);
        }
    });

    // The headless session reuses its thread across dispatcher instances. Pin the
    // real async market read to the dispatcher this fixture pumps, then restore it.
    private sealed class MarketplaceUiContext : IDisposable
    {
        private readonly SynchronizationContext? _previous = SynchronizationContext.Current;

        public MarketplaceUiContext() => SynchronizationContext.SetSynchronizationContext(
            new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));

        public void Dispose() => SynchronizationContext.SetSynchronizationContext(_previous);
    }
}
