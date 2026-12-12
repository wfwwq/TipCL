using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Download;
using TipCL.App.Pages.Launch;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class DesktopCompositionTests
{
    private sealed class NativeProbe(string id) : PageBase(id, "probe")
    {
        internal int Activations;
        internal int Deactivations;
        protected override void OnActivate() => Activations++;
        protected override void OnDeactivate() => Deactivations++;
    }

    private static T Field<T>(object page, string name) =>
        (T)page.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static T? Find<T>(Control within, string name) where T : Control =>
        within.GetVisualDescendants().OfType<T>().SingleOrDefault(control => control.Name == name);

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Control root, string name)
    {
        var button = Find<Button>(root, name);
        Assert.NotNull(button);
        Assert.True(button.Focusable && button.IsEffectivelyVisible && button.IsEnabled);
        Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button)));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Tick();
    }

    private static void Exercise(Action<CompositionHost, MainWindow> check) => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ =>
            new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        using var extensions = ExtensionScope.Use();
        var home = Directory.CreateTempSubdirectory("tipcl-pages-").FullName;
        var host = new CompositionHost(Path.Combine(home, "composition.json"));
        using var isolated = CompositionHost.UseForTests(host);
        var original = Utils.ROOT;
        var previous = SynchronizationContext.Current;
        var motion = Motion.Enabled;
        var owner = Dlg.Owner;
        var theme = (TipCL.App.Ui.Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground);
        MainWindow? window = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Motion.Enabled = false;
            DesktopPages.EnsureDefaults();
            window = new MainWindow { Width = 1000, Height = 660 };
            window.Show();
            Tick();
            check(host, window);
        }
        finally
        {
            window?.Close();
            Tick();
            DesktopPages.Shutdown();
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

    [Fact]
    public void TenRoutesResolveNativeFactoriesAndRestoreTheSameControlsAfterRevocation() => Exercise((host, window) =>
    {
        var routes = new[] { "launch", "library", "instance", "account", "ai", "multiplayer", "settings", "tasks", "download", "plugins" };
        Assert.Equal(routes, DesktopPageBundle.Defaults.Select(d => d.Id));
        Assert.Single(Field<Dictionary<string, Control>>(window, "_pages")); // launch only, not ten constructors
        foreach (string route in routes)
        {
            string key = "page." + route;
            Assert.Equal("tipcl." + route, host.Provider(key));
            Assert.Same(DesktopPageBundle.Find(route), host.Resolve<IPageProvider>(key));
            window.Navigate(route, true);
            Tick();
            var original = window.CurrentPage;
            Assert.Equal(route, original!.PageId);
            var draft = route == "settings" ? Find<TextBox>(window, "SettingsSearch") : null;
            if (route == "settings") Assert.NotNull(draft);
            if (draft != null) draft.Text = "local query";
            var lease = host.Register<IPageProvider>(key, "test.desktop",
                new NativePageFactory(route, "alternate", "", () => new NativeProbe(route)));
            host.Select(key, "test.desktop");
            Tick();
            Assert.Equal(route, window.CurrentPageId);
            var probe = Assert.IsType<NativeProbe>(window.CurrentPage);
            Assert.Equal(1, probe.Activations);
            lease.Dispose();
            Tick();
            Assert.Equal(1, probe.Deactivations);
            Assert.Same(original, window.CurrentPage);
            if (draft != null)
            {
                Assert.Same(draft, Find<TextBox>(window, "SettingsSearch"));
                Assert.Equal("local query", draft.Text);
            }
            host.Select(key, null);
        }
    });

    [Fact]
    public void DashboardAndSlotsResetIndependentlyWithoutDiscardingInputsOrCompactControls() => Exercise((host, window) =>
    {
        var launch = Assert.IsType<LaunchPage>(window.CurrentPage);
        var news = Field<Border>(launch, "_newsCard");
        var previous = news.Child;
        host.Select("page.launch", "tipcl.launch.quick");
        Tick();
        Assert.IsType<PresentationPage>(window.CurrentPage);
        var stale = Find<Button>(window, "ProviderRoute0")!;
        Click(window, "OpenOriginalPage");
        Assert.Same(launch, window.CurrentPage);
        stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Tick();
        Assert.Same(launch, window.CurrentPage); // a detached, formerly trusted button is inert
        window.Navigate("tasks");
        window.Navigate("launch");
        Tick();
        Click(window, "ProviderRoute0");
        Assert.Equal("library", window.CurrentPageId);
        window.PreferLaunch("selection-only");
        Tick();
        Assert.Same(launch, window.CurrentPage);
        window.Navigate("library");
        window.Navigate("launch");
        Tick();
        host.Select("slot.launch.news", "tipcl.launch.digest");
        host.Select("slot.download.sources", "tipcl.download.guide");
        Click(window, "ResetPageProvider");
        Assert.Same(launch, window.CurrentPage);
        Assert.NotSame(previous, news.Child);
        Assert.NotNull(Find<Button>(window, "OpenSlotCards"));
        Click(window, "ResetDesktopSlot");
        Assert.Same(previous, news.Child);

        using var pack = ExtensionScope.Use(typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly);
        SimpleLayoutHost.Refresh(window);
        window.Navigate("download");
        Tick();
        var download = Assert.IsType<DownloadPage>(window.CurrentPage);
        var search = Field<TextBox>(download, "_search");
        search.Text = "query before provider reload";
        var picker = Find<ComboBox>(window, "DownloadSourcePicker")!;
        Assert.True(picker.IsEffectivelyVisible && picker.Bounds.Width > 0);
        picker.SelectedIndex = 2;
        Tick();
        Assert.Equal(2, Field<int>(download, "_seg"));
        download.SelectSegment(0);
        Tick();
        Assert.Equal(0, picker.SelectedIndex);
        Click(window, "SwitchSimpleLayout");
        Assert.Same(picker, Find<ComboBox>(window, "DownloadSourcePicker"));
        Click(window, "ResetDesktopSlot");
        Assert.Same(download, window.CurrentPage);
        Assert.Null(Find<ComboBox>(window, "DownloadSourcePicker"));
        Assert.Same(search, Field<TextBox>(download, "_search"));
        Assert.Equal("query before provider reload", search.Text);
        picker.SelectedIndex = 1;
        Assert.Equal(0, Field<int>(download, "_seg"));
    });

    [Fact]
    public void OnlyBoundedDataCanReplacePublicPagesAndSensitiveDestinationsAreRejected() => Exercise((host, window) =>
    {
        var data = new PagePresentation("Example", new[] { new PageCard("See tasks", "<plain text>", "tasks") });
        Assert.False(DesktopPages.Valid(new PagePresentation("Title", Enumerable.Repeat(data.Cards[0], 9))));
        Assert.False(DesktopPages.Valid(new PagePresentation(new string('a', 65), data.Cards)));
        Assert.False(DesktopPages.Valid(new PagePresentation("Title", new[] { new PageCard("x", new string('a', 321)) })));
        foreach (var id in new[] { "settings", "account", "plugins" })
        {
            string key = "page." + id;
            Assert.Throws<UnauthorizedAccessException>(() =>
                host.RegisterAdapter<IPageProvider>(key, "community.third", data, "1.0.0", Array.Empty<string>(), new[] { key }));
            Assert.False(DesktopPages.Valid(new PagePresentation("Example", new[] { new PageCard("Unsafe", "Restricted route", id) })));
        }
        const string library = "page.library";
        window.Navigate("library");
        Tick();
        var original = window.CurrentPage!;
        var search = Field<TextBox>(original, "_search");
        search.Text = "unsaved";
        IDisposable Mount(PagePresentation page) =>
            host.ReplaceAdapters("community.third", set => set.Add<IPageProvider>(library, page,
                "1.0.0", Array.Empty<string>(), new[] { library }));
        var lease = Mount(data);
        host.Select(library, "community.third");
        Tick();
        Assert.IsType<PresentationPage>(window.CurrentPage);
        var oldAction = Find<Button>(window, "ProviderRoute0")!;
        var updated = Mount(new PagePresentation("Revision two", data.Cards));
        lease.Dispose(); // the old provider token cannot remove a newer revision
        oldAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Tick();
        Assert.Equal("Revision two", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
        var revisedAction = Find<Button>(window, "ProviderRoute0")!;
        updated.Dispose();
        revisedAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // queued refresh not delivered yet
        Tick();
        Assert.Same(original, window.CurrentPage);
        Assert.Equal("unsaved", search.Text);

        using var broken = host.Register<IPageProvider>(library, "test.failure",
            new NativePageFactory("library", "broken", "", () => throw new InvalidOperationException()));
        host.Select(library, "test.failure");
        Tick();
        Assert.Same(original, window.CurrentPage);
        using var malformed = host.Register<IPageProvider>(library, "test.malformed",
            new PagePresentation("Example", new[] { new PageCard("Not a route", "Bad target", "https://invalid.example/") }));
        host.Select(library, "test.malformed");
        Tick();
        Assert.Same(original, window.CurrentPage);
        Assert.Equal("unsaved", search.Text);
    });
}
