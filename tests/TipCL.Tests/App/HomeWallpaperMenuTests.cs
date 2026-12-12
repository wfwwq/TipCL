using System.Diagnostics;
using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Launch;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Settings;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class HomeWallpaperMenuTests
{
    private static T Field<T>(object page, string name) where T : class =>
        (T)page.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

    private static void Tick()
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void HomeWallpaperIsIndependentOfLayout(bool layout, bool wallpaper, bool compact) => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var profile = new LayoutStoreDir("home-wallpaper");
        var assemblies = new List<Assembly>();
        if (layout) assemblies.Add(typeof(global::TipCL.Extensions.LayoutPack).Assembly);
        if (wallpaper) assemblies.Add(typeof(DynamicWallpaperPack).Assembly);
        if (compact) assemblies.Add(typeof(global::TipCL.Extensions.SimpleLayoutFeature).Assembly);
        using var packs = ExtensionScope.Use(assemblies.ToArray());
        var previous = SynchronizationContext.Current;
        var owner = Dlg.Owner;
        var theme = (TipCL.App.Ui.Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground);
        var original = Utils.ROOT;
        bool motion = Motion.Enabled;
        MainWindow? window = null;
        ContextMenu? menu = null;
        using var opened = MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((m, _) => menu = m);
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Utils.SetRoot(profile.Dir);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Config.CONFIG.Set("auto_check_update", false);
            if (!layout && !compact && !wallpaper)
            {
                var prefs = UiPrefs.Load();
                prefs.SetHomeCards(new() { "-news", "notes" });
                prefs.Save();
            }
            Motion.Enabled = false;
            LayoutShellHooks.Detach();
            window = new MainWindow { Width = compact ? 720 : 1080, Height = compact ? 480 : 670 };
            window.Show();
            Tick();
            var launch = Assert.IsType<LaunchPage>(window.CurrentPage);
            var root = Assert.IsType<Grid>(launch.Content);
            Assert.Equal(compact, SimpleLayoutHost.IsCompact(root));

            void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPressQwerty(key, modifiers);
                window.KeyReleaseQwerty(key, modifiers);
                Tick();
            }

            void Right(Control target, Point offset)
            {
                menu?.Close();
                Tick();
                menu = null;
                var point = target.TranslatePoint(offset, window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Right);
                window.MouseUp(point, MouseButton.Right);
                Tick();
            }

            MenuItem Command()
            {
                Assert.True(menu?.IsOpen, "Missing home context menu.");
                var commands = menu!.Items.OfType<MenuItem>().ToArray();
                Assert.Equal(layout, commands.Length > 1);
                return Assert.Single(commands, item => item.Name == "HomeWallpaper");
            }

            var blank = new Point(8, root.Bounds.Height - 12);
            Right(root, blank);
            Command();
            Right(Field<Control>(launch, "_titleRow"), new Point(6, 6));
            Command();
            Assert.Null(Field<Popup>(launch, "_switchPopup"));
            if (!compact)
            {
                var gear = Field<Control>(launch, "_configPill");
                Right(gear, new Point(8, 8));
                Command();
                Assert.Null(Field<Popup>(launch, "_configPopup"));
                gear.ContextMenu = new ContextMenu { Items = { new MenuItem { Header = "Local" } } };
                Right(gear, new Point(8, 8));
                Assert.Same(gear.ContextMenu, menu);
                menu!.Close();
                gear.ContextMenu = null;
            }
            if (!layout && !compact && !wallpaper)
            {
                var notes = Field<TextBox>(launch, "_notes");
                notes.BringIntoView();
                Tick();
                Right(notes, new Point(8, 8));
                Assert.DoesNotContain(menu?.Items.OfType<MenuItem>() ?? Array.Empty<MenuItem>(), i => i.Name == "HomeWallpaper");
                Assert.True(notes.Focus());
                Key(PhysicalKey.F10, RawInputModifiers.Shift);
                Assert.DoesNotContain(menu?.Items.OfType<MenuItem>() ?? Array.Empty<MenuItem>(), i => i.Name == "HomeWallpaper");
            }
            menu?.Close();
            menu = null;
            Tick();
            Assert.True(root.Focus());
            Key(PhysicalKey.F10, RawInputModifiers.Shift);
            var shortcut = Command();
            if (!shortcut.IsFocused) Key(PhysicalKey.ArrowDown);
            Assert.True(shortcut.IsFocused);
            Key(PhysicalKey.Enter);
            var settings = Assert.IsType<SettingsPage>(window.CurrentPage);
            var wait = Stopwatch.StartNew();
            while (!settings.IsEnabled && wait.Elapsed < TimeSpan.FromSeconds(5)) { Tick(); Thread.Sleep(10); }
            Tick();
            var path = Field<TextBox>(settings, "_bgPath");
            Assert.True(path.IsEffectivelyVisible && path.IsEnabled);
            bool HasDynamic() => settings.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text is "动态壁纸" or "Dynamic wallpaper");
            Assert.Equal(wallpaper, HasDynamic());
            if (compact)
                Assert.Single(settings.GetVisualDescendants().OfType<Expander>(), e =>
                    e.Name == "SimpleSettingsGroup" && e.IsExpanded);
            if (wallpaper && !layout)
            {
                using (ExtensionScope.Use(assemblies.Where(a => a != typeof(DynamicWallpaperPack).Assembly).ToArray()))
                {
                    TimedWallpaper.RefreshDynamic();
                    Tick();
                    Assert.False(HasDynamic());
                }
                TimedWallpaper.RefreshDynamic();
                Tick();
                Assert.True(HasDynamic());
            }

            if (!wallpaper) settings.SelectSection(3, "network");
            window.Navigate("launch", instant: true);
            Tick();
            Assert.Same(launch, window.CurrentPage);
            if (!layout)
            {
                Assert.True(root.Focus());
                Key(PhysicalKey.F2);
                Assert.Contains(root.Children, item => item.Name == "HomeCardTools");
                Right(root, blank);
                Assert.Null(menu);
                Key(PhysicalKey.Escape);
                Assert.DoesNotContain(root.Children, item => item.Name == "HomeCardTools");
            }
            else
            {
                launch.Blocks!.EnterEdit();
                Tick();
                Assert.True(launch.Blocks.IsEditing);
                Right(root, blank);
                Assert.True(menu?.IsOpen);
                Assert.DoesNotContain(menu!.Items.OfType<MenuItem>(), i => i.Name == "HomeWallpaper");
                menu.Close();
                launch.Blocks.Editor.ExitEdit();
                Tick();
            }
            Right(root, blank);
            var item = Command();
            menu!.Close();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Tick();
            Assert.Same(settings, window.CurrentPage);
            Assert.True(path.IsEffectivelyVisible);
        }
        finally
        {
            menu?.Close();
            window?.Close();
            LayoutShellHooks.Detach();
            Tick();
            Dlg.Owner = owner;
            Motion.Enabled = motion;
            Utils.SetRoot(original);
            Config.Reset();
            TipCL.App.Ui.Ui.ApplyTheme(theme.IsDark);
            ThemeService.Apply(theme.CurrentColor, theme.CurrentBackground);
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    });
}
