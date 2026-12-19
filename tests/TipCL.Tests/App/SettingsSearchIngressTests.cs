using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class SettingsSearchIngressTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ShellShortcutFocusesAvailableSearchAfterOpeningSettings(bool compact, bool unavailable) => TestApp.Run(() =>
    {
        using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var packs = ExtensionScope.Use(compact
            ? new[] { typeof(TipCL.Extensions.SimpleLayoutFeature).Assembly }
            : Array.Empty<Assembly>());
        string home = Directory.CreateTempSubdirectory("tipcl-settings-keyboard-").FullName;
        string root = Utils.ROOT;
        var context = SynchronizationContext.Current;
        bool motion = Motion.Enabled;
        var theme = (TipCL.App.Ui.Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground);
        string profile = Path.Combine(home, "composition.json");
        if (unavailable)
            File.WriteAllText(profile, """{"schema":1,"layers":[{"id":"custom","select":{"service.settings.search":"community.missing-search"}}]}""");
        var host = new CompositionHost(profile);
        using var scope = CompositionHost.UseForTests(host);
        MainWindow? window = null;
        var otherWindow = new Window();
        Dlg.PanelHandle? otherPanel = null;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext(Dispatcher.UIThread, DispatcherPriority.Normal));
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("first_run", false);
            Config.CONFIG.Set("auto_check_update", false);
            Config.CONFIG.Save();
            byte[] before = File.ReadAllBytes(Config.CONFIG_FILE);
            Motion.Enabled = false;
            // Another window's open panel must not suppress search in this one.
            otherWindow.Show();
            otherPanel = Dlg.OpenPanel("Unrelated fixture", new Border(), owner: otherWindow);
            window = new MainWindow { Width = compact ? 720 : 1080, Height = compact ? 480 : 670 };
            window.Show();
            Tick();
            var launch = Assert.IsAssignableFrom<Control>(window.CurrentPage!.Content);
            Assert.True(launch.Focus());
            Press(PhysicalKey.F, RawInputModifiers.Control);
            Assert.Equal("launch", window.CurrentPageId);
            Assert.True(launch.IsKeyboardFocusWithin);

            Press(PhysicalKey.Comma, RawInputModifiers.Control);
            var settings = Assert.IsType<SettingsPage>(window.CurrentPage);
            var loaded = typeof(SettingsPage).GetField("_loaded", BindingFlags.Instance | BindingFlags.NonPublic)!;
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Tick();
                return settings.IsEnabled && (bool)loaded.GetValue(settings)!;
            }, TimeSpan.FromSeconds(6)), "Settings must be fully loaded before testing the shortcut.");
            var search = Assert.Single(settings.GetVisualDescendants().OfType<TextBox>(), b => b.Name == "SettingsSearch");
            Assert.Equal(!unavailable, search.IsEffectivelyVisible);
            Assert.False(settings.IsKeyboardFocusWithin);
            Assert.True(Dlg.AnyOpen);
            Assert.Empty(window.OwnedWindows);
            Press(PhysicalKey.F, RawInputModifiers.Control);
            Assert.Equal(!unavailable, search.IsKeyboardFocusWithin);
            if (!unavailable)
            {
                window.KeyTextInput("proxy");
                Tick();
                Press(PhysicalKey.ArrowDown);
                var results = Assert.Single(settings.GetVisualDescendants().OfType<ScrollViewer>(), v => v.Name == "SettingsSearchResults");
                Assert.Single(results.GetVisualDescendants().OfType<Button>(), b => b.IsKeyboardFocusWithin);
                Press(PhysicalKey.Enter);
                Assert.Equal(3, settings.SelectedSettingsTab);
                Assert.False(results.IsVisible);
                var proxy = (CheckBox)typeof(SettingsPage).GetField("_proxy", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(settings)!;
                Assert.True(proxy.IsKeyboardFocusWithin);
            }
            Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal(unavailable, host.Pending.Contains(SettingsSearchPlan.Capability));

            void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPressQwerty(key, modifiers);
                window.KeyReleaseQwerty(key, modifiers);
                Tick();
            }
        }
        finally
        {
            window?.Close();
            otherPanel?.Close();
            otherWindow.Close();
            Tick();
            DesktopPages.Shutdown();
            Motion.Enabled = motion;
            Utils.SetRoot(root);
            Config.Reset();
            TipCL.App.Ui.Ui.ApplyTheme(theme.IsDark);
            ThemeService.Apply(theme.CurrentColor, theme.CurrentBackground);
            SynchronizationContext.SetSynchronizationContext(context);
            Directory.Delete(home, recursive: true);
        }
    });

    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }
}
