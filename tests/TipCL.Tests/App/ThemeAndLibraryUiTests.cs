using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Library;
using TipCL.App.Pages.Plugins;
using TipCL.App.Shell;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using Ui = TipCL.App.Ui.Ui;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class ThemeAndLibraryUiTests
{
    private static Color Brush(string key) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(Ui.Res(key)).Color;

    [Fact]
    public void StartupRestoresAccentAndBackgroundAcrossBothPalettes() => TestApp.Run(() =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-ui-theme-").FullName;
        string originalHome = Utils.ROOT;
        bool dark = Ui.IsDark, animations = Motion.UserEnabled;
        string accent = ThemeService.CurrentColor, background = ThemeService.CurrentBackground;
        MainWindow? window = null;
        try
        {
            File.WriteAllText(Path.Combine(home, "config.json"),
                """{"ui_dark":false,"ui_motion":false,"theme_color":"#AE5938","ui_bg_preset":"mist"}""");
            Utils.SetRoot(home);
            Config.Reset();
            Motion.Enabled = true;
            window = new MainWindow();
            Assert.False(Motion.UserEnabled);
            Assert.Equal("#AE5938", ThemeService.CurrentColor);
            Assert.Equal("mist", ThemeService.CurrentBackground);
            Assert.Equal(Color.Parse("#AE5938"), Brush("B.Accent"));

            var app = Application.Current!;
            var fluent = Assert.Single(app.Styles.OfType<FluentTheme>());
            foreach (bool isDark in new[] { false, true, false })
            {
                window.SetDark(isDark);
                var variant = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
                Assert.Equal(variant, app.RequestedThemeVariant);
                Assert.Equal(Color.Parse(isDark ? "#14181D" : "#EDF1F6"), Brush("B.Canvas"));
                Assert.Equal(Brush("B.Accent"), Brush("SliderThumbBackground"));
                Assert.Equal(Brush("B.Accent"), fluent.Palettes[variant].Accent);
                Assert.True(ThemeService.ContrastRatio(Brush("B.AccentStrong"), Brush("B.OnAccentStrong")) >= 4.5);
            }
            ThemeService.Apply(ThemeService.DefaultAccent);
            Assert.Equal(Color.Parse("#2E9B6B"), Brush("B.Accent"));
            Assert.Equal(Color.Parse("#F5F5F5"), Brush("B.Canvas"));
            window.SetDark(true);
            Assert.Equal(Color.Parse("#3FB07C"), Brush("B.Accent"));
            Assert.Equal(Color.Parse("#161616"), Brush("B.Canvas"));
        }
        finally
        {
            window?.Close();
            Utils.SetRoot(originalHome);
            Config.Reset();
            Motion.Enabled = animations;
            Ui.ApplyTheme(dark);
            ThemeService.Apply(accent, background);
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public void NarrowLibraryKeepsActionsAndImportReachableWithoutExtensions() => TestApp.Run(() =>
    {
        using var packs = ExtensionScope.Use();
        var window = new Window { Width = 720, Height = 434, Content = new LibraryPage() };
        try
        {
            window.Show();
            window.UpdateLayout();
            var controls = window.GetVisualDescendants().ToList();
            var toolbar = Assert.Single(controls.OfType<WrapPanel>(), p => p.Name == "LibraryToolbar");
            Assert.Equal(PluginSlots.LibraryToolbar, Assert.Single(toolbar.Children.OfType<PluginSlotHost>()).Slot);
            Assert.Single(toolbar.Children.OfType<Button>(), b => b.Name == "OpenSaveManager");
            Assert.Equal(3, toolbar.Children.OfType<Button>().Count());
            foreach (Button action in toolbar.Children.OfType<Button>())
            {
                Assert.True(action.IsEffectivelyVisible && action.Bounds.Width > 0);
                Assert.InRange(action.Bounds.Right, 0, toolbar.Bounds.Width + 1);
            }

            var label = Assert.Single(controls.OfType<TextBlock>(), t => t.Text == I18nCore.Tr("导入整合包"));
            var import = label.GetVisualAncestors().OfType<Button>().First();
            import.BringIntoView();
            window.UpdateLayout();
            Assert.True(import.IsEffectivelyEnabled && import.IsEffectivelyVisible);
            var point = import.TranslatePoint(default, window)!.Value;
            Assert.InRange(point.Y, 0, window.ClientSize.Height - import.Bounds.Height + 1);
        }
        finally
        {
            window.Close();
        }
    });
}
