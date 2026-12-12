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
