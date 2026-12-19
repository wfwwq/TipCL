using Avalonia.Automation;
using TipCL.App.Pages.Launch;
using TipCL.Tests.Core;
using System.Net;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.App.Pages.Ai;
using TipCL.App.Pages.Library;
using TipCL.App.Pages.Version;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstanceDetailLaunchCarriesItsVersionIntoTheNativePage(bool reviewed) => Exercise(
        _ => new CompositionHost(), (host, window) =>
    {
        const string older = "Older workspace", target = "Detail workspace";
        const string oldVersion = "1.20.2", targetVersion = "1.19.4";
        const string id = "route-test", nextId = "route-next", capability = "page.launch";
        const string originalTitle = "Reviewed launch", nextTitle = "Another reviewed launch";

        var home = Utils.ROOT;
        Config.CONFIG.Set("instances_dir", Path.Combine(home, "game"));
        Config.CONFIG.Set("default_instance", target);
        foreach (var (name, versions) in new[] { (older, new[] { oldVersion }), (target, new[] { targetVersion, "1.21.1" }) })
        {
            var instance = new Instance(name);
            instance.Create();
            foreach (var version in versions)
            {
                var path = Path.Combine(instance.VersionsDir(), version);
                Directory.CreateDirectory(path);
                File.WriteAllText(Path.Combine(path, version + ".json"),
                    "{\"id\":\"" + version + "\",\"type\":\"release\",\"libraries\":[]}");
            }
        }

        void Wait(Func<bool> predicate, string reason)
        {
            Assert.True(SpinWait.SpinUntil(() => { Tick(); return predicate(); }, TimeSpan.FromSeconds(5)), reason);
        }

        bool Selected(string name, string version) => window.CurrentPage is LaunchPage page &&
            Equals(name, Field<ComboBox>(page, "_inst").SelectedItem) &&
            Equals(version, Field<ComboBox>(page, "_ver").SelectedItem);

        window.PreferLaunch(older, oldVersion);
        Wait(() => Selected(older, oldVersion), "warm native launch selection");
        using var plugins = new PluginHost(new PluginDirs(home));
        if (reviewed)
        {
            window.Navigate("tasks"); // Finish the warm native visit before opening provider A.
            InstallPage(plugins, host, home, id, capability, originalTitle);
            window.Navigate("launch");
            Wait(() => window.CurrentPage is PresentationPage page && page.PageTitle == originalTitle, "reviewed launch mounted");
        }

        window.Navigate("library");
        var library = Assert.IsType<LibraryPage>(window.CurrentPage);
        Wait(() => Field<string>(library, "_folder") == target, "library selects its configured default");

        void Press(Control root, string label)
        {
            var button = root.GetVisualDescendants().OfType<Button>()
                .Single(x => AutomationProperties.GetName(x) == I18nCore.Tr(label));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Tick();
        }

        Press(library, "实例详情");
        var detail = Assert.IsType<InstanceDetailPage>(library.Content);
        Assert.Equal(target, detail.PageTitle);
        var selector = Field<ComboBox>(detail, "_verBox");
        bool MatchesVersion(object option) =>
            option is string label && (label == targetVersion || label.StartsWith(targetVersion + " · ", StringComparison.Ordinal));
        Wait(() => selector.Items.Count == 2 && selector.Items.Cast<object>().Any(MatchesVersion), "detail versions loaded");
        selector.SelectedItem = selector.Items.Cast<object>().Single(MatchesVersion);
        Press(detail, "启动");
        Wait(() => Selected(target, targetVersion), "exact native preselection after detail click");
        Assert.Equal(reviewed ? "community." + id : "tipcl.launch", host.Provider(capability));
        var nativeLaunch = Assert.IsType<LaunchPage>(window.CurrentPage);

        InstallPage(plugins, host, home, nextId, capability, nextTitle);
        Tick();
        Assert.Equal("community." + nextId, host.Provider(capability));
        Assert.Same(nativeLaunch, window.CurrentPage);
        Assert.True(Selected(target, targetVersion), "provider change must not displace an explicit launch workspace");

        window.Navigate("tasks");
        window.Navigate("launch");
        Assert.Equal(nextTitle, Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
    });

    [Fact]
    public void PluginChatFocusKeepsTheLoadedChatAcrossPageReplacement() => Exercise(
        _ => new CompositionHost(), (host, window) =>
    {
        const string capability = "page.ai";
        string home = Utils.ROOT, previousFile = Store.StoreFileOverride;
        string? previousSessions = Store.SessionsDir;
        try
        {
            Store.StoreFileOverride = Path.Combine(home, "ai_chats.json");
            Store.SessionsDir = Path.Combine(home, "cache", "ai_sessions");
            var data = Store.Load();
            string originalId = Py.S(data.Get("active_id"));
            string targetId = Py.S(Store.NewChat(data).Get("id"));
            Store.UpsertMessages(data, targetId, new List<object>
            {
                PyDict.Of("role", "user", "content", "Synthetic question"),
                PyDict.Of("role", "assistant", "content", "Synthetic answer"),
            });
            Store.SetActive(data, originalId);
            using var plugins = new PluginHost(new PluginDirs(home));
            InstallPage(plugins, host, home, "chat-start", capability, "Reviewed chat start");
            window.Navigate("ai");
            Tick();
            Assert.Equal("Reviewed chat start", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);

            new PluginUiBackend().OpenChat("fixture-caller", targetId, "");
            Tick();
            var ai = Assert.IsType<AiPage>(window.CurrentPage);
            Assert.Equal(targetId, ai.ChatIdForTest);
            Assert.Equal(2, ai.BubbleCountForTest);

            InstallPage(plugins, host, home, "chat-next", capability, "Reviewed chat next");
            Tick();
            Assert.Equal("community.chat-next", host.Provider(capability));
            Assert.Same(ai, window.CurrentPage);
            Assert.Equal(targetId, ai.ChatIdForTest);
            Assert.Equal(2, ai.BubbleCountForTest);
            window.Navigate("tasks");
            window.Navigate("ai");
            Assert.Equal("Reviewed chat next", Assert.IsType<PresentationPage>(window.CurrentPage).PageTitle);
        }
        finally
        {
            window.Navigate("tasks");
            Store.StoreFileOverride = previousFile;
            Store.SessionsDir = previousSessions;
        }
    });

    private static void InstallPage(PluginHost plugins, CompositionHost host, string home,
        string id, string capability, string title)
    {
        string manifest = $$$"""
            {"id":"{{{id}}}","version":"1.0.0","runtime":"declarative","name":"Route test",
             "permissions":["{{{capability}}}"],"contributes":{"providers":[{"capability":"{{{capability}}}","title":"{{{title}}}",
             "cards":[{"title":"Library","text":"Open the instance library","route":"library"}]}]}}
            """;
        ReviewedPlan.Install(plugins, host, id, capability, ReviewedPlan.Package(home, id, manifest));
    }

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
