using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.App.Shell;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;
using Ui = TipCL.App.Ui.Ui;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class S06ThemeIngressTests
{
    [Fact]
    public Task TitlebarThemeSaveKeepsDraftAndAllowsPackToRenderLive() => TestApp.RunAsync(async () =>
    {
        using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var packs = ExtensionScope.Use();
        using var composition = CompositionHost.UseForTests(new CompositionHost());
        string previous = Utils.ROOT;
        using var home = new TempAppearanceHome();
        var theme = (Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground, Motion.UserEnabled);
        MainWindow? window = null;
        try
        {
            Utils.SetRoot(home.Path);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("ui_dark", true);
            Config.CONFIG.Set("theme_color", ThemeService.DefaultAccent);
            Config.CONFIG.Save();
            const string name = "Fixture dark palette";
            string dir = Directory.CreateDirectory(Path.Combine(home.Path, "themes")).FullName;
            Utils.WriteJson(Path.Combine(dir, name + ".json"),
                PyDict.Of("name", name, "theme_color", "#AE5938", "ui_dark", true));
            Motion.Enabled = false;
            window = new MainWindow { Width = 1120, Height = 820 };
            window.Show();
            Tick();
            Assert.True(Assert.IsAssignableFrom<Control>(window.CurrentPage!.Content).Focus());
            Key(window, PhysicalKey.Comma, RawInputModifiers.Control);
            var page = Assert.IsType<SettingsPage>(window.CurrentPage);
            var list = Field<ComboBox>(page, "_themePack");
            await Until(() => list.SelectedItem is string value && value == name);
            var dark = Field<CheckBox>(page, "_dark");
            Assert.True(dark.IsChecked);
            Press(Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "ThemeBtn"));
            await Until(() => !Py.Truthy(new LauncherConfig().Get("ui_dark")));
            Assert.False(dark.IsChecked);
            Assert.False(window.IsDark);

            var width = Field<TextBox>(page, "_w");
            string? original = width.Text;
            width.BringIntoView();
            Assert.True(width.Focus());
            Key(window, PhysicalKey.A, RawInputModifiers.Control);
            window.KeyTextInput("936");
            Key(window, PhysicalKey.F5);
            Assert.Equal("936", width.Text);
            Assert.Equal(original, Py.S(Py.Lst(new LauncherConfig().Get("default_resolution"))[0]));
            Key(window, PhysicalKey.A, RawInputModifiers.Control);
            window.KeyTextInput(original!);

            Press(Assert.Single(page.GetVisualDescendants().OfType<Button>(), b =>
                b.Content is TextBlock label && label.Text == I18nCore.Tr("加载")));
            await Until(() => Py.Truthy(new LauncherConfig().Get("ui_dark")));
            await Until(() => window.IsDark && dark.IsChecked == true && ThemeService.CurrentColor == "#AE5938");
            Assert.Equal(Color.Parse("#AE5938"), Assert.IsAssignableFrom<ISolidColorBrush>(Ui.Res("B.Accent")).Color);
        }
        finally
        {
            window?.Close();
            Tick();
            DesktopPages.Shutdown();
            Utils.SetRoot(previous);
            Config.Reset();
            Motion.Enabled = theme.UserEnabled;
            Ui.ApplyTheme(theme.IsDark);
            ThemeService.Apply(theme.CurrentColor, theme.CurrentBackground);
        }
    });

    private sealed class TempAppearanceHome : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("tipcl-s06-theme-ingress-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner)!;
    private static void Press(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Tick(); }
    private static void Key(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Tick();
    }
    private static void Tick()
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Dispatcher.UIThread.RunJobs();
    }
    private static async Task Until(Func<bool> ready)
    {
        for (int i = 0; i < 220 && !ready(); i++) { Tick(); await Task.Delay(15); }
        Assert.True(ready());
    }
}
