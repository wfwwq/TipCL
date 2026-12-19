using Avalonia;
using System.Net.Http;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.App.Pages.Feedback;
using TipCL.App.Pages.Plugins;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;
using AppPlugins = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class FirstRunConsentTests
{
    [Fact]
    public Task LocalReviewAndExplicitPresetChangeInitialAndSettingsRevisit() => TestApp.RunAsync(async () =>
    {
        const string id = "rule-first-run", cap = FirstRunPlan.Capability;
        using var packs = ExtensionScope.Use();
        var host = AppPlugins.Host;
        Assert.Equal(TestWriteGuard.IsolationRoot, Utils.ROOT);
        Assert.Equal(Utils.ROOT, host.Dirs.Home);
        Assert.Null(host.StateStore.Get(id));
        var registry = host.Runtime.Providers.Host;
        Assert.Same(CompositionHost.Current, registry);
        string profile = Path.Combine(host.Dirs.Home, "composition.json");
        byte[]? oldProfile = File.Exists(profile) ? File.ReadAllBytes(profile) : null;
        var owner = new Window { Width = 1200, Height = 930 };
        var previousOwner = Dlg.Owner;
        var previousLanguage = I18nCore.CurrentLang;
        var previousHandler = HttpHandlerHook.Wrap;
        var previousLocator = host.Runtime.Locate;
        var previousFactory = host.Runtime.HostFactory;
        var previousSink = PluginHostBridge.Sink;
        string path = Config.CONFIG_FILE;
        byte[]? oldFile = File.Exists(path) ? File.ReadAllBytes(path) : null;
        int http = 0, node = 0;
        HttpHandlerHook.Wrap = (_, _) => new NoHttp(() => Interlocked.Increment(ref http));
        host.Runtime.Locate = _ => { Interlocked.Increment(ref node); throw new InvalidOperationException("No runtime lookup expected."); };
        host.Runtime.HostFactory = (_, _, _) => { Interlocked.Increment(ref node); throw new InvalidOperationException("No runtime process expected."); };
        PluginHostBridge.Sink = (_, _, _) => { };
        using var stockBinding = registry.Describe().Any(e => e.IsDefault && e.Capability == cap)
            ? null : registry.RegisterDefault<FirstRunPlan>(cap, "tipcl.first.run", FirstRunPlan.Default);
        string fixture = Directory.CreateTempSubdirectory("tipcl-s01-consent-").FullName;
        try
        {
            I18nCore.CurrentLang = "en";
            Dlg.Owner = owner;
            string game = Path.Combine(fixture, "existing-game-choice");
            Config.CONFIG.Set("instances_dir", game);
            Config.CONFIG.Set("first_run", true);
            Config.CONFIG.Set("default_memory_mb", 3072L);
            Config.CONFIG.Set("default_isolation", "saves");
            Config.CONFIG.Set("download_source", "official");
            Config.CONFIG.Set("ai_model", "synthetic-retained");
            Config.CONFIG.Save();
            var before = File.ReadAllBytes(path);
            var stock = FirstRunPlan.Current(registry);
            Assert.Equal("publisher", stock.Kind);
            var page = new PluginsPage();
            // Keep the auxiliary update badge from contacting the market; mounted controls and host are real.
            typeof(PluginsPage).GetField("_marketLoaded", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, true);
            page.ShowTab("installed");
            owner.Content = page;
            owner.Show();
            string package = ReviewedPlan.Package(fixture, id);

            async Task Install(bool accept)
            {
                // This forwards to the same ordinary InstallLocalAsync used after the .zip picker.
                var installing = page.InstallForDevAsync(package, dev: false);
                var trust = await Panel();
                ModalAction(trust, accept: true);
                var review = await Panel();
                Assert.Contains(review.GetLogicalDescendants().OfType<TextBlock>(), t =>
                    t.Text?.Contains(id) == true && t.Text.Contains(cap) && t.Text.Contains("SHA-256"));
                Assert.Null(host.StateStore.Get(id));
                ModalAction(review, accept);
                await installing.WaitAsync(TimeSpan.FromSeconds(8));
            }

            await Install(accept: false);
            Assert.Null(host.StateStore.Get(id));
            Assert.False(Directory.Exists(host.Dirs.PluginDir(id)));
            await Install(accept: true);
            Assert.True(host.StateStore.Get(id).RequiresConsent);
            Assert.Empty(host.StateStore.Get(id).GrantedPermissions);
            Assert.False(host.IsRunning(id));
            Assert.False(host.Runtime.IsLoaded(id));
            Assert.Null(ProviderButton());
            Console.WriteLine("PASS ordinary local trust and install review; cancellation leaves no package; installation grants nothing");

            await Enable(accept: false);
            Assert.Empty(host.StateStore.Get(id).GrantedPermissions);
            Assert.Same(stock, FirstRunPlan.Current(registry));
            Assert.Null(ProviderButton());
            await Enable(accept: true);
            Assert.Equal(new[] { cap }, host.StateStore.Get(id).GrantedPermissions);
            // The shared host can already serve unrelated extensions. This reviewed rule binds as data only.
            Assert.True(host.Runtime.Providers.Bound(id));
            Assert.False(host.Runtime.IsLoaded(id));
            Assert.Equal(0, Volatile.Read(ref node));
            Press(Assert.IsType<Button>(ProviderButton()));
            await Spin(() => FirstRunPlan.Current(registry).Kind == "rules");
            Assert.Equal(before, File.ReadAllBytes(path));
            Console.WriteLine("PASS actual installed-card consent decline/approve and provider choice; bounded permission displayed and settings unchanged");

            var first = FirstRunWizard.MaybeShowAsync();
            var initial = await Panel();
            Overview(initial, "runtime", "tips");
            Click(initial, "下一步");
            var slider = Assert.Single(initial.GetLogicalDescendants().OfType<Slider>(), c => c.IsEffectivelyVisible);
            Assert.Equal(3072, slider.Value);
            Click(initial, "6144 MB", prefix: true);
            Assert.Equal(6144, slider.Value);
            Click(initial, "下一步");
            Assert.Equal(before, File.ReadAllBytes(path));
            Click(initial, "开始使用");
            await first.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
            Assert.Equal(6144L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            Assert.Equal("mods", Config.CONFIG.Get("default_isolation"));
            Assert.Equal("official", Config.CONFIG.Get("download_source"));
            Assert.Equal("synthetic-retained", Config.CONFIG.Get("ai_model"));
            Assert.Equal(game, Config.CONFIG.instances_dir);
            Assert.False(Directory.Exists(game));
            await FirstRunWizard.MaybeShowAsync();
            Assert.Empty(owner.OwnedWindows);
            AssertChanges(before, "default_isolation", "default_memory_mb", "first_run");
            Console.WriteLine("PASS actual initial wizard renders alternate runtime/tips; click+Finish saves only preset and completion; initial does not reopen");

            var saved = File.ReadAllBytes(path);
            var feedback = new FeedbackView();
            owner.Content = feedback;
            Press(Assert.Single(feedback.GetLogicalDescendants().OfType<Button>(), b => Name(b) == "重新运行向导"));
            var revisit = await Panel();
            Overview(revisit, "runtime", "directory", "import");
            Click(revisit, "下一步");
            Assert.Equal(6144, Assert.Single(revisit.GetLogicalDescendants().OfType<Slider>(), c => c.IsEffectivelyVisible).Value);
            Click(revisit, "2048 MB", prefix: true);
            Click(revisit, "下一步");
            Assert.Contains(revisit.GetLogicalDescendants().OfType<TextBox>(), c => c.IsEffectivelyVisible && c.Text == game);
            Click(revisit, "下一步");
            Assert.Contains(revisit.GetLogicalDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Name(b) == I18nCore.Tr("查找已有游戏"));
            Assert.Equal(saved, File.ReadAllBytes(path));
            Click(revisit, "开始使用");
            await Spin(() => owner.OwnedWindows.Count == 0 && !registry.IsBusy(cap) &&
                Py.Int(Config.CONFIG.Get("default_memory_mb")) == 2048L);
            AssertChanges(saved, "default_isolation", "default_memory_mb");
            Assert.Equal("all", Config.CONFIG.Get("default_isolation"));
            Assert.Equal("official", Config.CONFIG.Get("download_source"));
            Assert.Equal("synthetic-retained", Config.CONFIG.Get("ai_model"));
            Assert.Equal(game, Config.CONFIG.instances_dir);
            Assert.False(Directory.Exists(game));
            Assert.Equal(0, http);
            Assert.Equal(0, node);
            Console.WriteLine("PASS mounted FeedbackView Rerun renders alternate runtime/directory/import and applies only explicitly completed settings; no imports, HTTP or Node");

            void AssertChanges(byte[] original, params string[] expected)
            {
                using var beforeJson = System.Text.Json.JsonDocument.Parse(original);
                using var afterJson = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
                var beforeKeys = beforeJson.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());
                var afterKeys = afterJson.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());
                Assert.Equal(expected, beforeKeys.Keys.Union(afterKeys.Keys)
                    .Where(k => beforeKeys.GetValueOrDefault(k) != afterKeys.GetValueOrDefault(k)).OrderBy(k => k));
            }

            IEnumerable<T> FixtureCardControls<T>() where T : Control => page.GetLogicalDescendants().OfType<TextBlock>()
                .Where(label => Equals(ToolTip.GetTip(label), id))
                .Select(label => label.GetLogicalAncestors().OfType<Border>().FirstOrDefault())
                .OfType<Border>()
                .SelectMany(card => card.GetLogicalDescendants().OfType<T>());

            Button? ProviderButton() => FixtureCardControls<Button>().SingleOrDefault(b =>
                AutomationProperties.GetAutomationId(b) == "provider." + cap);

            async Task Enable(bool accept)
            {
                await Spin(() => FixtureCardControls<CheckBox>().Any(b => b.IsEffectivelyVisible && b.IsEnabled));
                var sw = Assert.Single(FixtureCardControls<CheckBox>(), b => b.IsEffectivelyVisible && b.IsEnabled);
                Assert.False(sw.IsChecked == true);
                Press(sw);
                var review = await Panel();
                string permission = ProviderManifest.Describe(cap);
                Assert.Contains(review.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == permission);
                Assert.Empty(host.StateStore.Get(id).GrantedPermissions);
                ModalAction(review, accept);
                await Spin(() => owner.OwnedWindows.Count == 0 && sw.IsEnabled && (accept ? host.IsRunning(id) && ProviderButton() != null : sw.IsChecked == false));
            }

            async Task<Window> Panel()
            {
                await Spin(() => owner.OwnedWindows.Count != 0);
                return Assert.Single(owner.OwnedWindows);
            }

            void Press(Control control)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                Dispatcher.UIThread.RunJobs();
                control.BringIntoView();
                using var frame = owner.CaptureRenderedFrame();
                var point = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
                var at = control.TranslatePoint(point, owner);
                Assert.True(at.HasValue);
                owner.MouseMove(at.Value);
                owner.MouseDown(at.Value, MouseButton.Left);
                owner.MouseUp(at.Value, MouseButton.Left);
            }
        }
        finally
        {
            foreach (var dialog in owner.OwnedWindows.ToArray()) dialog.Close();
            owner.Close();
            Dlg.Owner = previousOwner;
            I18nCore.CurrentLang = previousLanguage;
            if (host.StateStore.Get(id) != null)
            {
                await Spin(() => !registry.IsBusy(cap));
                registry.Select(cap, null);
                host.Uninstall(id, deleteData: true);
                if (oldProfile == null) File.Delete(profile); else File.WriteAllBytes(profile, oldProfile);
                registry.Reload();
            }
            host.Runtime.Locate = previousLocator;
            host.Runtime.HostFactory = previousFactory;
            PluginHostBridge.Sink = previousSink;
            HttpHandlerHook.Wrap = previousHandler;
            if (oldFile == null) File.Delete(path); else File.WriteAllBytes(path, oldFile);
            Config.Reset();
            Directory.Delete(fixture, true);
        }
    });

    private static string? Name(Button b) => AutomationProperties.GetName(b);

    private static void Click(Window window, string key, bool prefix = false)
    {
        string label = I18nCore.Tr(key);
        var button = Assert.Single(window.GetLogicalDescendants().OfType<Button>(), b => b.IsEffectivelyVisible &&
            (prefix ? Name(b)?.StartsWith(label, StringComparison.Ordinal) == true : Name(b) == label));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void ModalAction(Window window, bool accept)
    {
        var button = Assert.Single(window.GetLogicalDescendants().OfType<Button>(), b => accept ? b.IsDefault : b.IsCancel);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Overview(Window window, params string[] steps)
    {
        var labels = window.GetLogicalDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Text?.Length > 3 && char.IsAsciiDigit(t.Text[0]) && t.Text[1..3] == ". ")
            .Select(t => t.Text).ToArray();
        Assert.Equal(steps.Select((s, i) => $"{i + 1}. {FirstRunPlan.Label(s)}"), labels);
    }

    private static async Task Spin(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready()) await Task.Delay(12, deadline.Token);
    }

    private sealed class NoHttp(Action attempt) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            attempt();
            throw new InvalidOperationException("The synthetic local wizard must not send HTTP.");
        }
    }
}
