using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class PluginConfigChoiceTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("retired")]
    public void SavingAnotherFieldDoesNotSelectAnEnumUntilTheUserChooses(string? previous) => TestApp.Run(() =>
    {
        string home = Directory.CreateTempSubdirectory("tipcl-config-choice-").FullName;
        var dirs = new PluginDirs(home);
        var store = new PluginStateStore(dirs.StateFile);
        using var network = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent("""{"schema":1,"plugins":[]}""") });
        var panel = new StackPanel();
        var window = new Window { Content = panel };
        try
        {
            var dir = Directory.CreateDirectory(dirs.PluginDir("sample")).FullName;
            File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), """
                {"id":"sample","version":"1.0.0","runtime":"node","main":"main.js",
                 "config":{"mode":{"type":"string","enum":["calm","loud"]},"title":{"type":"string"}}}
                """);
            store.Update("sample", rec => { rec.Enabled = false; if (previous != null) rec.Config["mode"] = previous; });
            var page = new PluginsPage(dirs, store, ExtensionPacks.Store);
            var info = new PluginInfo { Id = "sample" };
            void Fill() => page.FillAutoForm(info, panel);
            void Save() => Assert.Single(panel.GetLogicalDescendants().OfType<Button>(),
                    b => AutomationProperties.GetName(b) == I18nCore.Tr("保存"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Show();
            Fill();
            Assert.Single(panel.GetLogicalDescendants().OfType<TextBox>()).Text = "Edited";
            Save();
            var stored = new PluginStateStore(dirs.StateFile).Get("sample");
            Assert.Equal("Edited", stored.Config["title"]);
            Assert.Equal(previous != null, stored.Config.ContainsKey("mode"));
            Assert.Equal(previous, stored.Config.Get("mode"));
            Fill();
            var choice = Assert.Single(panel.GetLogicalDescendants().OfType<ComboBox>());
            Assert.Equal(-1, choice.SelectedIndex);
            choice.SelectedIndex = 0;
            Save();
            Assert.Equal("calm", new PluginStateStore(dirs.StateFile).Get("sample").Config["mode"]);
        }
        finally
        {
            window.Close();
            Directory.Delete(home, true);
        }
    });
}
