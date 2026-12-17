using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Common;
using TipCL.App.Pages.Feedback;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection("TipCL 真机交互回归")]
public sealed class FirstRunImportTests
{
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

    [Fact]
    public Task QuickSetupRequiresAPresetClickAndRevokingAnOpenWizardDoesNotSave() => TestApp.RunAsync(async () =>
    {
        using var packs = ExtensionScope.Use();
        string home = Directory.CreateTempSubdirectory("tipcl-quick-setup-").FullName;
        string originalHome = Utils.ROOT;
        Window? previousOwner = Dlg.Owner;
        var owner = new Window { Width = 900, Height = 650 };
        try
        {
            Utils.SetRoot(home);
            Config.Reset();
            string game = Path.Combine(home, "existing-choice");
            Config.CONFIG.Set("instances_dir", game);
            Config.CONFIG.Set("first_run", true);
            Config.CONFIG.Set("download_source", "official");
            Config.CONFIG.Set("default_memory_mb", 3072L);
            Config.CONFIG.Set("ai_model", "retained");
            Config.CONFIG.Save();
            var before = File.ReadAllBytes(Config.CONFIG_FILE);
            var host = new CompositionHost(Path.Combine(home, "composition.json"));
            using var scope = CompositionHost.UseForTests(host);
            using var defaults = new DefaultServiceBundle(host);
            using var plugins = new PluginHost(new PluginDirs(home));
            const string id = "rule-first-run";
            ReviewedPlan.Install(plugins, host, id, FirstRunPlan.Capability, ReviewedPlan.Package(home, id));
            Dlg.Owner = owner;
            owner.Show();
            Window Panel() => Assert.Single(owner.OwnedWindows);
            void Click(string text)
            {
                var button = Assert.Single(Panel().GetLogicalDescendants().OfType<Button>(),
                    b => b.IsEffectivelyVisible && AutomationProperties.GetName(b)?.StartsWith(I18nCore.Tr(text)) == true);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            var first = FirstRunWizard.MaybeShowAsync();
            Click("下一步");
            Assert.DoesNotContain(Panel().GetLogicalDescendants().OfType<TextBox>(), box => box.Text == game);
            var memory = Assert.Single(Panel().GetLogicalDescendants().OfType<Slider>());
            Assert.Equal(3072, memory.Value);
            Click("6144 MB");
            Assert.Equal(6144, memory.Value);
            Click("下一步");
            Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
            Click("开始使用");
            await first.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(6144L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            Assert.Equal("mods", Config.CONFIG.Get("default_isolation"));
            Assert.Equal("official", Config.CONFIG.Get("download_source"));
            Assert.Equal("retained", Config.CONFIG.Get("ai_model"));
            Assert.False(Py.Truthy(Config.CONFIG.Get("first_run")));
            await FirstRunWizard.MaybeShowAsync();
            Assert.Empty(owner.OwnedWindows);

            var repeat = FirstRunWizard.ShowAsync();
            Click("下一步");
            Click("2048 MB");
            Click("下一步");
            Assert.Contains(Panel().GetLogicalDescendants().OfType<TextBox>(),
                box => box.IsEffectivelyVisible && box.Text == game);
            Click("下一步");
            Assert.Contains(Panel().GetLogicalDescendants().OfType<Button>(),
                b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == I18nCore.Tr("查找已有游戏"));
            var saved = File.ReadAllBytes(Config.CONFIG_FILE);
            plugins.SetEnabled(id, false);
            await repeat.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(owner.OwnedWindows);
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal(6144L, Py.Int(Config.CONFIG.Get("default_memory_mb")));
            Assert.False(Directory.Exists(game));
        }
        finally
        {
            owner.Close();
            Dlg.Owner = previousOwner;
            Utils.SetRoot(originalHome);
            Config.Reset();
            Directory.Delete(home, true);
        }
    });
}
