using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Launch;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class SimpleLayoutUiTests
{
    private static T Field<T>(object page, string name) where T : class =>
        (T)page.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static T? Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().SingleOrDefault(c => c.Name == name);

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void LiveSwitchReflowsEverySectionAndRestoresFullWithoutReopeningViews() => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        string original = Utils.ROOT;
        var home = Directory.CreateTempSubdirectory("tipcl-simple-").FullName;
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
        bool motion = Motion.Enabled;
        var owner = Dlg.Owner;
        var theme = (TipCL.App.Ui.Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground);
        MainWindow? window = null;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Config.CONFIG.Set("ui_nav_style", "compact");
            var prefs = UiPrefs.Load();
            prefs.SetHomeCards(new() { "-news", "notes" });
            prefs.Save();
            Motion.Enabled = false;

            using var without = ExtensionScope.Use();
            window = new MainWindow { Width = 1080, Height = 670 };
            window.Show();
            Tick();
            Button? Mode() => Named<Button>(window, "SwitchSimpleLayout");
            Assert.Null(Mode()); // legacy navigation must never activate the pack
            var launch = Assert.IsType<LaunchPage>(window.CurrentPage);
            var hero = Assert.IsType<StackPanel>(launch.Hero);
            var normal = hero.Children.ToArray();
            Assert.Null(Named<Button>(window, "AdjustHomeCards"));
            Assert.True(Assert.IsType<Grid>(launch.Content).Focusable);

            using var withPack = ExtensionScope.Use(typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly);
            SimpleLayoutHost.Refresh(window);
            Tick();
            var switcher = Mode()!;
            Assert.True(switcher.Focusable && switcher.IsEffectivelyVisible);
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(switcher)));
            void Toggle()
            {
                var page = window.CurrentPage;
                var label = switcher.Content;
                switcher.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Tick();
                Assert.Same(page, window.CurrentPage);
                Assert.Same(switcher, Mode());
                Assert.NotEqual(label, switcher.Content);
            }
            PageBase Go(string route)
            {
                window.Navigate(route, true);
                Tick();
                Assert.Equal(route, window.CurrentPageId);
                return window.CurrentPage!;
            }
            void Press(Control control, PhysicalKey key = PhysicalKey.Space)
            {
                Assert.True(control.IsEffectivelyVisible && control.Focus());
                window.KeyPressQwerty(key, RawInputModifiers.None);
                window.KeyReleaseQwerty(key, RawInputModifiers.None);
                Tick();
            }
            void CheckDisclosure(Control page, string name, Control detail)
            {
                var button = Named<Button>(page, name)!;
                Assert.False(detail.IsEffectivelyVisible);
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Press(button);
                Assert.True(detail.IsEffectivelyVisible);
                Press(button);
                Assert.False(detail.IsEffectivelyVisible);
            }
            var tabs = Named<StackPanel>(window, "TabPanel")!;
            var title = window.GetVisualDescendants().OfType<TitleBar>().Single();
            var ordinary = tabs.Children.ToArray();
            window.Width = 720;
            title.SetPluginTabs(new[] { ("plugin:example:one", "Example: long page title"), ("plugin:example:two", "Second example") });
            Tick();
            var strip = Named<Grid>(window, "SimpleShellTabs")!;
            var viewport = Named<ScrollViewer>(strip, "SimpleTabViewport")!;
            var forward = Named<Button>(strip, "SimpleNextTabs")!;
            Assert.True(forward.IsEffectivelyVisible);
            Assert.True(strip.Bounds.Right <= Named<Button>(window, "AiBtn")!.TranslatePoint(default, window)!.Value.X + 1);
            Assert.Same(tabs, viewport.Content);
            Press(forward);
            Assert.True(viewport.Offset.X > 0);
            Press(Named<Button>(strip, "SimplePreviousTabs")!);
            Assert.Equal(0, viewport.Offset.X);
            title.SetPluginTabs(Array.Empty<(string, string)>());
            window.Width = 1080;
            Tick();
            Assert.False(forward.IsEffectivelyVisible);
            Assert.Equal(ordinary, tabs.Children);
            CheckDisclosure(launch, "SimpleLaunchDetails", normal[2]);

            Assert.Same(normal[3], hero.Children[1]);
            Assert.Null(Named<Button>(window, "AdjustHomeCards"));
            Toggle();
            Assert.Null(Named<Grid>(window, "SimpleShellTabs"));
            Assert.Same(tabs, Named<StackPanel>(window, "TabPanel"));
            Assert.Equal(normal, hero.Children.Take(normal.Length));
            Toggle();

            var library = Go("library");
            CheckDisclosure(library, "SimpleImports", Named<Button>(library, "OpenLauncherImport")!);
            var toolbar = Named<WrapPanel>(library, "LibraryToolbar")!;
            var count = Field<TextBlock>(library, "_count");
            Assert.Contains(count, toolbar.Children);
            var search = Field<TextBox>(library, "_search");
            search.Text = "local-filter";
            Toggle();
            Assert.DoesNotContain(count, toolbar.Children);
            Assert.Equal("local-filter", search.Text);
            Toggle();
            Assert.Same(search, Field<TextBox>(library, "_search"));

            var downloads = Go("download");
            var shell = Field<Grid>(downloads, "_shell");
            var content = Field<ContentControl>(downloads, "_host");
            Assert.Equal(1, Grid.GetColumn(content));
            Assert.Equal(2, shell.ColumnDefinitions.Count);
            window.Width = 720;
            Tick();
            Assert.Equal(0, Grid.GetColumn(content));
            var filters = Field<Button[]>(downloads, "_filters");
            var filter = Named<Button>(downloads, "SimpleVersionFilter")!;
            Assert.All(filters, b => Assert.False(b.IsEffectivelyVisible));
            Press(filter);
            Press(filters[1]);
            Press(filter);
            Assert.Contains(I18nCore.Tr("快照"), AutomationProperties.GetName(filter));
            window.Width = 1080;
            Tick();
            Assert.Equal(1, Grid.GetColumn(content));
            Toggle();
            Assert.Equal(0, Grid.GetColumn(content));
            Toggle();

            var extensions = Go("plugins");
            var cards = Field<UniformGrid>(extensions, "_marketGrid");
            Assert.Equal(2, cards.Columns);
            Toggle();
            Assert.Equal(3, cards.Columns);
            Toggle();
            Assert.Equal(2, cards.Columns);

            var settings = Go("settings");
            var watch = Stopwatch.StartNew();
            while (!settings.IsEnabled && watch.Elapsed < TimeSpan.FromSeconds(5)) { Tick(); Thread.Sleep(10); }
            var query = Named<TextBox>(settings, "SettingsSearch")!;
            Expander[] Groups() => settings.GetVisualDescendants().OfType<Expander>()
                .Where(x => x.Name == "SimpleSettingsGroup").ToArray();
            Assert.Empty(Groups()); // General starts on launcher settings only.
            var categories = Named<Grid>(settings, "SimpleSettingsQuick")!;
            Press(Named<Button>(categories, "SimpleSettings_appearance")!);
            Assert.Equal(2, Groups().Length);
            Assert.NotNull(Named<Expander>(settings, "SimpleAdvanced_appearance"));
            Assert.All(Groups(), g => Assert.False(g.IsExpanded));
            var wallpaper = Field<TextBox>(settings, "_bgPath");
            Press(Named<Button>(categories, "SimpleSettings_game")!);
            Assert.Empty(Groups());
            Assert.False(Named<Expander>(settings, "SimpleAdvanced_game")!.IsExpanded);
            query.Focus();
            window.KeyTextInput("壁纸文件");
            Tick();
            Assert.Empty(Groups()); // Typing does not reflow the form.
            Press(query, PhysicalKey.Enter);
            Assert.True(wallpaper.IsKeyboardFocusWithin);
            Assert.Single(Groups(), g => g.IsExpanded);
            query.Text = "Java";
            Tick();
            Assert.NotNull(Named<Grid>(settings, "SimpleSettingsQuick"));
            Toggle();
            Assert.Null(Named<Grid>(settings, "SimpleSettingsQuick"));
            Assert.Empty(Groups());
            Assert.Same(wallpaper, Field<TextBox>(settings, "_bgPath"));
            Assert.Equal("Java", query.Text);
            Toggle();
            query.Focus();
            using (ExtensionScope.Use())
            {
                SimpleLayoutHost.Refresh(window);
                Tick();
                Assert.Null(Mode());
                Assert.Null(Named<Grid>(settings, "SimpleSettingsQuick"));
                Assert.Same(settings, window.CurrentPage);
                Assert.Same(query, Named<TextBox>(settings, "SettingsSearch"));
                Assert.True(query.IsKeyboardFocusWithin);
                // A queued click or a stale automation reference to the old
                // button cannot write mode preferences after deactivation.
                var savedMode = UiPrefs.Load().SimpleLayout;
                switcher.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(savedMode, UiPrefs.Load().SimpleLayout);
            }
            SimpleLayoutHost.Refresh(window);
            SimpleLayoutHost.Refresh(window);
            Tick();
            Assert.Equal("Java", query.Text);
            Assert.NotNull(Named<Grid>(settings, "SimpleSettingsQuick"));
            switcher = Mode()!;
            Assert.Same(library, Go("library"));
            Assert.Single(toolbar.Children, c => c == count);
            Assert.Same(downloads, Go("download"));
            Assert.Equal(1, Grid.GetColumn(content));
            Assert.Same(extensions, Go("plugins"));
            Assert.Equal(2, cards.Columns);
            Assert.Same(settings, Go("settings"));
            Assert.NotNull(Named<Grid>(settings, "SimpleSettingsQuick"));

            foreach (var (route, name) in new[]
            {
                ("tasks", "SimpleListHeader"), ("instance", "SimpleListHeader"),
                ("multiplayer", "SimpleSessionStatus")
            })
            {
                var secondary = Go(route);
                Assert.NotNull(Named<Grid>(secondary, name));
                if (route == "multiplayer")
                    CheckDisclosure(secondary, "SimpleNetworkHelp", Field<TextBlock>(secondary, "_lan"));
                else Assert.False(Named<Grid>(secondary, name)!.Children[1].IsVisible);
                Toggle();
                Assert.Null(Named<Grid>(secondary, name));
                Toggle();
            }
            window.Width = 720;
            var accounts = new AccountManager();
            accounts.AddAccount(accounts.OfflineAccount("CompactTest"));
            var account = Go("account");
            var loaded = Stopwatch.StartNew();
            while (Named<Button>(account, "SimpleAccountDetails") == null && loaded.Elapsed < TimeSpan.FromSeconds(5))
            {
                Tick();
                Thread.Sleep(10);
            }
            var accountDetails = Named<Button>(account, "SimpleAccountDetails")!;
            var actions = Assert.IsType<WrapPanel>(accountDetails.Parent);
            var remove = Assert.Single(actions.Children.OfType<Button>(), button => !button.IsVisible);
            var uuid = Assert.Single(account.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("UUID ") == true);
            Assert.False(uuid.IsEffectivelyVisible);
            Press(accountDetails);
            Assert.True(uuid.IsEffectivelyVisible);
            Assert.True(remove.IsEffectivelyVisible);
            Press(accountDetails);
            Assert.False(remove.IsEffectivelyVisible);
            var methods = Named<Button>(account, "SimpleAccountMethods")!;
            var choices = Assert.IsType<WrapPanel>(methods.Parent);
            Assert.Equal(2, choices.Children.Count(c => !c.IsVisible));
            Press(methods);
            Assert.All(choices.Children, c => Assert.True(c.IsVisible));
            var preview = Field<Image>(account, "_heroBody");
            var identity = Assert.IsType<StackPanel>(preview.Parent);
            Assert.Same(preview, identity.Children[1]);
            Toggle();
            Assert.Same(preview, identity.Children[0]);
            Assert.True(remove.IsEffectivelyVisible);
            Assert.True(uuid.IsEffectivelyVisible);
            Toggle();
            window.Width = 720;
            var assistant = Go("ai");
            var sample = assistant.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AiSuggestion");
            CheckDisclosure(assistant, "SimpleSuggestions", sample);
            var status = Named<WrapPanel>(assistant, "SimpleAssistantStatus")!;
            Assert.NotNull(status);
            Assert.True(status.IsEffectivelyVisible);
            var header = Assert.IsType<Grid>(status.Parent);
            foreach (var action in header.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            {
                double left = action.TranslatePoint(default, window)!.Value.X;
                Assert.InRange(left + action.Bounds.Width, 0, window.Width);
            }
            Toggle();
            Assert.Null(Named<WrapPanel>(assistant, "SimpleAssistantStatus"));
            Toggle();
            Assert.Same(launch, Go("launch"));
            Assert.Same(normal[3], hero.Children[1]);
            Toggle();
            Assert.False(UiPrefs.Load().SimpleLayout);
            window.Close();
            Tick();
            Config.Reset();
            window = new MainWindow();
            window.Show();
            Tick();
            Assert.NotNull(Mode());
            Assert.False(UiPrefs.Load().SimpleLayout);
            Assert.Equal(new[] { "-news", "notes" }, UiPrefs.Load().GetHomeCards());
            Assert.Equal("compact", Config.CONFIG.Get("ui_nav_style"));
            Assert.Null(Named<Grid>(Go("settings"), "SimpleSettingsQuick"));
        }
        finally
        {
            window?.Close();
            Tick();
            Dlg.Owner = owner;
            Motion.Enabled = motion;
            Utils.SetRoot(original);
            Config.Reset();
            TipCL.App.Ui.Ui.ApplyTheme(theme.IsDark);
            ThemeService.Apply(theme.CurrentColor, theme.CurrentBackground);
            SynchronizationContext.SetSynchronizationContext(previous);
            Directory.Delete(home, true);
        }
    });
}
