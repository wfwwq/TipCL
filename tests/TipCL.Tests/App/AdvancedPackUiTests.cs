using System.Linq;
using Avalonia.LogicalTree;
using TipCL.App.Pages.Ai;
using TipCL.App.Pages.Plugins;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Sync;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

public class AdvancedPackUiTests
{
    [Fact]
    public void SettingsAndBadgesFollowTheVerifiedModuleList() => TestApp.Run(() =>
    {
        using (ExtensionScope.Use())
        {
            var settings = new SettingsPage();
            Assert.Empty(settings.GetLogicalDescendants().OfType<McpSettings>());
            Assert.Empty(settings.GetLogicalDescendants().OfType<PhoneSyncSettings>());
            Assert.Empty(new AiPage().GetLogicalDescendants().OfType<McpBadge>());
        }
        using (ExtensionScope.Use(typeof(PhoneClient).Assembly, typeof(McpServer).Assembly, typeof(ModDevOps).Assembly))
        {
            var settings = new SettingsPage();
            Assert.Single(settings.GetLogicalDescendants().OfType<McpSettings>());
            Assert.Single(settings.GetLogicalDescendants().OfType<PhoneSyncSettings>());
            Assert.Single(new AiPage().GetLogicalDescendants().OfType<McpBadge>());
            Assert.NotNull(AdvancedExtensions.Create<IDeveloperPanel>(ExtensionPacks.DevTools,
                "TipCL.App.Pages.Plugins.DeveloperPanel", new PluginsPage()));
            Assert.False(McpServer.Running);
        }
    });
}
