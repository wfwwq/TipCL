using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
using Runtime = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LinkedPluginConfigTests
{
    [Fact]
    public void LinkedConfigurationUsesItsSourceAndDoesNotStartTheExtension() => TestApp.Run(() =>
    {
        string id = "linked-config-" + Guid.NewGuid().ToString("N");
        string source = Directory.CreateTempSubdirectory("tipcl-linked-config-").FullName;
        var host = Runtime.Host;
        using var none = ExtensionScope.Use();
        using var network = TestNetworkIsolation.Fake(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent("""{"schema":1,"plugins":[]}""") });
        var page = new PluginsPage();
        var panel = new StackPanel();
        var window = new Window { Content = panel };
        try
        {
            File.WriteAllText(Path.Combine(source, PluginManifest.FileName), $$$"""
                {"id":"{{{id}}}","version":"1.0.0","runtime":"node","main":"main.js",
                 "config":{"title":{"type":"string","default":"Linked value"}}
                 }
                """);
            using (ExtensionScope.Use(typeof(TipCL.Core.Launcher.Ai.ModDevOps).Assembly))
            {
                host.Installer.LinkDev(source);
                Assert.False(Directory.Exists(host.Dirs.PluginDir(id)));
                window.Show();
                page.FillAutoForm(new PluginInfo { Id = id }, panel);
                var controls = panel.GetLogicalDescendants().ToArray();
                var input = Assert.Single(controls.OfType<TextBox>());
                Assert.Equal("Linked value", input.Text);
                input.Text = "Edited";
                var save = Assert.Single(controls.OfType<Button>(),
                    button => AutomationProperties.GetName(button) == I18nCore.Tr("保存"));
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var persisted = new PluginStateStore(host.Dirs.StateFile).Get(id);
                Assert.Equal("Edited", persisted.Config["title"]);
                Assert.False(persisted.Enabled);
                Assert.True(persisted.RequiresConsent);
                Assert.False(host.IsRunning(id));
            }
            page.FillAutoForm(new PluginInfo { Id = id }, panel);
            Assert.Empty(panel.GetLogicalDescendants().OfType<TextBox>());
        }
        finally
        {
            window.Close();
            if (host.StateStore.Get(id) != null) host.Installer.Uninstall(id, false);
            Directory.Delete(source, true);
        }
    });
}
