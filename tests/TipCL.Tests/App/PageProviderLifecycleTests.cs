using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages;
using TipCL.App.Pages.Download;
using TipCL.App.Pages.Launch;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class PageProviderLifecycleTests
{
    private const string Owner = "community.page-example";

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

    private static PagePresentation View(string title, params string[] routes) =>
        new(title, routes.Select(route => new PageCard("入口", "由宿主渲染的纯文本卡片", route)).ToArray());

    private static void WriteProfile(string path, params (string key, string value)[] selects) =>
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schema = 1,
            layers = new[] { new { id = "user", select = selects.ToDictionary(x => x.key, x => x.value) } }
        }));

    [Fact]
    public void MultiplayerAndTasksReplaceAndFallBackWithoutLosingUserFiles() => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ =>
            new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        using var extensions = ExtensionScope.Use();
        var home = Directory.CreateTempSubdirectory("tipcl-page-provider-").FullName;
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
            string sentinel = Path.Combine(home, "config.json");
            File.WriteAllText(sentinel, "{\"user\":true}");
            DesktopPages.EnsureDefaults();
            window = new MainWindow { Width = 1000, Height = 660 };
            window.Show();
            Tick();

            // A: both routes resolve the registered native default.
            Assert.Equal("tipcl.multiplayer", host.Provider("page.multiplayer"));
            Assert.Equal("tipcl.tasks", host.Provider("page.tasks"));
            window.Navigate("multiplayer", true);
            Tick();
            Assert.IsType<MultiplayerPage>(window.CurrentPage);

            // B: an installed/authorized alternative is selected and changes the visible page.
            using var multiplayer = host.RegisterAdapter<IPageProvider>("page.multiplayer", Owner,
                View("联机示例", "library"), "1.0.0", Array.Empty<string>(), new[] { "page.multiplayer" });
            host.Select("page.multiplayer", Owner);
            Tick();
            var presentation = Assert.IsType<PresentationPage>(window.CurrentPage);
            Assert.Equal("联机示例", presentation.PageTitle);
            Assert.NotNull(Find<Button>(window, "ProviderRoute0"));

            // Unrelated capability remains selectable while this one is replaced.
            using var tasks = host.RegisterAdapter<IPageProvider>("page.tasks", Owner,
                View("下载任务示例", "download"), "1.0.0", Array.Empty<string>(), new[] { "page.tasks" });
            host.Select("page.tasks", Owner);
            window.Navigate("tasks");
            Tick();
            Assert.Equal("下载任务示例", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);

            // E: a broken/invalid data provider leaves the native page usable instead of crashing.
            using var broken = host.Register<IPageProvider>("page.tasks", "test.broken",
                new PagePresentation("Broken", Array.Empty<PageCard>()));
            host.Select("page.tasks", "test.broken");
            Tick();
            Assert.IsType<TasksPage>(window.CurrentPage);

            // C: revoking the selection returns to the default implementation.
            host.Select("page.tasks", null);
            Tick();
            Assert.Equal("tipcl.tasks", host.Provider("page.tasks"));
            Assert.IsType<TasksPage>(window.CurrentPage);
            host.Select("page.multiplayer", null);
            Tick();
            Assert.Equal("tipcl.multiplayer", host.Provider("page.multiplayer"));
            window.Navigate("multiplayer", true);
            Tick();
            Assert.IsType<MultiplayerPage>(window.CurrentPage);
            Assert.Equal("{\"user\":true}", File.ReadAllText(sentinel));

            // slot.launch.news: default, replacement, malformed fallback and reset.
            window.Navigate("launch");
            Tick();
            var launch = Assert.IsType<LaunchPage>(window.CurrentPage);
            var news = Field<Border>(launch, "_newsCard");
            var native = news.Child;
            Assert.Equal("tipcl.launch.news", host.Provider("slot.launch.news"));
            using var digest = host.RegisterAdapter<IPageProvider>("slot.launch.news", Owner,
                View("资讯示例", "library"), "1.0.0", Array.Empty<string>(), new[] { "slot.launch.news" });
            host.Select("slot.launch.news", Owner);
            Tick();
            Assert.NotSame(native, news.Child);
            Assert.NotNull(Find<Button>(window, "OpenSlotCards"));
            Click(window, "ResetDesktopSlot");
            Assert.Same(native, news.Child);
            Assert.Equal("tipcl.launch.news", host.Provider("slot.launch.news"));

            using var brokenSlot = host.Register<IPageProvider>("slot.launch.news", "test.broken-slot",
                new PagePresentation("Broken", Array.Empty<PageCard>()));
            host.Select("slot.launch.news", "test.broken-slot");
            Tick();
            Assert.Same(native, news.Child);
            host.Select("slot.launch.news", null);
            Tick();
            Assert.Same(native, news.Child);
            Assert.Equal("{\"user\":true}", File.ReadAllText(sentinel));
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
    public void SafeModeIgnoresSavedPageAndSlotSelectionsAndStaysReadOnly()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-page-safe-").FullName;
        try
        {
            string path = Path.Combine(home, "composition.json");
            WriteProfile(path,
                ("page.multiplayer", Owner + "@1.0.0"), ("page.tasks", Owner + "@1.0.0"),
                ("slot.launch.news", Owner + "@1.0.0"));
            string before = File.ReadAllText(path);
            var safe = new CompositionHost(path, safeMode: true);
            using var services = new DefaultServiceBundle(safe);
            using var pages = new DesktopPageBundle(safe);
            using var adapter = safe.RegisterAdapter<IPageProvider>("page.multiplayer", Owner,
                View("联机示例", "library"), "1.0.0", Array.Empty<string>(), new[] { "page.multiplayer" });
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.multiplayer", safe.Provider("page.multiplayer"));
            Assert.Same(DesktopPageBundle.Find("multiplayer"), safe.Resolve<IPageProvider>("page.multiplayer"));
            Assert.Equal("tipcl.tasks", safe.Provider("page.tasks"));
            Assert.Equal("tipcl.launch.news", safe.Provider("slot.launch.news"));
            Assert.Throws<InvalidOperationException>(() => safe.Select("page.multiplayer", Owner));
            Assert.Throws<InvalidOperationException>(() => safe.Select("slot.launch.news", Owner));
            Assert.Equal(before, File.ReadAllText(path));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void MissingProviderKeepsNativeDefaultsUntilThePackageArrivesAndDisposalFallsBack()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-page-missing-").FullName;
        try
        {
            string path = Path.Combine(home, "composition.json");
            WriteProfile(path, ("page.multiplayer", Owner + "@1.0.0"), ("slot.launch.news", Owner + "@1.0.0"));
            string before = File.ReadAllText(path);
            var host = new CompositionHost(path);
            using var services = new DefaultServiceBundle(host);
            using var pages = new DesktopPageBundle(host);
            Assert.Equal(new[] { "page.multiplayer", "slot.launch.news" }, host.Pending.OrderBy(x => x).ToArray());
            Assert.Equal("tipcl.multiplayer", host.Provider("page.multiplayer"));
            Assert.Equal("tipcl.launch.news", host.Provider("slot.launch.news"));
            Assert.Same(DesktopPageBundle.Find("multiplayer"), host.Resolve<IPageProvider>("page.multiplayer"));
            Assert.Throws<InvalidOperationException>(() => host.Select("page.multiplayer", Owner + "@9.9.9"));
            Assert.Equal("tipcl.multiplayer", host.Provider("page.multiplayer"));
            Assert.Equal(before, File.ReadAllText(path));

            var register = host.RegisterAdapter<IPageProvider>("page.multiplayer", Owner,
                View("联机示例", "library"), "1.0.0", Array.Empty<string>(), new[] { "page.multiplayer" });
            Assert.Equal(Owner, host.Provider("page.multiplayer"));
            Assert.DoesNotContain("page.multiplayer", host.Pending);
            Assert.IsType<PagePresentation>(host.Resolve<IPageProvider>("page.multiplayer"));
            register.Dispose();
            Assert.Equal("tipcl.multiplayer", host.Provider("page.multiplayer"));
            Assert.Contains("page.multiplayer", host.Pending);
            Assert.Same(DesktopPageBundle.Find("multiplayer"), host.Resolve<IPageProvider>("page.multiplayer"));
            Assert.Equal(before, File.ReadAllText(path));
        }
        finally { Directory.Delete(home, true); }
    }

    [Fact]
    public void ABusyPageRejectsSwitchingThatPageButLeavesAnotherPageSelectable()
    {
        var host = new CompositionHost();
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        using var adapter = host.RegisterAdapter<IPageProvider>("page.multiplayer", Owner,
            View("联机示例", "library"), "1.0.0", Array.Empty<string>(), new[] { "page.multiplayer" });
        using var unrelated = host.RegisterAdapter<IPageProvider>("page.tasks", Owner,
            View("下载任务示例", "download"), "1.0.0", Array.Empty<string>(), new[] { "page.tasks" });
        using (host.Acquire("page.multiplayer"))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select("page.multiplayer", Owner));
            Assert.Equal("tipcl.multiplayer", host.Provider("page.multiplayer"));
            host.Select("page.tasks", Owner);
            Assert.Equal(Owner, host.Provider("page.tasks"));
        }
        host.Select("page.multiplayer", Owner);
        Assert.Equal(Owner, host.Provider("page.multiplayer"));

        using var slot = host.RegisterAdapter<IPageProvider>("slot.launch.news", Owner,
            View("资讯示例", "library"), "1.0.0", Array.Empty<string>(), new[] { "slot.launch.news" });
        using (host.Acquire("slot.launch.news"))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select("slot.launch.news", Owner));
            Assert.Equal("tipcl.launch.news", host.Provider("slot.launch.news"));
            host.Select("page.launch", "tipcl.launch.quick");
            Assert.Equal("tipcl.launch.quick", host.Provider("page.launch"));
        }
        host.Select("slot.launch.news", Owner);
        Assert.Equal(Owner, host.Provider("slot.launch.news"));
    }
}
