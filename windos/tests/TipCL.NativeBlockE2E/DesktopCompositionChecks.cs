using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using TipCL.Core.Plugins;
using TipCL.Pages;
using TipCL.Services;

namespace TipCL.NativeBlockE2E;

/// <summary>Windows STA, opt-in: TipCL.NativeBlockE2E.exe --desktop-composition.
/// This checks actual WPF controls and dispatcher changes, not screenshots.
/// Never show MainWindow: its Loaded handler would start the game services.
/// No sample installation, plugin discovery, live account or persistent home.</summary>
internal static class DesktopCompositionChecks
{
    internal static int Run(Action? checkPage = null)
    {
        string home = Path.Combine(Path.GetTempPath(), "tipcl-desktop-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("TIPCL_HOME", home);
        try
        {
            TipCL.Core.Launcher.Utils.SetRoot(home);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (string file in new[] { "Palette.Light", "Controls" })
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/TipCL;component/Themes/" + file + ".xaml", UriKind.Relative)
                });
            I18n.Init();
            if (checkPage != null)
            {
                checkPage();
                return 0;
            }
            var window = new MainWindow();
            try
            {
                Check(window);
                Require(AppServices.Host == null && !AppServices.Ready && !window.IsLoaded, "no backend or visible window");
                Console.WriteLine("[PASS] ten lazy WPF routes, page replacement and both slots restored");
                return 0;
            }
            finally { window.Close(); }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[FAIL] " + error);
            return 1;
        }
        finally
        {
            try { Directory.Delete(home, true); }
            catch (IOException) { Console.Error.WriteLine("[WARN] temporary test directory in use"); }
        }
    }

    private static void Check(MainWindow window)
    {
        var host = CompositionHost.Current;
        var pages = new Dictionary<string, PageBase>();
        foreach (string id in new[] { "launch", "library", "instance", "account", "ai", "multiplayer",
                                      "settings", "tasks", "download", "plugins" })
        {
            window.Navigate(id, true);
            var current = window.PageInstance(id);
            Require(host.Provider("page." + id) == "tipcl." + id && current?.Id == id &&
                window.CurrentPageId == id && ReferenceEquals(current, window.GetPage(id)), id);
            pages.Add(id, current!);
        }

        void Select(string key, string? provider)
        {
            host.Select(key, provider);
            window.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
        }

        window.Navigate("launch", true);
        var launch = (LaunchPage)pages["launch"];
        var menu = ((Grid)launch.Content).ContextMenu;
        Require(menu != null && menu.Items.Count == 1, "home wallpaper without layout");
        var wallpaper = (MenuItem)menu.Items[0];
        Require(wallpaper.Name == "HomeWallpaper", "home wallpaper command");
        wallpaper.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Require(window.CurrentPageId == "settings" && window.PageInstance("settings") == pages["settings"], "settings route");
        window.Navigate("launch", true);
        using (global::TipCL.Tests.ExtensionScope.Use(typeof(TipCL.Pages.Layout.WidgetRegistry).Assembly))
        {
            var editable = new LaunchPage();
            var commands = ((Grid)editable.Content).ContextMenu.Items.OfType<MenuItem>().ToArray();
            Require(commands.Length == 2 && commands[0].Name == "HomeWallpaper" &&
                Equals(commands[1].Header, I18n.L("编辑组件")), "layout must append, not replace, the wallpaper command");
        }
        Select("page.launch", "tipcl.launch.quick");
        var replacement = window.PageInstance("launch");
        Require(replacement != launch && replacement?.Name == "ProviderPage", "dashboard");
        var escape = Descendants(replacement!).OfType<Button>().Single(b => b.Name == "OpenOriginalPage");
        Require(escape.Focusable && !string.IsNullOrEmpty(AutomationProperties.GetName(escape)), "launch control is accessible");
        Select("page.launch", null);
        Require(ReferenceEquals(window.PageInstance("launch"), launch), "launch page restored");

        // Only raise the host border lifecycle, not the containing window's event.
        void CheckSlot(Border slot, string key, string alternate, string child)
        {
            var original = slot.Child;
            slot.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            try
            {
                Select(key, alternate);
                Require(!ReferenceEquals(slot.Child, original) && Descendants(slot).Any(c => c.Name == child), alternate);
                var reset = Descendants(slot).OfType<Button>().Single(b => b.Name == "ResetDesktopSlot");
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
                Require(ReferenceEquals(slot.Child, original), "restored " + key);
            }
            finally { slot.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); }
        }

        CheckSlot(Field<Border>(launch, "_newsCard"), "slot.launch.news", "tipcl.launch.digest", "OpenSlotCards");
        window.Navigate("download", true);
        var download = (DownloadPage)pages["download"];
        var search = Field<TextBox>(download, "_search");
        search.Text = "local draft";
        var sources = (Border)Field<Grid>(download, "_vanillaTop").Children[0];
        CheckSlot(sources, "slot.download.sources", "tipcl.download.guide", "DownloadSourcePicker");
        Require(ReferenceEquals(window.PageInstance("download"), download) && search.Text == "local draft", "draft restored");
    }

    internal static T Field<T>(object owner, string key) =>
        (T)owner.GetType().GetField(key, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;

    private static IEnumerable<FrameworkElement> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            yield return child;
            foreach (var item in Descendants(child)) yield return item;
        }
    }

    internal static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
