using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Launch;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class HomeCardTests
{
    [Fact]
    public Task CardActionsSurviveRestartAndResetOnlyTheHomeCards() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string previous = Utils.ROOT;
        var owner = Dlg.Owner;
        string home = Directory.CreateTempSubdirectory("tipcl-home-cards-").FullName;
        var window = new Window { Width = 720, Height = 480 };
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("homepage_mode", "blank");
            Config.CONFIG.Set("ui_notes", "preserve me");
            var prefs = UiPrefs.Load();
            prefs.SetExpanded("lib:fabric", true);
            prefs.Save();

            var page = new LaunchPage();
            var hero = page.Hero;
            window.Content = page;
            Dlg.Owner = window;
            window.Show();
            static T Named<T>(Control root, string name) where T : Control =>
                Assert.Single(root.GetLogicalDescendants().OfType<T>(), c => c.Name == name);
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Window Open()
            {
                var button = Named<Button>(page, "AdjustHomeCards");
                Assert.True(button.Focusable && button.IsEffectivelyVisible && button.Focus());
                Assert.InRange(button.TranslatePoint(default, window)!.Value.Y, 0, 48);
                Click(button);
                return Assert.Single(window.OwnedWindows);
            }
            static void Toggle(Window dialog, string id)
            {
                var b = Named<CheckBox>(dialog, "HomeShow_" + id);
                b.IsChecked = b.IsChecked != true;
                Click(b);
            }
            static async Task Finish(Window dialog, bool apply)
            {
                Click(Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(), b => apply ? b.IsDefault : b.IsCancel));
                await Task.Yield();
            }

            var dialog = Open();
            Toggle(dialog, "tasks");
            Click(Named<Button>(dialog, "HomeUp_tasks"));
            await Finish(dialog, true);
            Assert.Equal(new[] { "hero", "tasks", "news" }, page.Blocks!.Editor.State.VisibleIds());
            Assert.True(Named<Button>(page, "AdjustHomeCards").IsFocused);
            Assert.Same(hero, page.Hero);

            Config.Reset();
            window.Width = 1200;
            window.Content = page = new LaunchPage();
            window.UpdateLayout();
            Assert.Equal(new[] { "hero", "tasks", "news" }, page.Blocks!.Editor.State.VisibleIds());
            dialog = Open();
            Toggle(dialog, "news");
            Toggle(dialog, "tasks");
            await Finish(dialog, true);
            Assert.Equal(new[] { "hero" }, page.Blocks!.Editor.State.VisibleIds());
            dialog = Open();
            Click(Named<Button>(dialog, "ResetHomeCards"));
            await Finish(dialog, false);
            Assert.Equal(new[] { "hero" }, page.Blocks!.Editor.State.VisibleIds());
            dialog = Open();
            Click(Named<Button>(dialog, "ResetHomeCards"));
            await Finish(dialog, true);
            Assert.Equal(new[] { "hero", "news" }, page.Blocks!.Editor.State.VisibleIds());
            Config.Reset();
            Assert.Empty(UiPrefs.Load().GetHomeCards());
            Assert.True(UiPrefs.Load().GetExpanded("lib:fabric", false));
            Assert.Equal("preserve me", Config.CONFIG.Get("ui_notes"));
        }
        finally
        {
            window.Close();
            Dlg.Owner = owner;
            Utils.SetRoot(previous);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });
}
