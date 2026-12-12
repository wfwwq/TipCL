using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages;
using TipCL.App.Pages.Launch;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Presentation;
using Kit = TipCL.App.Ui.Ui;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CompactPlayTests
{
    private static T Field<T>(object page, string name) where T : class =>
        (T)page.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static T Named<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetLogicalDescendants().OfType<T>(), c => c.Name == name);

    private static void Render(Window window)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }

    private static void Press(Window window, Control target, PhysicalKey key = PhysicalKey.Space)
    {
        Assert.True(target.IsEffectivelyVisible && target.Focus());
        window.KeyPressQwerty(key, RawInputModifiers.None);
        window.KeyReleaseQwerty(key, RawInputModifiers.None);
        Render(window);
    }

    private static void Toggle(Window window) => Press(window, Named<Button>(window, "SwitchSimpleLayout"));

    // No page activation: don't prepare a peer connection or request game data.
    private static Task Run(Func<Window, ContentControl, Task> verify) => TestApp.RunAsync(async () =>
    {
        using var pack = ExtensionScope.Use(typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly);
        string previous = Utils.ROOT;
        var owner = Dlg.Owner;
        bool motion = Motion.Enabled, dark = Kit.IsDark;
        string home = Directory.CreateTempSubdirectory("tipcl-compact-play-").FullName;
        var window = new Window { Width = 1080, Height = 670 };
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Kit.ApplyTheme(false);
            Motion.Enabled = false;
            Kit.Dyn(window, Window.BackgroundProperty, "B.Canvas");
            var host = new ContentControl();
            var slot = new Border();
            var mark = new TextBlock();
            SimpleLayoutHost.Connect(window);
            SimpleLayoutHost.Bind(slot, "mode-switch", mark);
            var panel = new DockPanel();
            DockPanel.SetDock(slot, Dock.Top);
            panel.Children.Add(slot);
            panel.Children.Add(host);
            window.Content = panel;
            Dlg.Owner = window;
            window.Show();
            await verify(window, host);
        }
        finally
        {
            window.Close();
            Motion.Enabled = motion;
            Kit.ApplyTheme(dark);
            Dlg.Owner = owner;
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, true);
        }
    });

    [Fact]
    public Task LaunchControlsAndEditsRemainInTheirOwnMode() => Run(async (window, host) =>
    {
        var page = new LaunchPage();
        var hero = Assert.IsType<StackPanel>(page.Hero);
        var buttons = Assert.IsType<StackPanel>(hero.Children[3]);
        var full = buttons.Children.ToArray();
        var start = Assert.IsType<Button>(Assert.IsType<Border>(full[0]).Child);
        var label = Assert.IsType<TextBlock>(Assert.IsType<StackPanel>(start.Content).Children[1]);
        var original = (label.FontWeight, AutomationProperties.GetName(start));
        label.Text = "Launch Game"; // ExtraBold Latin glyphs can have zero height with Linux font fallback.
        host.Content = page;
        Render(window);
        void Cards(params string[] ids) => Assert.Equal(ids, page.Blocks!.Editor.State.VisibleIds());
        Cards("hero");
        Assert.True(label.Bounds.Height > 0);
        Assert.Equal(Avalonia.Media.FontWeight.Bold, label.FontWeight);
        Assert.Equal(label.Text, AutomationProperties.GetName(start));
        Assert.Equal(full.Take(2), buttons.Children);
        var tools = Named<WrapPanel>(page, "CompactLaunchTools");
        Assert.Equal(full.Skip(2), tools.Children.Take(full.Length - 2));
        var title = Field<StackPanel>(page, "_titleRow");
        Press(window, title, PhysicalKey.Enter);
        var picker = Field<Popup>(page, "_switchPopup");
        Assert.True(picker.IsOpen);
        picker.IsOpen = false;
        window.Width = 720;
        window.Height = 480;
        Render(window);
        Press(window, full[2]);
        var config = Field<Popup>(page, "_configPopup");
        Assert.True(config.IsOpen);
        foreach (string id in new[] { "_inst", "_ver", "_user" })
            Assert.True(Field<ComboBox>(page, id).IsEffectivelyVisible);
        config.IsOpen = false;
        Render(window);

        var p = title.TranslatePoint(new Point(10, 10), window)!.Value;
        window.MouseMove(p);
        window.MouseDown(p, MouseButton.Left);
        var wait = Stopwatch.StartNew();
        while (hero.IsEffectivelyEnabled && wait.Elapsed < TimeSpan.FromSeconds(3)) await Task.Delay(40);
        window.MouseUp(p, MouseButton.Left);
        Assert.False(hero.IsEffectivelyEnabled);
        Assert.False(picker.IsOpen);
        async Task Manage(string choice)
        {
            Press(window, Named<Button>(page, "ManageHomeCards"));
            var dialog = Assert.Single(window.OwnedWindows);
            Press(dialog, Named<Button>(dialog, choice));
            Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), b => b.IsDefault)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Yield();
            Render(window);
        }
        await Manage("HomeShow_tasks");
        Cards("hero", "tasks");
        Assert.Empty(UiPrefs.Load().GetHomeCards(true));
        Toggle(window); // finish a compact draft while Full is selected
        Press(window, Named<Button>(page, "DoneHomeCards"));
        Cards("hero", "news");
        Assert.Equal(full, buttons.Children);
        Assert.Equal(original, (label.FontWeight, AutomationProperties.GetName(start)));
        Assert.False(title.Focusable);
        Assert.Empty(UiPrefs.Load().GetHomeCards());
        Assert.Contains("tasks", UiPrefs.Load().GetHomeCards(true));
        Toggle(window);
        Cards("hero", "tasks");
        Press(window, Assert.IsType<Grid>(page.Content), PhysicalKey.F2);
        await Manage("ResetHomeCards");
        Press(window, Named<Button>(page, "DoneHomeCards"));
        Cards("hero");
        var prefs = UiPrefs.Load();
        prefs.SetHomeCards(new() { "notes", "-news" });
        prefs.Save();
        Toggle(window);
        Cards("hero", "notes");
        Toggle(window);
        Cards("hero"); // an explicit compact reset no longer inherits Full
        Assert.Equal(new[] { "notes", "-news" }, UiPrefs.Load().GetHomeCards());
    });

    [Fact]
    public Task InvitesAndSecondaryFilesStayReachableAtBothWidths() => Run((window, host) =>
    {
        var page = new MultiplayerPage();
        host.Content = page;
        void State(string state, string error = "", string room = "")
        {
            typeof(MultiplayerPage).GetMethod("Render", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(page, new object[] { PyDict.Of("state", state, "supported", true, "installed", true,
                    "running", true, "room", room, "error_hint", error) });
            Render(window);
        }
        State("missing");
        Assert.True(Named<Grid>(page, "SimpleSessionStatus").IsEffectivelyVisible);
        var grid = Assert.Single(page.GetVisualDescendants().OfType<GridCanvasPanel>());
        Assert.Equal(5, grid.CellOf("state")!.W);
        Assert.Equal(grid.CellOf("state")!.Y, grid.CellOf("actions")!.Y);
        var settings = Named<Button>(page, "CompactNetworkSettings");
        Press(window, settings);
        var card = settings.GetVisualAncestors().OfType<Border>().First();
        Assert.InRange(settings.TranslatePoint(new Point(0, settings.Bounds.Height), card)!.Value.Y, 1, card.Bounds.Height);
        Press(window, settings);
        State("waiting");
        var actions = Field<StackPanel>(page, "_actions");
        Assert.Equal(2, actions.Children.Count);
        Assert.All(actions.Children, c => Assert.True(c.IsEffectivelyVisible));
        var detail = Field<TextBlock>(page, "_detail");
        State("exception", "connection detail");
        Assert.True(detail.IsEffectivelyVisible);
        Assert.Contains("connection detail", detail.Text);
        Press(window, Named<Button>(page, "CompactNetworkInfo"));
        window.Width = 720;
        window.Height = 480;
        State("guest-ok", room: "test-room");
        Assert.Equal(12, grid.CellOf("state")!.W);
        Assert.True(grid.CellOf("actions")!.Y > grid.CellOf("state")!.Y);
        Assert.True(Field<Border>(page, "_roomCard").IsEffectivelyVisible);
        Toggle(window);
        Assert.Equal(12, grid.CellOf("actions")!.W);
        Toggle(window);
        Assert.Equal("test-room", Field<TextBlock>(page, "_room").Text);
        Assert.True(Named<Grid>(page, "SimpleSessionStatus").IsEffectivelyVisible);

        void Secondary(Control view, string name, string toggle, int count)
        {
            host.Content = view;
            Render(window);
            var picker = Field<ComboBox>(view, "_inst");
            var tray = Named<WrapPanel>(view, name);
            Assert.Contains(picker, tray.Children);
            var hidden = tray.Children.Where(c => !c.IsVisible).ToArray();
            Assert.Equal(count, hidden.Length);
            Press(window, Named<Button>(view, toggle));
            Assert.All(hidden, c => Assert.True(c.IsEffectivelyVisible));
            window.Width = 1080;
            Render(window);
            Toggle(window);
            Assert.Same(picker, Field<ComboBox>(view, "_inst"));
            Assert.NotSame(tray, picker.Parent);
            Assert.All(hidden, c => Assert.True(c.IsEffectivelyVisible));
            Toggle(window);
            window.Width = 720;
        }
        Secondary(new ServersView(), "CompactServers", "CompactServerFiles", 2);
        Secondary(new PlaytimeView(), "CompactTimeRange", "CompactStatsOptions", 1);
        return Task.CompletedTask;
    });
}
