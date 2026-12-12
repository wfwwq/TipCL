using System.Reflection;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;
using Ui = TipCL.App.Ui.Ui;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class SettingsRefreshTests
{
    [Fact]
    public Task PendingEditsSurviveRefreshAndDoNotOverwriteAnotherPagesChanges() =>
        TestApp.RunAsync(async () =>
        {
            using var packs = ExtensionScope.Use();
            string home = Directory.CreateTempSubdirectory("tipcl-settings-ui-").FullName;
            string originalHome = Utils.ROOT;
            bool dark = Ui.IsDark;
            string accent = ThemeService.CurrentColor, background = ThemeService.CurrentBackground;
            try
            {
                Utils.SetRoot(home);
                Config.Reset();
                Config.CONFIG.Set("default_memory_mb", 4096);
                Config.CONFIG.Set("allow_multi_instance", false);
                var page = new SettingsPage();
                T Field<T>(string name) => (T)typeof(SettingsPage)
                    .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

                await page.RefreshAsync();
                Assert.Equal(Config.CONFIG.instances_dir, Field<TextBox>("_gameDir").Text);
                Assert.False(Field<CheckBox>("_multi").IsChecked);

                // The launch page updates memory after Settings loaded, while this page edits a different key.
                Config.CONFIG.Set("default_memory_mb", 8192);
                Field<CheckBox>("_multi").IsChecked = true;
                await page.RefreshAsync();
                Assert.True(Field<CheckBox>("_multi").IsChecked);

                page.ShellDetach();
                for (int i = 0; i < 200 && Field<bool>("_saving"); ++i) await Task.Delay(10);
                Assert.False(Field<bool>("_saving"));
                var saved = new LauncherConfig();
                Assert.True(Py.Truthy(saved.Get("allow_multi_instance")));
                Assert.Equal(8192L, Py.Int(saved.Get("default_memory_mb")));
                await page.RefreshAsync();
                Assert.Equal(8192, Field<Slider>("_mem").Value);
            }
            finally
            {
                Utils.SetRoot(originalHome);
                Config.Reset();
                Ui.ApplyTheme(dark);
                ThemeService.Apply(accent, background);
                Directory.Delete(home, recursive: true);
            }
        });
}
