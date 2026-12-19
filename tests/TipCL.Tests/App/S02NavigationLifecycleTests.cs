using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Library;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class S02NavigationLifecycleTests
{
    private const string Id = "s02-workspace-preview", Cap = "page.library", Provider = "community." + Id;
    private const string Manifest = """
        {"id":"s02-workspace-preview","name":"Synthetic workspace","version":"1.0.0",
        "runtime":"declarative","permissions":["page.library"],"contributes":{"providers":[
        {"capability":"page.library","title":"Synthetic library preview","cards":[
        {"title":"Tasks","text":"Open the ordinary task page","route":"tasks"}]}]}}
        """;

    [Fact]
    public void ResetWriteFailureKeepsTheMountedPageAndNativeWorkspaceUntilExplicitRetry() => TestApp.Run(() =>
    {
        using var home = new Fixture();
        using var session = new Session(home);
        var native = session.OpenLibrary();
        var search = LibrarySearch(native);
        search.Text = "typed workspace filter";
        search.SelectionStart = 6;
        search.SelectionEnd = 15;
        session.Install(home);
        var preview = Assert.IsType<PresentationPage>(session.Window.CurrentPage);
        Button reset = Find(preview, "ResetPageProvider");
        byte[] saved = File.ReadAllBytes(home.Profile);
        using (new FileStream(home.Profile + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Click(reset);
            Assert.Equal(I18nCore.Tr("无法切换提供方，请重试"), AutomationProperties.GetName(reset));
            Assert.Same(preview, session.Window.CurrentPage);
            Assert.Equal("library", session.Window.CurrentPageId);
            Assert.Equal(Provider, session.Host.Provider(Cap));
            Assert.Equal(saved, File.ReadAllBytes(home.Profile));
            Assert.Empty(Directory.GetFiles(home.Folder, ".composition-*.tmp"));
        }

        Click(reset);
        Assert.Same(native, session.Window.CurrentPage);
        Assert.Equal("tipcl.library", session.Host.Provider(Cap));
        Assert.DoesNotContain(Cap, session.Host.Pending);
        Assert.Equal("typed workspace filter", search.Text);
        Assert.Equal(6, search.SelectionStart);
        Assert.Equal(15, search.SelectionEnd);
        Assert.NotEqual(saved, File.ReadAllBytes(home.Profile));
        Assert.True(session.Plugins.Runtime.Providers.Bound(Id)); // Reset is not disable.
        Assert.True(session.Plugins.StateStore.Get(Id).Enabled);
        home.Unchanged();
    });

    [Fact]
    public void DisabledAndSafeColdProfilesUseTheNativeWorkspaceWithoutRewritingTheChoice() => TestApp.Run(() =>
    {
        using var home = new Fixture();
        byte[] saved;
        using (var session = new Session(home))
        {
            var native = session.OpenLibrary();
            var search = LibrarySearch(native);
            search.Text = "retained filter";
            session.Install(home);
            var preview = Assert.IsType<PresentationPage>(session.Window.CurrentPage);
            var oldCard = Find(preview, "ProviderRoute0");
            saved = File.ReadAllBytes(home.Profile);
            session.Plugins.SetEnabled(Id, false);
            Tick();
            Assert.Same(native, session.Window.CurrentPage);
            Assert.Equal("retained filter", search.Text);
            Assert.Contains(Cap, session.Host.Pending);
            Assert.False(session.Plugins.Runtime.Providers.Bound(Id));
            Assert.Equal(new[] { Cap }, session.Plugins.StateStore.Get(Id).GrantedPermissions);
            Click(oldCard);
            Assert.Same(native, session.Window.CurrentPage);
            Assert.Equal(saved, File.ReadAllBytes(home.Profile));
        }

        using (var safe = new Session(home, safe: true))
        {
            safe.Plugins.LoadEnabled();
            safe.OpenLibrary();
            Assert.True(safe.Host.SafeMode);
            Assert.DoesNotContain(Cap, safe.Host.Pending);
            Assert.Equal("tipcl.library", safe.Host.Provider(Cap));
            Assert.False(safe.Plugins.Runtime.Providers.Bound(Id));
            Assert.Equal(saved, File.ReadAllBytes(home.Profile));
        }

        using (var reopened = new Session(home))
        {
            reopened.Plugins.LoadEnabled();
            reopened.OpenLibrary();
            Assert.Contains(Cap, reopened.Host.Pending);
            Assert.False(reopened.Plugins.StateStore.Get(Id).Enabled);
            Assert.False(reopened.Plugins.Runtime.Providers.Bound(Id));
            Assert.Equal(saved, File.ReadAllBytes(home.Profile));
            reopened.Plugins.SetEnabled(Id, true);
            Tick();
            Assert.IsType<PresentationPage>(reopened.Window.CurrentPage);
            Assert.DoesNotContain(Cap, reopened.Host.Pending);
            Assert.Equal(saved, File.ReadAllBytes(home.Profile));
            Click(Find(reopened.Window.CurrentPage!, "ProviderRoute0"));
            Assert.Equal("tasks", reopened.Window.CurrentPageId);
        }
        home.Unchanged();
    });

    private static TextBox LibrarySearch(LibraryPage page) =>
        Assert.Single(page.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible);

    private static Button Find(Control root, string name) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), control => control.Name == name);

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Tick();
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request });
    }

    private sealed class Fixture : IDisposable
    {
        private readonly Func<HttpMessageHandler, string, HttpMessageHandler>? _oldNetwork = HttpHandlerHook.Wrap;
        private readonly IDisposable _packs = ExtensionScope.Use();
        private readonly string _oldRoot = Utils.ROOT;
        private readonly bool _motion = Motion.Enabled;
        private readonly Window? _owner = Dlg.Owner;
        private readonly bool _dark = TipCL.App.Ui.Ui.IsDark;
        private readonly string _color = ThemeService.CurrentColor;
        private readonly string _background = ThemeService.CurrentBackground;
        internal readonly string Folder = Directory.CreateTempSubdirectory("tipcl-s02-workspace-").FullName;
        internal string Profile => Path.Combine(Folder, "composition.json");
        private readonly byte[] _settings;

        internal Fixture()
        {
            HttpHandlerHook.Wrap = (_, _) => new Offline();
            Net.ResetClients();
            Utils.SetRoot(Folder);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(Folder, "synthetic-game"));
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Config.CONFIG.Save();
            _settings = File.ReadAllBytes(Config.CONFIG_FILE);
            Motion.Enabled = false;
        }

        internal void Unchanged()
        {
            Assert.Equal(_settings, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.False(Directory.Exists(Path.Combine(Folder, "synthetic-game", "versions")));
        }

        public void Dispose()
        {
            Dlg.Owner = _owner;
            Motion.Enabled = _motion;
            Utils.SetRoot(_oldRoot);
            Config.Reset();
            TipCL.App.Ui.Ui.ApplyTheme(_dark);
            ThemeService.Apply(_color, _background);
            _packs.Dispose();
            HttpHandlerHook.Wrap = _oldNetwork;
            Net.ResetClients();
            Directory.Delete(Folder, recursive: true);
        }
    }

    private sealed class Session : IDisposable
    {
        private readonly IDisposable _scope;
        private readonly Action<string, string, string, PyDict> _failure = PluginHooks.OnFailure;
        internal readonly CompositionHost Host;
        internal readonly PluginHost Plugins;
        internal readonly MainWindow Window;

        internal Session(Fixture fixture, bool safe = false)
        {
            Host = new CompositionHost(fixture.Profile, safeMode: safe);
            _scope = CompositionHost.UseForTests(Host);
            DesktopPages.EnsureDefaults();
            Plugins = new PluginHost(new PluginDirs(fixture.Folder));
            Plugins.Runtime.Locate = _ => throw new InvalidOperationException("S02 views cannot start an extension host.");
            Window = new MainWindow { Width = 1000, Height = 660 };
            Window.Show();
            Tick();
        }

        internal LibraryPage OpenLibrary()
        {
            Window.Navigate("library");
            Tick();
            Assert.Equal("library", Window.CurrentPageId);
            return Assert.IsType<LibraryPage>(Window.CurrentPage);
        }

        internal void Install(Fixture home)
        {
            ReviewedPlan.Install(Plugins, Host, Id, Cap, ReviewedPlan.Package(home.Folder, Id, Manifest));
            Tick();
            Assert.Equal(Provider, Host.Provider(Cap));
            Assert.False(Plugins.Runtime.HostRunning);
        }

        public void Dispose()
        {
            Window.Close();
            Tick();
            Plugins.Dispose();
            DesktopPages.Shutdown();
            _scope.Dispose();
            PluginHooks.OnFailure = _failure;
        }
    }
}
