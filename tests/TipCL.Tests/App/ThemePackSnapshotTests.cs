using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;
using Ui = TipCL.App.Ui.Ui;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class ThemePackSnapshotTests
{
    [Fact]
    public Task SaveThemeUsesCurrentPreferencesWithoutReplayingThePicker() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        using var offline = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(HttpStatusCode.BadRequest));
        var home = Directory.CreateTempSubdirectory("tipcl-theme-snapshot-");
        string original = Utils.ROOT;
        bool dark = Ui.IsDark, motion = Motion.UserEnabled;
        string color = ThemeService.CurrentColor, background = ThemeService.CurrentBackground;
        var oldDialogOwner = Dlg.Owner;
        var oldToastOwner = ToastHost.Owner;
        var window = new Window { Width = 980, Height = 620 };
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            await InProcessApi.Instance.CallAsync<object>("save_settings",
                new { data = new { window_mode = "window", ui_bg_preset = "default", download_threads = 5 } });
            var host = new CompositionHost();
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home.FullName));
            bool publisher = AppearancePlan.Current(host).Available;
            if (!publisher)
                ReviewedPlan.Install(plugins, host, "rule-appearance", AppearancePlan.Capability,
                    ReviewedPlan.Package(home.FullName, "rule-appearance"));
            var page = new SettingsPage();
            T Field<T>(string name) => (T)typeof(SettingsPage).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            var picker = Field<ComboBox>("_themePack");
            window.Content = page;
            Dlg.Owner = window;
            ToastHost.Owner = window;
            window.Show();
            await Wait(() => page.IsEnabled && Field<bool>("_loaded") &&
                ReferenceEquals(Field<AppearancePlan?>("_listedAppearance"), AppearancePlan.Current(host)), "appearance picker ready");

            // A second verified Settings consumer may change a confirmed preference while this picker is open.
            Assert.Equal(0, Field<ComboBox>("_win").SelectedIndex);
            await InProcessApi.Instance.CallAsync<object>("save_settings",
                new { data = new { window_mode = "maximize", ui_bg_preset = "mist" } });
            Assert.Equal(0, Field<ComboBox>("_win").SelectedIndex);
            string configPath = Config.CONFIG_FILE;
            byte[] confirmed = File.ReadAllBytes(configPath);
            string themeDir = Path.Combine(home.FullName, "themes");
            var save = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr("保存为主题包"));

            async Task AnswerName(string name, bool accept)
            {
                Click(save);
                await Wait(() => window.OwnedWindows.Count > 0, "theme name dialog");
                var dialog = Assert.Single(window.OwnedWindows);
                var content = dialog.GetVisualDescendants().ToArray();
                Assert.Single(content.OfType<TextBox>()).Text = name;
                Click(Assert.Single(content.OfType<Button>(),
                    b => b.Content as string == I18nCore.Tr(accept ? "确定" : "取消")));
                await Wait(() => window.OwnedWindows.Count == 0, "theme name dialog closed");
            }

            await AnswerName("Cancel", false);
            Assert.False(File.Exists(Path.Combine(themeDir, "Cancel.json")));
            Assert.Equal(confirmed, File.ReadAllBytes(configPath));

            await AnswerName("Snapshot", true);
            await Wait(() => picker.SelectedItem as string == "Snapshot", "saved theme selected");
            var saved = Assert.IsType<PyDict>(Utils.ReadJson(Path.Combine(themeDir, "Snapshot.json")));
            Assert.True(saved.Get("ui_bg_preset") as string == "mist" &&
                Config.CONFIG.Get("ui_bg_preset") as string == "mist",
                $"Expected confirmed mist in theme and config; got {saved.Get("ui_bg_preset")} and {Config.CONFIG.Get("ui_bg_preset")}.");
            if (publisher) Assert.Equal("maximize", saved.Get("window_mode"));
            else Assert.False(saved.ContainsKey("window_mode"));
            Assert.False(saved.ContainsKey("download_threads"));
            Assert.Equal(confirmed, File.ReadAllBytes(configPath));

            string blocked = Path.Combine(themeDir, "Blocked.json");
            Directory.CreateDirectory(blocked);
            await AnswerName("Blocked", true);
            await Wait(() => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text == I18nCore.Tr("保存失败")), "theme write failure shown");
            Assert.True(Directory.Exists(blocked));
            Assert.Equal("Snapshot", Assert.Single(picker.Items.Cast<string>()));
            Assert.Equal(confirmed, File.ReadAllBytes(configPath));

            var preset = Field<ComboBox>("_bg");
            preset.SelectedIndex = 1;
            Click(save); // An active autosave owns the draft, not the theme action.
            Assert.Empty(window.OwnedWindows);
            await Wait(() => Config.CONFIG.Get("ui_bg_preset") as string == "eye", "ordinary appearance edit saved");
            await Wait(() => !Field<bool>("_saving"), "ordinary save settled");
            byte[] edited = File.ReadAllBytes(configPath);
            await AnswerName("After edit", true);
            await Wait(() => picker.SelectedItem as string == "After edit", "theme saved after ordinary edit");
            var afterEdit = Assert.IsType<PyDict>(Utils.ReadJson(Path.Combine(themeDir, "After edit.json")));
            Assert.Equal("eye", afterEdit.Get("ui_bg_preset"));
            Assert.Equal(edited, File.ReadAllBytes(configPath));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
            Dlg.Owner = oldDialogOwner;
            ToastHost.Owner = oldToastOwner;
            Utils.SetRoot(original);
            Config.Reset();
            Motion.Enabled = motion;
            Ui.ApplyTheme(dark);
            ThemeService.Apply(color, background);
            home.Delete(recursive: true);
        }
    });

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Wait(Func<bool> ready, string context)
    {
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(20);
        Assert.True(ready(), context);
    }
}
