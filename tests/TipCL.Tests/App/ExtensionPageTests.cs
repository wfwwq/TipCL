using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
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

    // Keep the bounded wait on the headless session's UI thread. An awaited
    // timer can strand its continuation when Dispatch resets the test dispatcher.
    private static void PumpUntil(Func<bool> ready)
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

    [Fact]
    public void MarketplaceDoesNotOfferPackageUpdatesForLinkedOrOtherClientInstalls() => TestApp.Run(() =>
    {
        using var context = new MarketplaceUiContext();
        using var packs = ExtensionPacks.UseForTests();
        using var offline = TestNetworkIsolation.Fake(_ => throw new InvalidOperationException("Unexpected network request"));
        var home = Directory.CreateTempSubdirectory("tipcl-market-source-");
        var dirs = new PluginDirs(home.FullName);
        var state = new PluginStateStore(dirs.StateFile);
        var window = new Window { Width = 1060, Height = 740 };
        object? old = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        try
        {
            string[] sources = { "dev", "wpf-view", "market" };
            foreach (string source in sources)
                state.Update("sample-" + source, rec => { rec.Version = "1.0.0"; rec.Source = source; rec.Enabled = false; });
            string path = Path.Combine(home.FullName, "catalog.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new { schema = 1, plugins = sources.Select(source => new
            {
                id = "sample-" + source, name = source, version = "2.0.0", runtime = "node",
                download = new { url = "https://example.invalid/sample.zip", sha256 = new string('0', 64) }
            }) }));
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { path });
            var page = new PluginsPage(dirs, state, ExtensionPacks.Store);
            window.Content = page;
            window.Show();
            var loaded = page.ReloadAllAsync();
            PumpUntil(() => loaded.IsCompleted);
            loaded.GetAwaiter().GetResult();
            window.UpdateLayout();
            Button Card(string source) => Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Tag, "sample-" + source));
            foreach (string source in sources)
            {
                var labels = Card(source).GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text).ToArray();
                Assert.Contains(I18nCore.Tr(source == "market" ? "有更新" : "已安装"), labels);
                if (source != "market") Assert.DoesNotContain(I18nCore.Tr("有更新"), labels);
            }
            Card("dev").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Assert.Contains(page.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == I18nCore.Tr("已安装") && !button.IsEnabled);
        }
        finally
        {
            window.Close();
            if (old == null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
            else Config.CONFIG.Set(PluginMarket.SettingIndexes, old);
            home.Delete(true);
        }
    });

    [Fact]
    public void DeveloperLogPickerSeparatesTheHostFromAnExtensionNamedHost() => TestApp.Run(() =>
    {
        using var context = new MarketplaceUiContext();
        using var packs = ExtensionScope.Use(typeof(TipCL.Core.Launcher.Ai.ModDevOps).Assembly);
        var profile = Directory.CreateTempSubdirectory("tipcl-dev-log-");
        var dirs = new PluginDirs(profile.FullName);
        using var host = new PluginHost(dirs);
        var window = new Window { Width = 1060, Height = 740 };
        object? previous = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        try
        {
            var index = Path.Combine(profile.FullName, "market.json");
            File.WriteAllText(index, """{"schema":1,"plugins":[]}""");
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { index });
            host.StateStore.Update("host", r => r.Enabled = false);
            host.AppendLog("host", "EXTENSION MARKER");
            Directory.CreateDirectory(dirs.LogsRoot);
            File.WriteAllLines(host.HostLogFile, Enumerable.Range(0, 405).Select(i => $"host-row-{i}"));
            host.AppendHostLog("HOST MARKER");

            var page = new PluginsPage(dirs, host.StateStore, ExtensionPacks.Store);
            window.Content = page;
            page.ShowTab("dev");
            window.Show();
            var ready = page.ReloadAllAsync();
            PumpUntil(() => ready.IsCompleted);
            ready.GetAwaiter().GetResult();
            window.UpdateLayout();
            var picker = Assert.Single(page.GetVisualDescendants().OfType<ComboBox>());
            var log = Assert.Single(page.GetVisualDescendants().OfType<TextBox>());
            Assert.Equal(2, picker.Items.Count);
            Assert.Contains("EXTENSION MARKER", log.Text);
            picker.SelectedIndex = 1;
            PumpUntil(() => log.Text?.Contains("HOST MARKER") == true);
            var lines = log.Text!.Split('\n');
            Assert.Equal(400, lines.Length);
            Assert.Equal("host-row-6", lines[0]);
            Assert.DoesNotContain("EXTENSION MARKER", log.Text);
        }
        finally
        {
            window.Close();
            if (previous == null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
            else Config.CONFIG.Set(PluginMarket.SettingIndexes, previous);
            profile.Delete(true);
        }
    });

    [Fact]
    public void FailedMarketIndexShowsOnlyOrdinalAndOrigin()
    {
        string url = "https://example:password@mirror.invalid:8443/private/key?token=secret#part";
        var indexes = new[] { "https://mirror.invalid:8443/other", url, "/private/index.json" };
        Assert.Equal("#2 mirror.invalid:8443", PluginsPage.FailedSource(url, indexes));
        Assert.Equal("#3 " + I18nCore.Tr("本地索引"), PluginsPage.FailedSource(indexes[2], indexes));
    }

    [Fact]
    public void LateMarketRefreshCannotRepaintAnOlderSource() => TestApp.Run(() =>
    {
        using var context = new MarketplaceUiContext();
        using var packs = ExtensionPacks.UseForTests();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        object? previous = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        void Source(string host) => Config.CONFIG.Set(PluginMarket.SettingIndexes,
            new List<object> { "https://" + host + ".example.invalid/index.json" });
        using var transport = TestNetworkIsolation.Fake(request =>
        {
            string name = request.RequestUri!.Host.Split('.')[0];
            if (name == "older")
            {
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            }
            string json = System.Text.Json.JsonSerializer.Serialize(new { schema = 1, plugins = new[] {
                new { id = name, name = name, version = "1.0.0", download = new { url = "https://package.example.invalid/p.zip", sha256 = new string('a', 64) } } } });
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new System.Net.Http.StringContent(json) };
        });
        var window = new Window { Width = 1060, Height = 740 };
        Task? older = null;
        try
        {
            Source("initial");
            var page = new PluginsPage();
            window.Content = page;
            window.Show();
            bool Visible(string text) => page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text);
            PumpUntil(() => Visible("initial"));
            Source("older");
            older = page.ReloadAllAsync();
            PumpUntil(() => started.IsSet);
            Source("newer");
            var newer = page.ReloadAllAsync();
            PumpUntil(() => newer.IsCompleted);
            newer.GetAwaiter().GetResult();
            Assert.True(Visible("newer"), "Newer source should appear before the older request finishes.");
            release.Set();
            PumpUntil(() => older.IsCompleted);
            older.GetAwaiter().GetResult();
            Assert.True(Visible("newer"), "Finishing the old request repainted the newer catalog.");
            Assert.False(Visible("older"));
        }
        finally
        {
            release.Set();
            if (older != null) PumpUntil(() => older.IsCompleted);
            window.Close();
            if (previous == null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
            else Config.CONFIG.Set(PluginMarket.SettingIndexes, previous);
        }
    });

    [Fact]
    public void EnabledLayoutOpensTheEditorFromBlankPageSpace() => TestApp.RunWithLayout(() =>
    {
        using var profile = new LayoutStoreDir("right-click");
        using var offline = TestNetworkIsolation.Fake(_ =>
            new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest));
        LayoutShellHooks.Detach();
        var window = new TipCL.App.Shell.MainWindow();
        ContextMenu? menu = null;
        using var opened = MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((m, _) => menu = m);
        try
        {
            window.Show();
            var host = window.PageHostControl!;
            var blocks = new BlockHost("launch", new[]
            {
                new BlockSpec { Id = "hero", Content = new TextBlock { Text = "Launch" } },
                new BlockSpec { Id = "more", Content = new TextBlock { Text = "More" } }
            });
            host.Content = blocks;
            window.UpdateLayout();
            Assert.True(blocks.OffersLayoutMenu);
            var point = host.TranslatePoint(new Point(8, host.Bounds.Height - 20), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            PumpUntil(() => menu?.IsOpen == true);
            var edit = Assert.Single(menu!.Items.OfType<MenuItem>(),
                item => (string?)item.Header == I18nCore.Tr("自定义布局..."));
            edit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.True(blocks.Editor.IsEditing);
        }
        finally
        {
            menu?.Close();
            window.Close();
            LayoutShellHooks.Detach();
        }
    });

    [Fact]
    public void OfflineCatalogSurvivesBlockedDevLinksAndLegacyPackRoutes() => TestApp.Run(() =>
    {
        using var context = new MarketplaceUiContext();
        using var packs = ExtensionPacks.UseForTests();
        using var offline = TestNetworkIsolation.Fake(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest));
        object? indexes = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        string path = Path.GetTempFileName();
        string previous = I18nCore.CurrentLang;
        I18nCore.CurrentLang = "zh_CN";
        var window = new Window { Width = 1060, Height = 740 };
        try
        {
            // A bad local index exercises the real error path without a live mirror.
            File.WriteAllText(path, """{"schema":0}""");
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { path });
            Assert.Equal("扩展", ShellTabs.Label("plugins"));
            var page = new PluginsPage();
            window.Content = page;
            window.Show();
            void AssertCards()
            {
                window.UpdateLayout();
                var labels = page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.DoesNotContain("官方扩展", labels);
                Assert.Equal(ExtensionPacks.Store.Catalog.Count, labels.Count(t => t == "官方"));
                foreach (var pack in ExtensionPacks.Store.Catalog) Assert.Contains(pack.Name, labels);
            }
            AssertCards();
            // Finish the background lookup on this dispatcher's lifetime. Closing
            // before completion leaves UI work racing the next headless session.
            PumpUntil(() =>
            {
                window.UpdateLayout();
                return page.GetVisualDescendants().OfType<TextBlock>()
                    .Any(t => t.Text == "1 个市场地址读取失败 · #1 本地索引");
            });
            AssertCards();
            page.ShowTab("installed");
            page.ShowTab("dev");
            AssertCards();
            page.ShowTab("packs");
            AssertCards();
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

    [Fact]
    public void MarketplaceMixesSourcesAndOpensAccessibleDetailsWithoutDownloading() => TestApp.Run(() =>
    {
        using var context = new MarketplaceUiContext();
        using var packs = ExtensionPacks.UseForTests();
        int requests = 0;
        using var offline = TestNetworkIsolation.Fake(_ =>
        {
            Interlocked.Increment(ref requests);
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
        });
        string previous = I18nCore.CurrentLang;
        object? indexes = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        object? allowUnverified = Config.CONFIG.Get(PluginMarket.SettingAllowUnverified);
        string path = Path.GetTempFileName();
        I18nCore.CurrentLang = "zh_CN";
        var window = new Window { Width = 1060, Height = 740 };
        try
        {
            object Row(string id, string name) => new
            {
                id, name, version = "1.0.0", verified = id != "community.blocked", official = true, publisher = "wfwwq/TipCL",
                tags = new[] { "官方", "官方扩展", "Official", "Utility" },
                author = id == "community.sample" ? "Sample author" : "Other", summary = "Sample summary", description = "Sample description",
                longDescription = "<b>Plain text</b>", changelog = id == "community.sample" ? "Local change notes" : "",
                engines = new { tipcl = id == "community.future" ? ">=9.0.0" : ">=1.0.0" }, runtime = "node",
                screenshots = new[] { "https://example.invalid/image.png", "file:///ignore.png" },
                homepage = "file:///not-a-website", permissions = new[] { "ui" },
                download = new { url = "https://example.invalid/sample.zip", sha256 = new string('0', 64) }
            };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                schema = 1, name = "wfwwq/TipCL",
                plugins = new[]
                {
                    Row("community.sample", "Community sample"),
                    Row("community.blocked", "MCP Utility"),
                    Row("community.future", "Future utility"),
                    Row("tipcl.mcp", "False official")
                }
            }));
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { path });
            Config.CONFIG.Set(PluginMarket.SettingAllowUnverified, false);
            var page = new PluginsPage();
            page.ShowTab("market");
            window.Content = page;
            window.Show();
            List<string?> Labels()
            {
                window.UpdateLayout();
                return page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            }
            Button Card(string id) => page.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == id);
            Button Action(string text) => page.GetVisualDescendants().OfType<Button>().Single(
                b => AutomationProperties.GetName(b) == text);
            void Click(string text) => Action(text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void ClickAt(Button button)
            {
                window.UpdateLayout();
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            void Press(PhysicalKey key)
            {
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }
            var catalog = ExtensionPacks.Store.Catalog;
            foreach (var pack in catalog) Assert.Contains(pack.Name, Labels());
            PumpUntil(() => Labels().Contains("Community sample"));
            var labels = Labels();
            Assert.DoesNotContain("False official", labels);
            Assert.DoesNotContain("官方扩展", labels);
            Assert.DoesNotContain("第三方扩展", labels);
            Assert.DoesNotContain("详情", labels);
            Assert.Contains("安装", labels);
            Assert.Contains("不兼容", labels);
            Assert.DoesNotContain("未安装", labels);
            Assert.Equal(catalog.Count, labels.Count(t => t == "官方"));
            var sample = Card("community.sample");
            Assert.DoesNotContain(Card("community.blocked").GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "官方");
            Assert.DoesNotContain(sample.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "官方");
            var cards = catalog.Select(p => Card(p.Id)).Append(sample).ToList();
            var grid = Assert.IsType<UniformGrid>(sample.Parent!.Parent);
            Assert.All(cards, card => Assert.Same(grid, card.Parent!.Parent));
            Assert.Single(((Grid)Card("community.future").Parent!).Children.OfType<Button>());
            var install = Action("安装 · Community sample");
            Assert.Same(sample.Parent, install.Parent);
            Assert.Empty(sample.GetVisualDescendants().OfType<Button>());
            void AssertMixedNameOrder()
            {
                var names = grid.Children.OfType<Grid>().Select(g =>
                    AutomationProperties.GetName(g.Children.OfType<Button>().First())).ToList();
                Assert.Equal(grid.Children.Count, names.Count);
                Assert.Equal(names.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase), names);
            }
            AssertMixedNameOrder();

            var search = page.GetVisualDescendants().OfType<TextBox>().Single();
            PumpUntil(() => { window.UpdateLayout(); return grid.Columns == 3; });
            Assert.All(cards, b => Assert.InRange(b.Bounds.Width, 270, 370));
            var compatible = page.GetVisualDescendants().OfType<CheckBox>().Single();
            Assert.Contains("Future utility", Labels());
            compatible.IsChecked = true;
            Assert.DoesNotContain("Future utility", Labels());
            Assert.Contains("Utility  2", Labels());
            Click("Utility  2");
            Assert.DoesNotContain("官方", Labels());
            Assert.Contains("Community sample", Labels());
            Click("全部  " + (catalog.Count + 2));
            compatible.IsChecked = false;
            var order = page.GetVisualDescendants().OfType<ComboBox>().Single();
            order.SelectedIndex = 1;
            search.Text = "Utility";
            PumpUntil(() => Labels().Contains("Community sample") && !Labels().Contains("官方"));
            Assert.Contains("Future utility", Labels());
            window.Width = 780;
            PumpUntil(() => { window.UpdateLayout(); return grid.Columns == 2; });
            window.Width = 460;
            PumpUntil(() => { window.UpdateLayout(); return grid.Columns == 1; });
            search.Text = "Sample author";
            PumpUntil(() => grid.Children.Count == 1 && Labels().Contains("Community sample"));
            sample = Card("community.sample");
            Assert.InRange(sample.Bounds.Width, 140, window.Width);
            // A real pointer click on the footer must not bubble to the details
            // action or fetch anything until the user chooses to proceed.
            install = Action("安装 · Community sample");
            Assert.True(sample.Focus());
            Press(PhysicalKey.Tab);
            Assert.True(install.IsFocused);
            ClickAt(install);
            PumpUntil(() => window.OwnedWindows.Any());
            var download = Assert.Single(window.OwnedWindows);
            Assert.Equal("安装第三方扩展？", download.Title);
            Assert.DoesNotContain("返回", Labels());
            Assert.Equal(0, requests);
            download.Close();
            PumpUntil(() => !window.OwnedWindows.Any() && install.IsEnabled);
            Assert.Equal("Sample author", search.Text);
            Assert.Equal(1, order.SelectedIndex);
            Assert.Equal(0, requests);

            ClickAt(sample);
            PumpUntil(() => Labels().Contains("返回"));
            labels = Labels();
            var back = Action("返回");
            var header = Assert.IsType<Grid>(back.Parent);
            Assert.Equal(0, Grid.GetColumn(back));
            Assert.Equal(1, Grid.GetColumn(header.Children[1]));
            Assert.Equal(0, Grid.GetRow(header));
            Assert.Contains("Sample summary", labels);
            Assert.Contains("Sample description", labels);
            Assert.Contains("<b>Plain text</b>", labels);
            Assert.Contains(labels, t => t?.Contains("Sample author") == true);
            Assert.Contains(labels, t => t?.Contains("本地索引") == true);
            Assert.Contains(labels, t => t?.Contains(">=1.0.0") == true);
            Assert.Contains("需要的权限", labels);
            Assert.DoesNotContain("system", labels);
            Assert.True(Action("安装").IsEnabled);
            Assert.DoesNotContain("官方", labels);
            Assert.DoesNotContain(labels, t => t?.Contains("扩展主页") == true);
            Assert.Single(labels, t => t?.StartsWith("截图 ") == true);
            Click("需要的权限");
            Assert.Contains("system", Labels());
            Click("更新日志");
            Assert.Contains("Local change notes", Labels());
            Click("介绍");
            Assert.Contains("Sample description", Labels());
            Click("返回");
            PumpUntil(() => Labels().Contains("Community sample") && !Labels().Contains("返回"));
            Assert.Equal("Sample author", search.Text);
            Assert.Equal(1, order.SelectedIndex);

            // A detail click cannot opt the user into unreviewed packages.
            search.Text = "community.blocked";
            PumpUntil(() => Labels().Contains("MCP Utility") && !Labels().Contains("Community sample"));
            var unreviewed = Action("安装 · MCP Utility");
            Assert.True(unreviewed.Focus());
            Press(PhysicalKey.Enter);
            PumpUntil(() => window.OwnedWindows.Any());
            var denied = Assert.Single(window.OwnedWindows);
            Assert.Equal("未审核的扩展", denied.Title);
            Assert.DoesNotContain("返回", Labels());
            denied.Close();
            PumpUntil(() => !window.OwnedWindows.Any() && unreviewed.IsEnabled);
            Assert.False(PluginMarket.AllowUnverified());
            Assert.True(Card("community.blocked").Focus());
            Press(PhysicalKey.Space);
            PumpUntil(() => Labels().Contains("返回"));
            Assert.DoesNotContain("更新日志", Labels());
            Click("安装");
            PumpUntil(() => window.OwnedWindows.Any());
            var notice = Assert.Single(window.OwnedWindows);
            Assert.Equal("未审核的扩展", notice.Title);
            notice.Close();
            PumpUntil(() => !window.OwnedWindows.Any() && Action("安装").IsEnabled);
            Assert.False(PluginMarket.AllowUnverified());
            Click("返回");

            search.Text = ExtensionPacks.Mcp;
            PumpUntil(() => Labels().Contains("官方") && !Labels().Contains("Community sample"));
            var matched = catalog.Where(p => Labels().Contains(p.Name));
            var mcp = Assert.Single(matched);
            Assert.Equal(ExtensionPacks.Mcp, mcp.Id);
            if (!ExtensionPacks.Market.Available)
            {
                Assert.Contains("未就绪", Labels());
                Assert.Single(((Grid)Card(mcp.Id).Parent!).Children.OfType<Button>());
            }
            else if (mcp.Compatible && !ExtensionPacks.Store.Status(mcp.Id).Installed)
            {
                Assert.True(Action("安装 · " + mcp.Name).IsEnabled);
            }
            Assert.True(Card(mcp.Id).Focus());
            Press(PhysicalKey.Enter);
            PumpUntil(() => Labels().Contains("返回"));
            Assert.Contains("官方", Labels());
            Assert.Contains(mcp.Description, Labels());
            Assert.Contains(Labels(), t => t?.Contains(ExtensionPacks.Market.Publisher) == true);
            Assert.Contains(Labels(), t => t?.Contains(mcp.Engine) == true);
            if (!ExtensionPacks.Market.Available) Assert.False(Action("安装").IsEnabled);
            Click("包信息");
            Assert.Contains(Labels(), t => t?.Contains(mcp.FileName) == true);
            Assert.DoesNotContain("需要的权限", Labels());
            Assert.DoesNotContain("更新日志", Labels());
            Press(PhysicalKey.Escape);
            PumpUntil(() => !Labels().Contains("返回") && Card(mcp.Id).IsFocused);
            Assert.Equal(ExtensionPacks.Mcp, search.Text);
            search.Text = "no-such-market-item";
            PumpUntil(() => Labels().Contains("没有找到匹配的扩展"));
            search.Text = "";
            PumpUntil(() => Labels().Count(t => t == "官方") == catalog.Count);
            Assert.Equal(0, requests);
            I18nCore.CurrentLang = "en";
            page.ShowTab("market");
            AssertMixedNameOrder();
            Assert.True(Action("Install · Community sample").IsEnabled);
            Assert.Equal(catalog.Count, Labels().Count(t => t == "Official"));
            Assert.DoesNotContain("官方", Labels());
        }
        finally
        {
            window.Close();
            I18nCore.CurrentLang = previous;
            if (indexes == null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
            else Config.CONFIG.Set(PluginMarket.SettingIndexes, indexes);
            if (allowUnverified == null) Config.CONFIG.data.Remove(PluginMarket.SettingAllowUnverified);
            else Config.CONFIG.Set(PluginMarket.SettingAllowUnverified, allowUnverified);
            File.Delete(path);
        }
    });

    [Fact]
    public void InstalledProjectionUsesTheHostStoreNotNamesOrPermissions()
    {
        var records = PluginsPage.LegacyRows(new[]
        {
            new PluginInfo { Id = ExtensionPacks.Mcp, Name = "Duplicate", Source = "dev" },
            new PluginInfo { Id = ExtensionPacks.Mcp.ToUpperInvariant(), Source = "market" },
            new PluginInfo { Id = "../not-an-id" },
            new PluginInfo { Id = "example.local", Name = "MCP", Source = "system", Permissions = new() { "system" } },
            new PluginInfo { Id = "example.local", Source = "market" }
        });
        Assert.Equal("example.local", Assert.Single(records).Id);

        var state = new ExtensionPackStatus { Manifest = ExtensionPacks.Store.Catalog.First(), HasSavedData = true };
        Assert.False(PluginsPage.ShowInstalledPack(state));
        state.Installed = true;
        state.InstalledVersion = "0.9.0";
        Assert.True(PluginsPage.ShowInstalledPack(state));
        Assert.Equal(I18nCore.Tr("已禁用"), PluginsPage.PackState(state));
        state.Enabled = true;
        Assert.True(state.RestartRequired);
        Assert.Equal(I18nCore.Tr("已启用"), PluginsPage.PackState(state));
        state.Active = true;
        Assert.False(state.RestartRequired);
        state.Enabled = false;
        Assert.True(state.RestartRequired);
        state.Active = false;
        state.Problem = "mismatch";
        Assert.Equal(I18nCore.Tr("需要修复"), PluginsPage.PackState(state));
        state.UpgradeAvailable = true;
        Assert.Equal(I18nCore.Tr("有更新"), PluginsPage.PackState(state));
        state.Installed = false;
        state.Active = true;
        Assert.True(PluginsPage.ShowInstalledPack(state));
        Assert.Equal(I18nCore.Tr("已移除，重启后生效"), PluginsPage.PackState(state));
        state.Active = false;
        Assert.False(PluginsPage.ShowInstalledPack(state));
    }

    [Fact]
    public void InstalledPageHandlesEmptyAndInvalidOfflinePacksWithoutTrustingTheirNames() => TestApp.Run(() =>
    {
        using var context = new MarketplaceUiContext();
        using var packs = ExtensionPacks.UseForTests();
        int requests = 0;
        using var offline = TestNetworkIsolation.Fake(_ =>
        {
            Interlocked.Increment(ref requests);
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
        });
        string previous = I18nCore.CurrentLang;
        object? indexes = Config.CONFIG.Get(PluginMarket.SettingIndexes);
        string index = Path.GetTempFileName();
        I18nCore.CurrentLang = "zh_CN";
        var window = new Window { Width = 460, Height = 720 };
        // Other launcher tests may already have real legacy records in the process
        // profile. Never write our malformed fixture into that profile, even briefly.
        var profile = Directory.CreateTempSubdirectory("tipcl-inventory-");
        var dirs = new PluginDirs(profile.FullName);
        var legacy = new PluginStateStore(dirs.StateFile);
        var store = new ExtensionPackStore(dirs, ExtensionPacks.Store.Catalog);
        string archive = Path.Combine(store.DirectoryPath, ExtensionPacks.Mcp + ".tipclx");
        try
        {
            File.WriteAllText(index, """{"schema":0}""");
            Config.CONFIG.Set(PluginMarket.SettingIndexes, new List<object> { index });
            var page = new PluginsPage(dirs, legacy, store);
            window.Content = page;
            window.Show();
            List<string?> Labels()
            {
                window.UpdateLayout();
                return page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            }
            PumpUntil(() => Labels().Contains("1 个市场地址读取失败 · #1 本地索引"));
            page.ShowTab("installed");
            PumpUntil(() => Labels().Contains("还没有安装扩展"));
            Assert.DoesNotContain("官方", Labels());
            Directory.CreateDirectory(store.DirectoryPath);
            using (var stream = new FileStream(archive, FileMode.CreateNew, FileAccess.Write))
            {
                stream.WriteByte(0);
            }
            page.ShowTab("installed");
            PumpUntil(() => Labels().Contains("需要修复"));
            Assert.Single(Labels(), t => t == ExtensionPacks.Mcp);
            Assert.DoesNotContain("官方", Labels());
            Assert.DoesNotContain("启用", Labels());
            Assert.DoesNotContain("重载", Labels());
            var query = Assert.Single(page.GetVisualDescendants().OfType<TextBox>());
            query.Text = "no-such-extension";
            PumpUntil(() => Labels().Contains("没有匹配的已安装扩展"));
            query.Text = ExtensionPacks.Mcp;
            PumpUntil(() => Labels().Contains("需要修复"));
            File.Delete(archive);
            query.Text = "";
            page.ShowTab("installed");
            PumpUntil(() => Labels().Contains("还没有安装扩展"));

            legacy.Update("missing-legacy", rec => rec.Enabled = false);
            page.ShowTab("installed");
            PumpUntil(() => Labels().Contains("missing-legacy"));
            Assert.DoesNotContain("还没有安装扩展", Labels());
            Assert.DoesNotContain("官方", Labels());
            Assert.True(legacy.Remove("missing-legacy"));
            page.ShowTab("installed");
            PumpUntil(() => Labels().Contains("还没有安装扩展"));
            Assert.Equal(0, requests);
        }
        finally
        {
            window.Close();
            I18nCore.CurrentLang = previous;
            if (indexes == null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
            else Config.CONFIG.Set(PluginMarket.SettingIndexes, indexes);
            profile.Delete(recursive: true);
            File.Delete(index);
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
