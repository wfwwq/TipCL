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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedPreferencesDoNotChangeTheLiveValueAndCanBeRetried(bool gameRoot)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-checked-prefs-").FullName;
        string originalHome = Utils.ROOT;
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            var api = new InProcessApi();
            string key = gameRoot ? "instances_dir" : "custom_homepage";
            const string old = "previous";
            string next = Path.Combine(home, "selected");
            Config.CONFIG.Set(key, old);
            Config.CONFIG.Save();
            string file = Config.CONFIG_FILE;
            File.Move(file, file + ".saved");
            Directory.CreateDirectory(file);
            Task<object?> Submit() => gameRoot
                ? api.CallAsync<object>("set_game_dir", new { path = next })
                : api.CallAsync<object>("save_settings", new { data = PyDict.Of(key, next) });
            long revision = Config.CONFIG.revision;
            Assert.NotNull(await Record.ExceptionAsync(Submit));
            Assert.Equal(old, Py.S(Config.CONFIG.Get(key)));
            Assert.Equal(revision, Config.CONFIG.revision);
            Directory.Delete(file);
            File.Move(file + ".saved", file);
            await Submit();
            Assert.Equal(next, Py.S(Config.CONFIG.Get(key)));
            Assert.Equal(next, Py.S(new LauncherConfig().Get(key)));
        }
        finally
        {
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public Task RejectedGameDirectoryRemainsEditableAndDoesNotReportAutosaved() =>
        TestApp.RunAsync(async () =>
        {
            using var packs = ExtensionScope.Use();
            string home = Directory.CreateTempSubdirectory("tipcl-game-root-ui-").FullName;
            string originalHome = Utils.ROOT;
            try
            {
                Utils.SetRoot(home);
                Config.Reset();
                var page = new SettingsPage();
                await page.RefreshAsync();
                T Field<T>(string name) => (T)typeof(SettingsPage)
                    .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
                Task Save() => (Task)typeof(SettingsPage)
                    .GetMethod("AutoSaveAsync", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null)!;
                string before = Config.CONFIG.instances_dir;
                var box = Field<TextBox>("_gameDir");
                var state = Field<TextBlock>("_saveState");
                string invalid = Path.Combine(home, "a-file");
                File.WriteAllText(invalid, "");
                box.Text = invalid;
                Assert.NotNull(await Record.ExceptionAsync(Save));
                Assert.Equal(I18nCore.Tr("保存失败"), state.Text);
                Assert.Equal(invalid, box.Text);
                Assert.Equal(before, Config.CONFIG.instances_dir);
                string valid = Path.Combine(home, "new-games");
                box.Text = valid;
                await Save();
                Assert.Equal(I18nCore.Tr("已自动保存"), state.Text);
                Assert.Equal(valid, new LauncherConfig().instances_dir);
            }
            finally
            {
                Utils.SetRoot(originalHome);
                Config.Reset();
                Directory.Delete(home, recursive: true);
            }
        });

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
