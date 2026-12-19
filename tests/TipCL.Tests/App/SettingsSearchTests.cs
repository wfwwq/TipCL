using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;
using Ui = TipCL.App.Ui.Ui;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class SettingsSearchTests
{
    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Until(Func<bool> ready)
    {
        var wait = Stopwatch.StartNew();
        while (!ready() && wait.Elapsed < TimeSpan.FromSeconds(6)) { Tick(); Thread.Sleep(10); }
        Assert.True(ready());
    }

    private static void KeyDown(Control source, Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
        source.RaiseEvent(e);
        Assert.True(e.Handled);
        Tick();
    }

    [Theory]
    [InlineData("zh_CN", 720)]
    [InlineData("en", 980)]
    public void SearchNavigatesRealControlsWithoutSavingOrIndexingValues(string language, int width) => TestApp.Run(() =>
    {
        using var packs = ExtensionScope.Use();
        int requests = 0;
        using var offline = TestNetworkIsolation.Fake(_ =>
        {
            Interlocked.Increment(ref requests);
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
        });
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        string original = Utils.ROOT, originalLanguage = I18nCore.CurrentLang;
        bool dark = Ui.IsDark;
        string accent = ThemeService.CurrentColor, background = ThemeService.CurrentBackground;
        string home = Directory.CreateTempSubdirectory("tipcl-search-").FullName;
        var window = new Window { Width = width, Height = 514 };
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("language", language);
            I18nCore.CurrentLang = language;
            var page = new SettingsPage();
            T Get<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var search = Get<TextBox>("_settingsSearch");
            var list = Get<ScrollViewer>("_searchResults");
            var results = Get<List<Button>>("_resultButtons");
            void Query(string value)
            {
                search.Focus();
                search.Text = value;
                Tick();
                window.UpdateLayout();
            }
            window.Content = page;
            window.Show();
            Until(() => page.IsEnabled && Get<bool>("_loaded"));
            Tick();
            var rail = page.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "SettingsNavigation");
            var normalBounds = rail.Bounds;
            Assert.Equal(page.Bounds.Height, normalBounds.Height, 1);
            Assert.True(search.TranslatePoint(default, page)!.Value.X >= normalBounds.Right);
            string? Snapshot() => File.Exists(Config.CONFIG_FILE) ? File.ReadAllText(Config.CONFIG_FILE) : null;
            var before = Snapshot();
            bool? proxyBefore = Get<CheckBox>("_proxy").IsChecked;
            double memoryBefore = Get<Slider>("_mem").Value;
            Get<TextBox>("_cfKey").Text = "opaque-unsubmitted-input";
            Assert.Equal(language == "en" ? "Search settings" : "搜索设置", AutomationProperties.GetName(search));
            Query("opaque-unsubmitted-input");
            Assert.Empty(results);
            Assert.True(list.IsVisible);
            Assert.Equal(normalBounds, rail.Bounds);
            Assert.True(list.TranslatePoint(default, page)!.Value.X >= normalBounds.Right);
            Assert.True(list.TranslatePoint(default, page)!.Value.Y >= search.TranslatePoint(default, page)!.Value.Y + search.Bounds.Height);
            Assert.Contains(list.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == I18nCore.Tr("Settings.Search.Empty"));
            KeyDown(search, Key.Escape);
            Assert.False(list.IsVisible);
            Assert.Empty(search.Text!);
            Assert.Null(page._views[2]);

            Query("MCP Server");
            Assert.Empty(results);
            var slots = page._views[0]!.GetVisualDescendants().OfType<TipCL.ExtensionUi.ServiceSlot>().ToArray();
            Assert.NotEmpty(slots);
            using (ExtensionScope.Use(typeof(McpSettings).Assembly))
            {
                foreach (var slot in slots) slot.Update();
                Tick();
                Assert.Single(results);
                Assert.Equal("MCP Server", search.Text);
            }
            foreach (var slot in slots) slot.Update();
            Tick();
            Assert.Empty(results);
            Assert.Equal("opaque-unsubmitted-input", Get<TextBox>("_cfKey").Text);
            Query("手机同步");
            Assert.Empty(results);
            Query("fallback model");
            Assert.Empty(results);
            Query("proxy");
            var match = Assert.Single(results);
            Assert.Contains(I18nCore.Tr("跟随系统代理"), AutomationProperties.GetName(match));
            Assert.True(match.Bounds.Width <= window.Bounds.Width);
            match.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Tick();
            Assert.Same(page._views[3], page._view.Content);
            Assert.True(Get<CheckBox>("_proxy").IsKeyboardFocusWithin);
            Assert.Equal(proxyBefore, Get<CheckBox>("_proxy").IsChecked);
            Assert.False(list.IsVisible);

            KeyDown(Get<CheckBox>("_proxy"), Key.F, KeyModifiers.Control);
            Assert.True(search.IsKeyboardFocusWithin);
            Query("下载");
            Assert.NotEmpty(results);
            KeyDown(search, Key.Down);
            Assert.True(results[0].IsKeyboardFocusWithin);
            KeyDown(results[0], Key.Escape);
            Assert.False(list.IsVisible);
            Query("  GAME   RAM ");
            Assert.NotEmpty(results);
            KeyDown(search, Key.Enter);
            Assert.Same(page._views[0], page._view.Content);
            var mem = Get<Slider>("_mem");
            Assert.True(mem.IsKeyboardFocusWithin);
            Assert.Equal(memoryBefore, mem.Value);
            Assert.Contains(mem.GetVisualAncestors().OfType<ScrollViewer>(), s => s.Offset.Y > 0);

            Query("默认 JVM 参数");
            KeyDown(search, Key.Enter);
            Assert.True(Get<TextBox>("_jvm").IsKeyboardFocusWithin);
            Query("dark mode");
            Assert.NotEmpty(results);
            Get<Button>("_clearSearch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(list.IsVisible);
            Assert.False(Get<DispatcherTimer?>("_saveTimer")?.IsEnabled == true);
            Assert.Equal("opaque-unsubmitted-input", Get<TextBox>("_cfKey").Text);
            Assert.Equal(before, Snapshot());

            Query("Java path");
            Assert.Null(page._views[2]);
            KeyDown(search, Key.Enter);
            var java = Assert.IsType<JavaView>(page._view.Content);
            // Drain the lazy tab's real load before restoring global test state.
            var javaList = (StackPanel)typeof(JavaView).GetField("_list", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(java)!;
            Until(() => javaList.Children.Count > 0);
            Assert.True(java.JavaPathEditor.IsKeyboardFocusWithin);
            Assert.Equal(before, Snapshot());
            Assert.Equal(0, requests);

            // Use the platform input path, including focus transitions, not a direct Click handler.
            void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPressQwerty(key, modifiers);
                window.KeyReleaseQwerty(key, modifiers);
                Tick();
            }
            Press(PhysicalKey.F, RawInputModifiers.Control);
            Assert.True(search.IsKeyboardFocusWithin);
            window.KeyTextInput("about");
            Tick();
            Assert.Equal(normalBounds, rail.Bounds);
            Press(PhysicalKey.ArrowDown);
            Assert.True(results[0].IsKeyboardFocusWithin);
            Press(PhysicalKey.Enter);
            var feedback = Assert.IsType<TipCL.App.Pages.Feedback.FeedbackView>(page._view.Content);
            Assert.False(list.IsVisible);
            Assert.Equal(normalBounds, rail.Bounds);
            var viewers = feedback.GetVisualDescendants().OfType<ScrollViewer>();
            var surface = Assert.Single(viewers, v => v.Viewport.Height > 200 && v.Extent.Height > v.Viewport.Height);
            // The first 18px are the resizable divider's hit area, not the content.
            var pos = surface.TranslatePoint(new Point(84, 84), window)!.Value;
            window.MouseMove(pos, RawInputModifiers.None);
            Tick();
            window.MouseWheel(pos, new Vector(0, -3), RawInputModifiers.None);
            Tick();
            Assert.True(surface.Offset.Y > 0);
            Assert.Equal(normalBounds, rail.Bounds);
        }
        finally
        {
            window.Close();
            Tick();
            Utils.SetRoot(original);
            Config.Reset();
            I18nCore.CurrentLang = originalLanguage;
            Ui.ApplyTheme(dark);
            ThemeService.Apply(accent, background);
            SynchronizationContext.SetSynchronizationContext(previous);
            Directory.Delete(home, true);
        }
    });

    [Fact]
    public void SettingsProviderSwitchInvalidatesOldClickAndQueuedFocusAndPreservesDraft() => TestApp.Run(() =>
    {
        using var packs = ExtensionScope.Use();
        int requests = 0;
        using var offline = TestNetworkIsolation.Fake(_ =>
        {
            Interlocked.Increment(ref requests);
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
        });
        string original = Utils.ROOT, language = I18nCore.CurrentLang;
        bool dark = Ui.IsDark;
        string accent = ThemeService.CurrentColor, background = ThemeService.CurrentBackground;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        var home = Directory.CreateTempSubdirectory("tipcl-search-switch-");
        var window = new Window { Width = 980, Height = 560 };
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            string profile = Path.Combine(home.FullName, "composition.json");
            var host = new CompositionHost(profile);
            using var scope = CompositionHost.UseForTests(host);
            using var services = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            const string otherProvider = "tipcl.instances.sorted";
            host.Select(BusinessServices.Instances, otherProvider);
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var search = Field<TextBox>("_settingsSearch");
            var rows = Field<List<Button>>("_resultButtons");
            var mem = Field<Slider>("_mem");
            var cfKey = Field<TextBox>("_cfKey");
            window.Content = page;
            window.Show();
            Until(() => page.IsEnabled && Field<bool>("_loaded"));
            Tick();
            string? Snapshot() => File.Exists(Config.CONFIG_FILE) ? File.ReadAllText(Config.CONFIG_FILE) : null;
            var before = Snapshot();
            double memoryBefore = mem.Value;
            cfKey.Text = "leave this draft alone";
            void Query(string text) { search.Focus(); search.Text = text; Tick(); }
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool stock = SettingsSearchPlan.Default.Available;
            Button? Recovery() => page.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(b => b.Name == "RestoreSettingsSearch");
            Assert.Equal(stock, search.IsEffectivelyVisible);
            Assert.False(Recovery()?.IsEffectivelyVisible ?? false);
            if (stock)
            {
                Query("xmx");
                Click(Assert.Single(rows));
                // The queued native focus operation must not run after a switch, even before UI refresh.
            }
            SettingsProviderTests.Install(plugins, host);
            Tick();
            Assert.False(mem.IsKeyboardFocusWithin);
            Assert.True(search.IsEffectivelyVisible);
            Assert.False(Recovery()?.IsEffectivelyVisible ?? false);
            Query("Java");
            Assert.DoesNotContain(rows, b => AutomationProperties.GetName(b)!.Contains("Java  ›"));
            Assert.Contains(rows, b => AutomationProperties.GetName(b) == "Java");
            Query("xmx");
            Assert.Empty(rows);
            page.Select(3);
            Query("hydrate");
            var hit = Assert.Single(rows);
            Assert.Contains(I18nCore.Tr("默认内存"), AutomationProperties.GetName(hit));
            KeyDown(search, Key.Enter);
            Assert.Same(page._views[0], page._view.Content);
            Assert.True(search.IsKeyboardFocusWithin);
            Assert.False(mem.IsKeyboardFocusWithin);
            page.Select(3);
            Query("hydrate");
            Click(Assert.Single(rows));
            Tick();
            Assert.Same(page._views[0], page._view.Content);
            Assert.False(mem.IsKeyboardFocusWithin);

            void FocusFirstResult()
            {
                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                Tick();
                Assert.True(Assert.Single(rows).IsKeyboardFocusWithin);
            }
            if (stock)
            {
                Query("hydrate");
                FocusFirstResult();
                host.Select(SettingsProviderTests.Cap, null);
                Tick();
                Assert.True(search.IsKeyboardFocusWithin, "Replacing a focused result must return focus to search.");
                Assert.Equal("hydrate", search.Text);
                Assert.Empty(rows);
                Assert.True(mem.Focus());
                host.Select(SettingsProviderTests.Cap, SettingsProviderTests.Owner);
                Tick();
                Assert.True(mem.IsKeyboardFocusWithin, "Reindexing must not steal focus from an editor.");
            }
            page.Select(3);
            Query("hydrate");
            FocusFirstResult();
            var stale = Assert.Single(rows);
            plugins.SetEnabled(SettingsProviderTests.Id, false);
            string unresolved = File.ReadAllText(profile);
            var permissions = File.ReadAllBytes(plugins.Dirs.StateFile);
            Click(stale);
            Tick();
            Assert.Same(page._views[3], page._view.Content);
            Assert.Equal("hydrate", search.Text);
            Assert.False(search.IsEffectivelyVisible);
            Assert.Empty(rows);
            Assert.Contains(SettingsProviderTests.Cap, host.Pending);
            Assert.Equal(unresolved, File.ReadAllText(profile));
            Assert.Equal(stock, Recovery()?.IsEffectivelyVisible ?? false);
            if (stock)
            {
                Assert.True(Recovery()!.IsKeyboardFocusWithin, "Revoking a focused result must hand focus to visible recovery.");
                Click(Recovery()!);
            }
            Tick();
            Assert.Equal(stock, search.IsEffectivelyVisible);
            Assert.False(Recovery()?.IsEffectivelyVisible ?? false);
            Assert.Equal("hydrate", search.Text);
            Assert.Empty(rows);
            Assert.Equal(otherProvider, host.Provider(BusinessServices.Instances));
            Assert.Equal(permissions, File.ReadAllBytes(plugins.Dirs.StateFile));
            Assert.False(plugins.StateStore.Get(SettingsProviderTests.Id).Enabled);
            Assert.False(plugins.Runtime.HostRunning);
            Assert.Equal(stock ? CompositionProfile.Parse(unresolved).With(SettingsProviderTests.Cap, null).Export()
                : unresolved, File.ReadAllText(profile));
            var reopened = new CompositionHost(profile);
            using var reopenedDefaults = new DefaultServiceBundle(reopened);
            Assert.Equal(otherProvider, reopened.Provider(BusinessServices.Instances));
            Assert.Equal(!stock, reopened.Pending.Contains(SettingsProviderTests.Cap));
            Assert.Equal(stock, SettingsSearchPlan.Current(reopened).Available);
            if (stock)
            {
                Query("默认内存");
                KeyDown(search, Key.Enter);
                Assert.True(mem.IsKeyboardFocusWithin);
            }
            page.Select(3);
            search.Text = "wallpaper";
            page.OpenWallpaperSettings();
            Tick();
            Assert.True(string.IsNullOrEmpty(search.Text));
            Assert.Same(page._views[0], page._view.Content);
            Assert.Equal(memoryBefore, mem.Value);
            Assert.Equal("leave this draft alone", cfKey.Text);
            Assert.Equal(before, Snapshot());
            Assert.Equal(0, requests);
        }
        finally
        {
            window.Close();
            Tick();
            Utils.SetRoot(original);
            Config.Reset();
            I18nCore.CurrentLang = language;
            Ui.ApplyTheme(dark);
            ThemeService.Apply(accent, background);
            SynchronizationContext.SetSynchronizationContext(previous);
            home.Delete(true);
        }
    });

    [Fact]
    public void SearchDismissAndFailedRestorePreserveSettingsAndRejectDetachedResults() => TestApp.Run(() =>
    {
        using var packs = ExtensionScope.Use();
        var previous = SynchronizationContext.Current;
        var original = Utils.ROOT;
        var oldFailure = PluginHooks.OnFailure;
        var oldNetwork = HttpHandlerHook.Wrap;
        var directory = Directory.CreateTempSubdirectory("tipcl-search-dismiss-");
        var window = new Window { Width = 980, Height = 560 };
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            HttpHandlerHook.Wrap = (_, _) => new SearchOffline();
            Net.ResetClients();
            Utils.SetRoot(directory.FullName);
            Config.Reset();
            const string synthetic = "-DTipclTestProperty=quiet-canary-value";
            Config.CONFIG.Set("default_jvm_args", synthetic);
            Config.CONFIG.Save();
            byte[] settings = File.ReadAllBytes(Config.CONFIG_FILE);
            string profile = Path.Combine(directory.FullName, "composition.json");
            var host = new CompositionHost(profile);
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(directory.FullName));
            plugins.Runtime.Locate = _ => throw new InvalidOperationException("A search plan cannot launch a runtime.");
            SettingsProviderTests.Install(plugins, host);
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var search = Field<TextBox>("_settingsSearch");
            var rows = Field<List<Button>>("_resultButtons");
            var list = Field<ScrollViewer>("_searchResults");
            var proxy = Field<CheckBox>("_proxy");
            var restore = Field<Button>("_restoreSearch");
            var jvm = Field<TextBox>("_jvm");
            void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Query(string text)
            {
                search.Focus();
                search.Text = text;
                Tick();
            }

            window.Content = page;
            window.Show();
            Until(() => page.IsEnabled && Field<bool>("_loaded"));
            Assert.Equal(synthetic, jvm.Text);
            Query(synthetic);
            Assert.Empty(rows);
            KeyDown(search, Key.Escape);
            Assert.Empty(search.Text!);
            Assert.False(list.IsVisible);

            page.Select(3);
            Query("hydrate");
            var old = Assert.Single(rows);
            KeyDown(search, Key.Down);
            Assert.True(old.IsKeyboardFocusWithin);
            KeyDown(old, Key.Escape);
            Assert.False(list.IsVisible);
            Assert.Same(page._views[3], page._view.Content);

            Query("hydrate");
            var detached = Assert.Single(rows);
            window.Content = null;
            window.UpdateLayout();
            Until(() => !page.IsLoaded);
            Click(detached);
            Assert.Same(page._views[3], page._view.Content);
            window.Content = page;
            window.UpdateLayout();
            Until(() => page.IsLoaded && search.IsEffectivelyVisible);
            Query("hydrate");
            Assert.NotSame(detached, Assert.Single(rows));
            Click(detached);
            Tick();
            Assert.Same(page._views[3], page._view.Content);
            Assert.False(proxy.IsKeyboardFocusWithin);

            var revoked = Assert.Single(rows);
            plugins.SetEnabled(SettingsProviderTests.Id, false);
            Click(revoked);
            Tick();
            Assert.Same(page._views[3], page._view.Content);
            Assert.False(list.IsVisible);
            Assert.Empty(rows);
            Assert.Contains(SettingsProviderTests.Cap, host.Pending);
            byte[] selectedProfile = File.ReadAllBytes(profile);
            byte[] permissions = File.ReadAllBytes(plugins.Dirs.StateFile);
            bool hasDefault = SettingsSearchPlan.Default.Available;
            Assert.Equal(hasDefault, restore.IsEffectivelyVisible);
            if (hasDefault)
            {
                using (new FileStream(profile + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Click(restore);
                    Tick();
                    Assert.True(restore.IsEffectivelyVisible);
                    Assert.False(search.IsEffectivelyVisible);
                    Assert.Equal(selectedProfile, File.ReadAllBytes(profile));
                }
                Click(restore);
                Tick();
                Assert.DoesNotContain(SettingsProviderTests.Cap, host.Pending);
                Assert.True(search.IsEffectivelyVisible);
                Assert.False(restore.IsEffectivelyVisible);
                Query(synthetic);
                Assert.Empty(rows);
                KeyDown(search, Key.Escape);
                Query("proxy");
                Click(Assert.Single(rows));
                Tick();
                Assert.True(proxy.IsKeyboardFocusWithin);
            }
            else
            {
                Assert.False(search.IsEffectivelyVisible);
                Assert.Equal(selectedProfile, File.ReadAllBytes(profile));
            }
            Assert.Equal(permissions, File.ReadAllBytes(plugins.Dirs.StateFile));
            Assert.Equal(synthetic, jvm.Text);
            Assert.Equal(settings, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.False(Field<DispatcherTimer?>("_saveTimer")?.IsEnabled == true);
            Assert.False(plugins.Runtime.HostRunning);
        }
        finally
        {
            window.Close();
            Tick();
            Utils.SetRoot(original);
            Config.Reset();
            PluginHooks.OnFailure = oldFailure;
            HttpHandlerHook.Wrap = oldNetwork;
            Net.ResetClients();
            SynchronizationContext.SetSynchronizationContext(previous);
            directory.Delete(true);
        }
    });

    private sealed class SearchOffline : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) { RequestMessage = request });
    }

    [Fact]
    public void LanguagePlanRebindsLivePreviewAndPersistsOnlyUserSelections() => TestApp.Run(() =>
    {
        using var packs = ExtensionScope.Use();
        int requests = 0;
        using var offline = TestNetworkIsolation.Fake(_ =>
        {
            Interlocked.Increment(ref requests);
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
        });
        string original = Utils.ROOT, language = I18nCore.CurrentLang;
        bool dark = Ui.IsDark;
        var previousFailureHook = PluginHooks.OnFailure;
        string accent = ThemeService.CurrentColor, background = ThemeService.CurrentBackground;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        var home = Directory.CreateTempSubdirectory("tipcl-language-switch-");
        var window = new Window { Width = 980, Height = 560 };
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("language", "en");
            Config.CONFIG.Save();
            I18nCore.CurrentLang = "en";
            var host = new CompositionHost(Path.Combine(home.FullName, "composition.json"));
            using var scope = CompositionHost.UseForTests(host);
            using var services = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var choices = Field<ComboBox>("_lang");
            var preview = Field<TextBlock>("_langPreview");
            var draft = Field<TextBox>("_cfKey");
            window.Content = page;
            window.Show();
            Until(() => page.IsEnabled && Field<bool>("_loaded"));
            bool stock = LanguagePlan.Current(host).Available;
            Assert.Equal(stock, choices.IsEnabled);
            if (stock)
            {
                Assert.Equal(1, choices.SelectedIndex);
                Assert.Equal("Preview: Settings · Launch Game · Download Tasks", preview.Text);
                Assert.DoesNotContain(I18nCore.Tr("（重启后全量生效）"), preview.Text);
            }
            var before = File.ReadAllBytes(Config.CONFIG_FILE);
            draft.Text = "unsubmitted";
            const string id = "rule-language";
            ReviewedPlan.Install(plugins, host, id, LanguagePlan.Capability, ReviewedPlan.Package(home.FullName, id));
            Until(() => preview.Text?.Contains("Instance library · Download · Mods · Settings") == true);
            Assert.Equal(0, choices.SelectedIndex);
            Assert.Equal("unsubmitted", draft.Text);
            Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
            draft.Text = "";
            choices.SelectedIndex = 1;
            Assert.True(Field<DispatcherTimer>("_saveTimer").IsEnabled);
            Until(() => preview.Text?.Contains("实例库 · 下载 · 模组 · 设置") == true);
            // The synchronous headless render pump does not advance dispatcher timers.
            // Flush the queued edit through the real page-departure path.
            page.ShellDetach();
            Until(() => Field<string>("_lang0") == "zh_CN" && !Field<bool>("_saving"));
            Assert.Equal("zh_CN", I18nCore.CurrentLanguage());
            Assert.Equal("zh_CN", Config.CONFIG.Get("language"));
            var saved = File.ReadAllBytes(Config.CONFIG_FILE);
            plugins.SetEnabled(id, false);
            Until(() => !choices.IsEnabled);
            Assert.DoesNotContain("实例库 · 下载 · 模组 · 设置", preview.Text);
            var unavailable = preview.Text;
            host.Select(LanguagePlan.Capability, null);
            Tick();
            if (stock)
            {
                Until(() => preview.Text?.Contains("设置 · 启动游戏 · 下载任务") == true);
                Assert.Equal(0, choices.SelectedIndex);
                Assert.StartsWith("After switching, the UI will read: ", preview.Text);
                Assert.EndsWith("(fully applies after restart)", preview.Text);
            }
            Assert.Equal("Block unavailable", unavailable);
            Assert.Equal(stock, choices.IsEnabled);
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal(0, requests);
        }
        finally
        {
            window.Close();
            Tick();
            Utils.SetRoot(original);
            Config.Reset();
            I18nCore.CurrentLang = language;
            PluginHooks.OnFailure = previousFailureHook;
            Ui.ApplyTheme(dark);
            ThemeService.Apply(accent, background);
            SynchronizationContext.SetSynchronizationContext(previous);
            home.Delete(true);
        }
    });

    [Fact]
    public void AppearanceRulesRefreshTheThemePickerAndRenderTheSelectedPalette() => TestApp.Run(() =>
    {
        using var packs = ExtensionScope.Use();
        using var offline = TestNetworkIsolation.Fake(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.BadRequest));
        string original = Utils.ROOT;
        bool dark = Ui.IsDark, animations = Motion.UserEnabled;
        string accent = ThemeService.CurrentColor, background = ThemeService.CurrentBackground;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        var home = Directory.CreateTempSubdirectory("tipcl-appearance-switch-");
        var window = new Window { Width = 980, Height = 560 };
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("ui_dark", false);
            Config.CONFIG.Set("ui_background", "retained");
            Config.CONFIG.Save();
            var dir = home.CreateSubdirectory("themes");
            File.WriteAllText(Path.Combine(dir.FullName, "A.json"), """{"name":"A","ui_dark":false}""");
            File.WriteAllText(Path.Combine(dir.FullName, "B.json"),
                """{"name":"B","ui_dark":true,"ui_bg_preset":"mist","theme_color":"#AE5938","ui_background":"ignored"}""");
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var services = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var choices = Field<ComboBox>("_themePack");
            var draft = Field<TextBox>("_cfKey");
            void ExpectListedThemes(params string[] expected)
            {
                // The page becomes enabled before its asynchronous theme list returns.
                // Wait for the plan to be rendered, not for the expected items to appear.
                var plan = AppearancePlan.Current(host);
                Until(() => ReferenceEquals(Field<AppearancePlan?>("_listedAppearance"), plan));
                Assert.Equal(expected, choices.Items.Cast<string>().ToArray());
            }
            window.Content = page;
            window.Show();
            Until(() => page.IsEnabled && Field<bool>("_loaded"));
            bool stock = AppearancePlan.Current(host).Available;
            var originalOrder = stock ? new[] { "A", "B" } : Array.Empty<string>();
            ExpectListedThemes(originalOrder);
            Assert.Equal(originalOrder.FirstOrDefault(), choices.SelectedItem);
            const string id = "rule-appearance";
            draft.Text = "unsubmitted";
            Motion.Enabled = true;
            ReviewedPlan.Install(plugins, host, id, AppearancePlan.Capability, ReviewedPlan.Package(home.FullName, id));
            ExpectListedThemes("B", "A");
            Assert.Equal(stock ? "A" : "B", choices.SelectedItem);
            Assert.False(Motion.Enabled);
            Assert.True(Motion.UserEnabled);
            Assert.Equal("unsubmitted", draft.Text);
            draft.Text = "";
            choices.SelectedItem = "B";
            var load = (Func<Task>)typeof(SettingsPage).GetMethod("ThemeOpAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(page, new object[] { "load_theme" })!;
            var task = load();
            Until(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
            Assert.Equal("#AE5938", ThemeService.CurrentColor);
            Assert.Equal("mist", ThemeService.CurrentBackground);
            Assert.Equal("retained", Config.CONFIG.Get("ui_background"));
            foreach (bool night in new[] { true, false })
            {
                ThemeService.Apply(ThemeService.CurrentColor, "mist", night);
                Assert.Equal(Avalonia.Media.Color.Parse(night ? "#191B30" : "#E8EAF7"),
                    Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(Ui.Res("B.Canvas")).Color);
            }
            var saved = File.ReadAllBytes(Config.CONFIG_FILE);
            plugins.SetEnabled(id, false);
            ExpectListedThemes();
            Assert.Null(choices.SelectedItem);
            host.Select(AppearancePlan.Capability, null);
            ExpectListedThemes(originalOrder);
            Assert.Equal(originalOrder.FirstOrDefault(), choices.SelectedItem);
            Assert.Equal(stock, Motion.Enabled);
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
        }
        finally
        {
            window.Close();
            Tick();
            Utils.SetRoot(original);
            Config.Reset();
            Motion.Enabled = animations;
            Ui.ApplyTheme(dark);
            ThemeService.Apply(accent, background);
            SynchronizationContext.SetSynchronizationContext(previous);
            home.Delete(true);
        }
    });
}
