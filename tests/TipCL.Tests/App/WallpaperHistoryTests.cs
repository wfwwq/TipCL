using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TipCL.App.Common;
using TipCL.App.Pages.Settings;
using TipCL.Core;
using TipCL.Core.Launcher;
using Ui = TipCL.App.Ui.Ui;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class WallpaperHistoryTests
{
    [Fact]
    public Task ExistingSettingsSaveAndUndoKeepPairedWallpaperHistory() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        const string redPng = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEElEQVR4nGN4pqEBRAwQCgAk7gTZtD5IKgAAAABJRU5ErkJggg==";
        const string bluePng = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEElEQVR4nGOQs3kGRAwQCgAf7gUBNWb4YgAAAABJRU5ErkJggg==";
        string previousRoot = Utils.ROOT;
        Assert.Equal(TestWriteGuard.IsolationRoot, previousRoot);
        // The first static SettingsPage access must use the module initializer's owned suite root.
        const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
        Type settings = typeof(SettingsPage);
        var extras = settings.GetField("_extras", PrivateStatic)!;
        var fpsState = typeof(FpsOverlay).GetField("_state", PrivateStatic)!;
        var callbacks = typeof(ThemeService).GetField(nameof(ThemeService.VisualsChanged), PrivateStatic)!;
        var app = Application.Current!;
        var appearance = SnapshotAppearance();
        var resources = app.Resources.ToArray();
        var dictionaries = app.Resources.MergedDictionaries.ToArray();
        var home = Directory.CreateDirectory(Path.Combine(previousRoot, $"wallpaper-history-{Guid.NewGuid():N}"));
        Action? appearanceCallback = null;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            File.WriteAllText(Config.CONFIG_FILE, PyJson.Dumps(Config.DEFAULT_CONFIG));
            // An accidental full refresh would apply these different settings to the shared app.
            Config.CONFIG.Set("ui_dark", !Ui.IsDark);
            Config.CONFIG.Set("theme_color", ThemeService.CurrentColor == "#9F671D" ? "#3262AB" : "#9F671D");
            Config.CONFIG.Set("ui_bg_preset", ThemeService.CurrentBackground == "mist" ? "warm" : "mist");
            Config.CONFIG.Set("ui_show_fps", !(appearance.Fps is true));
            Config.CONFIG.Save();
            string pictures = Directory.CreateDirectory(Path.Combine(home.FullName, "rotation")).FullName;
            string red = Path.Combine(pictures, "red.png");
            string blue = Path.Combine(home.FullName, "blue.png");
            byte[] redBytes = Convert.FromBase64String(redPng), blueBytes = Convert.FromBase64String(bluePng);
            File.WriteAllBytes(red, redBytes);
            File.WriteAllBytes(blue, blueBytes);
            // Older imported selections need not be trimmed; the UI compares their normalized drafts only.
            string storedBlue = " " + blue + " ", storedRed = " " + red + " ", storedFolder = " " + pictures + " ";
            var api = InProcessApi.Instance;

            await api.CallAsync<object>("save_settings",
                new { data = new { ui_background = storedRed, ui_background_folder = storedFolder, ui_background_interval = 17 } });
            await api.CallAsync<object>("save_settings",
                new { data = new { ui_background_folder = storedFolder, ui_background_interval = 31 } });
            Assert.Equal(new[] { "" }, Config.BackgroundHistory().images.Select(Py.S));
            await api.CallAsync<object>("save_settings",
                new { data = new { ui_background = storedBlue, ui_background_folder = "" } });
            var history = Config.BackgroundHistory();
            Assert.Equal(new[] { "", storedRed }, history.images.Select(Py.S));
            Assert.Equal(new[] { "", storedFolder }, history.folders.Select(Py.S));

            // Exercise the detached production controls and only hydrate their saved wallpaper fields.
            // Attaching or refreshing the full page also replays global appearance and FPS preferences.
            var page = new SettingsPage();
            appearanceCallback = settings.GetMethod("SyncAppearanceControls", PrivateInstance)!.CreateDelegate<Action>(page);
            ThemeService.VisualsChanged -= appearanceCallback;
            var undo = Field<Button>("_bgUndo");
            var image = Field<TextBox>("_bgPath");
            var folder = Field<TextBox>("_bgFolder");
            var unrelated = Field<TextBox>("_homePath");
            var persisted = await api.CallAsync<LauncherConfig>("get_settings");
            Assert.NotNull(persisted);
            image.Text = Py.S(persisted.Get("ui_background"));
            folder.Text = Py.S(persisted.Get("ui_background_folder"));
            settings.GetMethod("RememberSaved", PrivateInstance)!.Invoke(page,
                new object[] { PyDict.Of("ui_background", image.Text.Trim(), "ui_background_folder", folder.Text.Trim()) });
            settings.GetMethod("SyncWallpaperInfo", PrivateInstance)!.Invoke(page, null);
            settings.GetField("_loaded", PrivateInstance)!.SetValue(page, true);
            Assert.True(undo.IsVisible && undo.IsEnabled);
            Assert.Equal(storedBlue, image.Text);
            Assert.Equal("", folder.Text);
            unrelated.Text = "Keep this independent draft";

            image.Text = red;
            byte[] before = File.ReadAllBytes(Config.CONFIG_FILE);
            ClickUndo();
            Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal(red, image.Text); // An unsaved wallpaper draft is not an undo target.
            image.Text = storedBlue;

            Config.CONFIG.Set("ui_background", red); // An explicit external write while the form still shows blue.
            Config.CONFIG.Save();
            byte[] externalChange = File.ReadAllBytes(Config.CONFIG_FILE);
            ClickUndo();
            Assert.Equal(externalChange, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal(storedBlue, image.Text);
            Config.CONFIG.Set("ui_background", storedBlue);
            Config.CONFIG.Save();

            ClickUndo();
            Assert.Equal(storedRed, image.Text);
            Assert.Equal(storedFolder, folder.Text);
            Assert.Equal("Keep this independent draft", unrelated.Text);
            Assert.Equal(31L, Config.CONFIG.Get("ui_background_interval"));
            Assert.Equal("", Config.CONFIG.Get("custom_homepage"));
            Assert.Equal(redBytes, File.ReadAllBytes(red));
            Assert.Equal(blueBytes, File.ReadAllBytes(blue));
            Assert.True(undo.IsEnabled);

            // Assert the restored pair and next undo persisted beyond the in-memory store.
            Config.Reset();
            Assert.Equal(storedRed, Config.CONFIG.Get("ui_background"));
            Assert.Equal(storedFolder, Config.CONFIG.Get("ui_background_folder"));
            Assert.Equal(new[] { "" }, Config.BackgroundHistory().images.Select(Py.S));
            ClickUndo();
            Assert.Equal("", image.Text);
            Assert.Equal("", folder.Text);
            Assert.False(undo.IsEnabled);
            Assert.Empty(Config.BackgroundHistory().images);
            byte[] exhausted = File.ReadAllBytes(Config.CONFIG_FILE);
            ClickUndo();
            Assert.Equal(exhausted, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal("Keep this independent draft", unrelated.Text);
            Assert.Equal(appearance, SnapshotAppearance());
            Assert.Equal(resources, app.Resources.ToArray());
            Assert.Equal(dictionaries, app.Resources.MergedDictionaries.ToArray());

            void ClickUndo() => undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            T Field<T>(string name) => (T)settings.GetField(name, PrivateInstance)!.GetValue(page)!;
        }
        finally
        {
            if (appearanceCallback != null) ThemeService.VisualsChanged -= appearanceCallback;
            Utils.SetRoot(previousRoot);
            Config.Reset();
            home.Delete(recursive: true);
        }

        (bool Dark, string Color, string Background, object? Fps, string Extras, object? Callbacks, object? Variant)
            SnapshotAppearance() => (Ui.IsDark, ThemeService.CurrentColor, ThemeService.CurrentBackground,
                fpsState.GetValue(null), JsonSerializer.Serialize(extras.GetValue(null)), callbacks.GetValue(null),
                app.RequestedThemeVariant);
    });
}
