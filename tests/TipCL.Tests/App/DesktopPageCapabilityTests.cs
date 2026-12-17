using System.Net;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Library;
using TipCL.App.Pages.Version;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

/// <summary>
/// page.library and page.instance are real navigation entries: every route goes
/// through CompositionHost, bounded data can replace them, revoking returns the
/// native page with the user's input intact, and safe mode ignores a persisted
/// selection. A long save task must not block an unrelated page switch.
/// </summary>
[Collection(GlobalStateCollection.Name)]
public sealed class DesktopPageCapabilityTests
{
    private const string Library = "page.library";
    private const string Instance = "page.instance";
    private const string Owner = "community.test.pages";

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
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Tick();
    }

    private static PagePresentation View(string title) =>
        new(title, new[] { new PageCard("Open library", "Reviewed card", "library") });

    private static IDisposable MountPages(CompositionHost host, string title) =>
        host.ReplaceAdapters(Owner, set =>
        {
            set.Add<IPageProvider>(Library, View(title), "1.0.0", Array.Empty<string>(), new[] { Library, Instance });
            set.Add<IPageProvider>(Instance, View(title + " versions"), "1.0.0", Array.Empty<string>(), new[] { Library, Instance });
        });

    private static void Exercise(Func<string, CompositionHost> hostFactory, Action<CompositionHost, MainWindow> check) => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ =>
            new System.Net.Http.HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var extensions = ExtensionScope.Use();
        var home = Directory.CreateTempSubdirectory("tipcl-page-capability-").FullName;
        var host = hostFactory(Path.Combine(home, "composition.json"));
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
            // Native pages may still be finishing an async reload; retry the
            // temp cleanup instead of failing on a transient open handle.
            for (int attempt = 0; ; attempt++)
            {
                try { Directory.Delete(home, true); break; }
                catch (IOException) when (attempt < 10) { Thread.Sleep(50); }
            }
        }
    });

    [Fact]
    public void LibraryAndInstanceAcceptReviewedAlternatesAndReturnControlOnRevoke() => Exercise(
        _ => new CompositionHost(), (host, window) =>
    {
        window.Navigate("library");
        Tick();
        var nativeLibrary = Assert.IsType<LibraryPage>(window.CurrentPage);
        var search = Field<TextBox>(nativeLibrary, "_search");
        search.Text = "unsaved query";
        window.Navigate("instance");
        Tick();
        var nativeInstance = Assert.IsType<VersionManagePage>(window.CurrentPage);

        var token = MountPages(host, "Reviewed");
        host.Select(Library, Owner);
        host.Select(Instance, Owner);
        window.Navigate("library");
        Tick();
        Assert.IsType<PresentationPage>(window.CurrentPage);
        Assert.Equal("Reviewed", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
        window.Navigate("instance");
        Tick();
        Assert.Equal("Reviewed versions", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
        Click(window, "ProviderRoute0");
        Assert.Equal("library", window.CurrentPageId);

        token.Dispose();
        Tick();
        Assert.Same(nativeLibrary, window.CurrentPage);
        Assert.Same(search, Field<TextBox>(window.CurrentPage, "_search"));
        Assert.Equal("unsaved query", search.Text);
        window.Navigate("instance");
        Tick();
        Assert.Same(nativeInstance, window.CurrentPage);
    });

    [Fact]
    public void SafeModeIgnoresAPersistedPageSelectionAndStaysWritable() => Exercise(path =>
    {
        File.WriteAllText(path, """
            {"schema":1,"layers":[{"id":"custom","select":{"page.library":"community.test.pages","page.instance":"community.test.pages"}}]}
            """);
        return new CompositionHost(path, safeMode: true);
    }, (host, window) =>
    {
        using var registration = MountPages(host, "Should not appear");
        Assert.True(host.SafeMode);
        Assert.Equal("tipcl.library", host.Provider(Library));
        Assert.Equal("tipcl.instance", host.Provider(Instance));
        window.Navigate("library");
        Tick();
        Assert.IsType<LibraryPage>(window.CurrentPage);
        window.Navigate("instance");
        Tick();
        Assert.IsType<VersionManagePage>(window.CurrentPage);
        Assert.Throws<InvalidOperationException>(() => host.Select(Library, Owner));
        Assert.Contains("community.test.pages", File.ReadAllText(
            System.IO.Path.Combine(Utils.ROOT, "composition.json")));
    });

    [Fact]
    public void AnUninstalledPageProviderStaysPendingAndKeepsTheNativeRoute() => Exercise(path =>
    {
        File.WriteAllText(path, """
            {"schema":1,"layers":[{"id":"custom","select":{"page.library":"community.test.gone@1.0.0","page.instance":"community.test.gone@1.0.0"}}]}
            """);
        return new CompositionHost(path);
    }, (host, window) =>
    {
        Assert.Contains(Library, host.Pending);
        Assert.Contains(Instance, host.Pending);
        Assert.Equal("tipcl.library", host.Provider(Library));
        Assert.Equal("tipcl.instance", host.Provider(Instance));
        window.Navigate("library");
        Tick();
        Assert.IsType<LibraryPage>(window.CurrentPage);
        window.Navigate("instance");
        Tick();
        Assert.IsType<VersionManagePage>(window.CurrentPage);
        Assert.Contains("community.test.gone", File.ReadAllText(
            System.IO.Path.Combine(Utils.ROOT, "composition.json")));
    });

    [Fact]
    public void ASaveLeaseDoesNotBlockAnUnrelatedPageSwitch() => Exercise(
        _ => new CompositionHost(), (host, window) =>
    {
        using var lease = host.Acquire(BackupPlan.Capability);
        Assert.True(host.IsBusy(BackupPlan.Capability));
        using var token = MountPages(host, "While saving");
        host.Select(Library, Owner);
        host.Select(Instance, Owner);
        window.Navigate("library");
        Tick();
        Assert.Equal("While saving", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
        window.Navigate("instance");
        Tick();
        Assert.Equal("While saving versions", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
    });
}
