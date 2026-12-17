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
                Config.CONFIG.Set("shared_libraries", false);
                Config.CONFIG.Set("shared_assets", true);
                var page = new SettingsPage();
                T Field<T>(string name) => (T)typeof(SettingsPage)
                    .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;

                await page.RefreshAsync();
                Assert.Equal(Config.CONFIG.instances_dir, Field<TextBox>("_gameDir").Text);
                Assert.False(Field<CheckBox>("_multi").IsChecked);
                Assert.False(Field<CheckBox>("_shareLib").IsChecked);
                Assert.True(Field<CheckBox>("_shareAssets").IsChecked);
                Field<CheckBox>("_shareLib").IsChecked = true;
                Field<CheckBox>("_shareAssets").IsChecked = false;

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
                var game = Path.Combine(home, "game");
                Assert.Equal(Path.Combine(home, "shared", "libraries"), saved.LibrariesDir(game));
                Assert.Equal(Path.Combine(game, "assets"), saved.AssetsDir(game));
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

    [Fact]
    public async Task LegacyShareFlagsMigrateWithoutOverridingExplicitCanonicalSettings()
    {
        string previous = Utils.ROOT;
        var home = Directory.CreateTempSubdirectory("tipcl-storage-");
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            File.WriteAllText(Config.CONFIG_FILE, """
                {"share_libraries": true, "share_assets": true, "shared_assets": false, "unrelated": "keep"}
                """);
            Assert.Equal(true, Config.CONFIG.Get("shared_libraries"));
            Assert.Equal(false, Config.CONFIG.Get("share_assets"));
            Assert.Equal(false, Config.CONFIG.Get("shared_assets"));
            await InProcessApi.Instance.CallAsync<PyDict>("save_settings", new { data = new { share_assets = true } });
            Config.Reset();
            Assert.Equal(true, Config.CONFIG.Get("shared_libraries"));
            Assert.Equal(true, Config.CONFIG.Get("shared_assets"));
            Assert.Equal("keep", Config.CONFIG.Get("unrelated"));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
            home.Delete(true);
        }
    }
}
