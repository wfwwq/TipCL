using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Feedback;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class FirstRunImportTests
{
    [Fact]
    public Task StartupAndSettingsShareOneWizardAndCanReopenAfterItCloses() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-single-wizard-").FullName;
        string originalHome = Utils.ROOT;
        var oldOwner = Dlg.Owner;
        var owner = new Window();
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Config.CONFIG.Set("first_run", true);
            Dlg.Owner = owner;
            var view = new FeedbackView();
            owner.Content = view;
            owner.Show();
            var startup = FirstRunWizard.MaybeShowAsync();
            var original = Assert.Single(owner.OwnedWindows);
            static Button Find(Control parent, string name) => Assert.Single(parent.GetLogicalDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr(name));
            Find(view, "重新运行向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Same(original, Assert.Single(owner.OwnedWindows));
            Find(original, "跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await startup.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(owner.OwnedWindows);
            var again = FirstRunWizard.ShowAsync();
            var fresh = Assert.Single(owner.OwnedWindows);
            Assert.NotSame(original, fresh);
            Find(fresh, "跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await again.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(owner.OwnedWindows);
        }
        finally
        {
            owner.Close();
            Dlg.Owner = oldOwner;
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public Task ReopenedWizardTranslatesSourceAndIsolationChoicesAndKeepsTheirValues() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-wizard-labels-").FullName;
        string oldHome = Utils.ROOT, oldLanguage = I18nCore.CurrentLang;
        var oldOwner = Dlg.Owner;
        var owner = new Window();
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            Dlg.Owner = owner;
            owner.Show();
            async Task Visit(string language, bool finish)
            {
                I18nCore.SetLanguage(language);
                var wizard = FirstRunWizard.ShowAsync();
                var panel = Assert.Single(owner.OwnedWindows);
                Button Find(string name) => Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                    b => AutomationProperties.GetName(b) == I18nCore.Tr(name));
                var next = Find("下一步");
                void Advance() => next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ComboBox CurrentCombo() => Assert.Single(panel.GetLogicalDescendants().OfType<ComboBox>(),
                    c => c.IsEffectivelyVisible);
                Advance();
                var source = CurrentCombo();
                if (language == "en")
                {
                    Assert.Equal(new[] { "Auto (BMCLAPI when official is slow)", "Official only", "BMCLAPI only" },
                        source.Items.Cast<string>().ToArray());
                    source.SelectedIndex = 2;
                }
                else Assert.Contains("仅官方", source.Items.Cast<string>());
                Advance();
                var isolation = CurrentCombo();
                if (language == "en")
                {
                    Assert.Equal(new[] { "Fully isolated (recommended)", "Isolate mods and config", "Isolate worlds", "Not isolated" },
                        isolation.Items.Cast<string>().ToArray());
                    isolation.SelectedIndex = 1;
                }
                else Assert.Contains("隔离存档", isolation.Items.Cast<string>());
                if (finish)
                {
                    Advance(); Advance(); Advance(); Advance();
                }
                else Find("跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await wizard.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Empty(owner.OwnedWindows);
            }

            await Visit("zh_CN", false);
            await Visit("en", true);
            var saved = new LauncherConfig();
            Assert.Equal("bmclapi", Py.S(saved.Get("download_source")));
            Assert.Equal("mods", Py.S(saved.Get("default_isolation")));
            await Visit("zh_CN", false);
        }
        finally
        {
            owner.Close();
            Dlg.Owner = oldOwner;
            Utils.SetRoot(oldHome);
            Config.Reset();
            I18nCore.CurrentLang = oldLanguage;
            Directory.Delete(home, recursive: true);
        }
    });

    [Fact]
    public Task ImportStepIsVisibleAndCanBeSkippedWithoutImporting() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-first-run-").FullName;
        string originalHome = Utils.ROOT;
        Window? previousOwner = Dlg.Owner;
        var owner = new Window { Width = 900, Height = 650 };
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            string game = Path.Combine(home, "custom-game");
            Config.CONFIG.Set("instances_dir", game);
            Config.CONFIG.Set("first_run", true);
            Dlg.Owner = owner;
            owner.Show();
            var wizard = FirstRunWizard.ShowAsync();
            var panel = Assert.Single(owner.OwnedWindows);
            Button Find(string key) => Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                b => AutomationProperties.GetName(b) == I18nCore.Tr(key));
            void Advance() => Find("下一步").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Advance();
            Assert.Contains(panel.GetLogicalDescendants().OfType<TextBox>(),
                box => box.IsEffectivelyVisible && box.Text == game);
            Advance();
            Advance();
            Assert.True(Find("查找已有游戏").IsEffectivelyVisible);
            Find("跳过向导").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await wizard.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Empty(owner.OwnedWindows);
            Assert.Equal(game, Config.CONFIG.instances_dir);
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
            Assert.False(Directory.Exists(game));
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previousOwner;
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, recursive: true);
        }
    });
}
