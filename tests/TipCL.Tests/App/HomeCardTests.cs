using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using Kit = TipCL.App.Ui.Ui;
using TipCL.App.Pages.Launch;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class HomeCardTests
{
    private static T Named<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), c => c.Name == name);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Key(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Render(Window window)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }

    [Fact]
    public Task CardActionsSurviveRestartAndResetOnlyTheHomeCards() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string previous = Utils.ROOT;
        var owner = Dlg.Owner;
        bool motion = Motion.Enabled;
        bool dark = Kit.IsDark;
        string home = Directory.CreateTempSubdirectory("tipcl-home-cards-").FullName;
        var window = new Window { Width = 720, Height = 480 };
        try
        {
            Kit.ApplyTheme(false);
            Kit.Dyn(window, Window.BackgroundProperty, "B.Canvas");
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("ui_notes", "preserve me");
            var prefs = UiPrefs.Load();
            prefs.SetExpanded("lib:fabric", true);
            prefs.Save();

            Motion.Enabled = false;
            var page = new LaunchPage();
            var hero = page.Hero;
            window.Content = page;
            Dlg.Owner = window;
            window.Show();
            Grid Root() => Assert.IsType<Grid>(page.Content);
            void Edit()
            {
                Assert.DoesNotContain(page.GetLogicalDescendants().OfType<Button>(), b => b.Name == "AdjustHomeCards");
                Assert.True(Root().Focus());
                Key(window, PhysicalKey.F2);
                Assert.True(Named<Button>(page, "DoneHomeCards").IsFocused);
                Assert.False(hero!.IsEffectivelyEnabled);
            }
            Window Open()
            {
                Click(Named<Button>(page, "ManageHomeCards"));
                return Assert.Single(window.OwnedWindows);
            }
            static void Toggle(Window dialog, string id)
            {
                var b = Named<CheckBox>(dialog, "HomeShow_" + id);
                b.IsChecked = b.IsChecked != true;
                Click(b);
            }
            static async Task Finish(Window dialog, bool apply)
            {
                Click(Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), b => apply ? b.IsDefault : b.IsCancel));
                await Task.Yield();
            }
            void Done()
            {
                Click(Named<Button>(page, "DoneHomeCards"));
                Assert.True(Root().IsFocused);
                Assert.True(hero!.IsEffectivelyEnabled);
            }

            Edit();
            Assert.Null(Named<Grid>(page, "HomeCard_news").RenderTransform);
            var dialog = Open();
            Toggle(dialog, "tasks");
            Click(Named<Button>(dialog, "HomeUp_tasks"));
            await Finish(dialog, true);
            Assert.Equal(new[] { "hero", "tasks", "news" }, page.Blocks!.Editor.State.VisibleIds());
            Assert.Empty(UiPrefs.Load().GetHomeCards()); // edits are still a draft
            Render(window);
            Done();
            Assert.Same(hero, page.Hero);

            Config.Reset();
            Config.CONFIG.Set("ui_motion", false); // saved preference before Settings initializes Motion
            Motion.Enabled = true;
            window.Width = 1200;
            window.Content = page = new LaunchPage();
            hero = page.Hero;
            window.UpdateLayout();
            Assert.Equal(new[] { "hero", "tasks", "news" }, page.Blocks!.Editor.State.VisibleIds());
            Edit();
            Assert.Null(Named<Grid>(page, "HomeCard_news").RenderTransform);
            Click(Named<Button>(page, "RemoveHomeCard_news"));
            Click(Named<Button>(page, "RemoveHomeCard_tasks"));
            Done();
            Assert.Equal(new[] { "hero" }, page.Blocks!.Editor.State.VisibleIds());
            Edit(); // always possible, even with the last optional card removed
            dialog = Open();
            Click(Named<Button>(dialog, "ResetHomeCards"));
            await Finish(dialog, false);
            Assert.Equal(new[] { "hero" }, page.Blocks!.Editor.State.VisibleIds());
            dialog = Open();
            Toggle(dialog, "tasks");
            await Finish(dialog, true);
            Assert.Equal(new[] { "hero", "tasks" }, page.Blocks!.Editor.State.VisibleIds());
            Key(window, PhysicalKey.Escape);
            Assert.Equal(new[] { "hero" }, page.Blocks!.Editor.State.VisibleIds());
            Edit();
            dialog = Open();
            Click(Named<Button>(dialog, "ResetHomeCards"));
            await Finish(dialog, true);
            Done();
            Assert.Equal(new[] { "hero", "news" }, page.Blocks!.Editor.State.VisibleIds());
            Config.Reset();
            Assert.Empty(UiPrefs.Load().GetHomeCards());
            Assert.True(UiPrefs.Load().GetExpanded("lib:fabric", false));
            Assert.Equal("preserve me", Config.CONFIG.Get("ui_notes"));
        }
        finally
        {
            window.Close();
            Motion.Enabled = motion;
            Kit.ApplyTheme(dark);
            Dlg.Owner = owner;
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public Task OpenNewsPopupTracksReviewedSummariesAndRestoresUnchangedCacheOnDisable() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string previous = Utils.ROOT, cache = News.CachePathOverride;
        bool motion = Motion.Enabled;
        bool dark = Kit.IsDark;
        var home = Directory.CreateTempSubdirectory("tipcl-open-news-");
        var window = new Window { Width = 1060, Height = 640 };
        int requests = 0;
        using var offline = TestNetworkIsolation.Fake(req =>
        {
            if (req.RequestUri?.Host == "launchercontent.mojang.com") Interlocked.Increment(ref requests);
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        });
        try
        {
            Kit.ApplyTheme(false);
            Motion.Enabled = false;
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "news");
            News.CachePathOverride = Path.Combine(home.FullName, "feed.json");
            static object Row(string title, string version) => PyDict.Of("title", title, "version", version, "body", "");
            string[] titles = { "first title", "second for same version", "next version", "older version" };
            Utils.WriteJson(News.CACHE, Py.L(Row(titles[0], "one"), Row(titles[1], "ONE"), Row(titles[2], "two"), Row(titles[3], "three")));
            var before = File.ReadAllBytes(News.CACHE);

            var host = new CompositionHost(Path.Combine(home.FullName, "composition.json"));
            using var scope = CompositionHost.UseForTests(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            var page = new LaunchPage(); // constructs the normal desktop service bundle
            window.Content = page;
            window.Show();
            Render(window);
            var card = Named<Grid>(page, "HomeCard_news");
            IEnumerable<TextBlock> Labels(Control c) => c.GetLogicalDescendants().OfType<TextBlock>();
            static async Task Until(Func<bool> ready)
            {
                var wait = Stopwatch.StartNew();
                while (!ready() && wait.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(20);
                Assert.True(ready());
            }

            ReviewedPlan.Install(plugins, host, "rule-news", "service.news", ReviewedPlan.Package(home.FullName, "rule-news"));
            // Drain the slot's queued rebind under this fixture's AsyncLocal composition scope.
            Dispatcher.UIThread.RunJobs();
            await Until(() => Labels(card).Any(t => t.Text == titles[0]));
            var ticker = Labels(card).Single(t => t.Text == titles[0]);
            Render(window);
            var hit = ticker.TranslatePoint(new Point(ticker.Bounds.Width / 2, ticker.Bounds.Height / 2), window)!.Value;
            window.MouseMove(hit);
            window.MouseDown(hit, MouseButton.Left);
            window.MouseUp(hit, MouseButton.Left);
            var popup = Assert.Single(page.GetLogicalDescendants().OfType<Popup>(), p => p.IsOpen);
            string[] Displayed() => Labels(popup.Child!).Select(t => t.Text ?? "").Where(t => titles.Contains(t)).ToArray();
            Assert.True(popup.IsOpen);
            await Until(() => Displayed().SequenceEqual(new[] { titles[0], titles[2] }));
            plugins.SetEnabled("rule-news", false);
            Dispatcher.UIThread.RunJobs();
            await Until(() => Displayed().SequenceEqual(titles));
            Assert.True(popup.IsOpen);
            Assert.Equal(0, requests);
            Assert.Equal(before, File.ReadAllBytes(News.CACHE));
            popup.IsOpen = false;
        }
        finally
        {
            window.Close();
            Motion.Enabled = motion;
            Kit.ApplyTheme(dark);
            News.CachePathOverride = cache;
            Utils.SetRoot(previous);
            Config.Reset();
            home.Delete(true);
        }
    });

    [Fact]
    public Task OnlyAStationaryHoldEditsAndItsReleaseCannotOpenNews() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string previous = Utils.ROOT;
        bool motion = Motion.Enabled;
        bool dark = Kit.IsDark;
        string home = Directory.CreateTempSubdirectory("tipcl-home-hold-").FullName;
        var window = new Window { Width = 1060, Height = 640 };
        try
        {
            Kit.ApplyTheme(false);
            Kit.Dyn(window, Window.BackgroundProperty, "B.Canvas");
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Motion.Enabled = true;
            var page = new LaunchPage();
            window.Content = page;
            window.Show();
            Render(window);
            var news = Named<Grid>(page, "HomeCard_news");
            bool Editing() => page.GetLogicalDescendants().OfType<Button>().Any(b => b.Name == "DoneHomeCards");
            int releases = 0;
            IPointer? pressed = null;
            news.Children[0].AddHandler(InputElement.PointerPressedEvent, (_, e) => pressed = e.Pointer,
                RoutingStrategies.Tunnel);
            news.Children[0].AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
            {
                releases++;
                e.Handled = true; // count a normal news activation without fetching anything
            }, RoutingStrategies.Tunnel);
            var tag = news.GetLogicalDescendants().OfType<TextBlock>().First(t => !string.IsNullOrEmpty(t.Text));
            var point = tag.TranslatePoint(new Point(tag.Bounds.Width / 2, tag.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, releases);
            Assert.False(Editing());
            var other = point + new Vector(22, 0);
            window.MouseMove(other);
            window.MouseDown(other, MouseButton.Left);
            window.MouseMove(point, RawInputModifiers.LeftMouseButton);
            await Task.Delay(660);
            Assert.False(Editing());
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, releases); // dragging a card should not activate its contents
            pressed = null;
            window.MouseDown(point, MouseButton.Left);
            Assert.NotNull(pressed);
            pressed.Capture(page); // a different control takes ownership of the gesture
            await Task.Delay(660);
            Assert.False(Editing());
            Assert.Same(page, pressed.Captured);
            window.MouseUp(point, MouseButton.Left);
            window.MouseDown(point, MouseButton.Left);
            var wait = Stopwatch.StartNew();
            while (!Editing() && wait.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(40);
            Assert.True(Editing());
            window.MouseUp(point, MouseButton.Left);
            Assert.Equal(1, releases);
            Assert.IsType<RotateTransform>(news.RenderTransform);
            Render(window);
            var remove = Named<Button>(page, "RemoveHomeCard_news");
            Assert.True(remove.Focusable);
            Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(remove)));
            var corner = remove.TranslatePoint(default, news)!.Value;
            Assert.InRange(corner.X, news.Bounds.Width - remove.Bounds.Width - 6, news.Bounds.Width);
            Assert.InRange(corner.Y, 0, 6);
            var hit = remove.TranslatePoint(new Point(15, 15), window)!.Value;
            Assert.InRange(hit.Y, 15, window.Bounds.Height - 15);
            window.MouseMove(hit);
            window.MouseDown(hit, MouseButton.Left);
            window.MouseUp(hit, MouseButton.Left);
            Assert.Equal(new[] { "hero" }, page.Blocks!.Editor.State.VisibleIds());
            window.Content = null;
            Assert.False(Editing());
            Assert.Null(news.RenderTransform);
            Assert.Equal(new[] { "hero", "news" }, page.Blocks!.Editor.State.VisibleIds());
            Assert.Empty(UiPrefs.Load().GetHomeCards());
            window.Content = page;
            window.Height = 480;
            Render(window);
            Assert.InRange(news.TranslatePoint(default, window)!.Value.Y, 0,
                window.Bounds.Height - news.Bounds.Height);
            Assert.True(news.Children[0].IsEffectivelyEnabled);
        }
        finally
        {
            window.Close();
            Motion.Enabled = motion;
            Kit.ApplyTheme(dark);
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, true);
        }
    });
}
