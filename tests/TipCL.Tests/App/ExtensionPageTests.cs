using Avalonia.Controls;
using Avalonia.VisualTree;
using TipCL.App.Pages.Layout;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class ExtensionPageTests
{
    [Fact]
    public void LegacyLauncherBridgeCanOnlyReadActiveCapabilities()
    {
        using var packs = ExtensionPacks.UseForTests();
        var bridge = new PluginLauncherBackend(new RecordingApi());
        Assert.True(PluginHostApi.IsLauncherMethod("extension_capabilities"));
        Assert.Empty(Py.ListOr(bridge.Call("extension_capabilities", new PyDict())));
        Assert.False(bridge.Supports("extensions_install"));
        Assert.False(bridge.Supports("extensions_enable"));
    }

    [Fact]
    public void OfficialTabOpensOnCleanLaunchAndBlockedDevLinksReturnToIt() => TestApp.Run(() =>
    {
        using var packs = ExtensionPacks.UseForTests();
        string previous = I18nCore.CurrentLang;
        I18nCore.CurrentLang = "zh_CN";
        var window = new Window { Width = 1060, Height = 740 };
        try
        {
            Assert.Equal("扩展", ShellTabs.Label("plugins"));
            var page = new PluginsPage();
            window.Content = page;
            window.Show();
            void AssertCards()
            {
                window.UpdateLayout();
                var labels = page.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                Assert.Contains("官方扩展", labels);
                foreach (var pack in ExtensionPacks.Store.Catalog) Assert.Contains(pack.Name, labels);
            }
            AssertCards();
            page.ShowTab("installed");
            page.ShowTab("dev");
            AssertCards();
        }
        finally
        {
            window.Close();
            I18nCore.CurrentLang = previous;
        }
    });
}
