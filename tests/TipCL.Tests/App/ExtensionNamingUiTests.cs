using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Plugins;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class ExtensionNamingUiTests
{
    [Theory]
    [InlineData("zh_CN", "扩展系统", "扩展")]
    [InlineData("en", "Extension System", "Extensions")]
    public void ShellStillResolvesLegacyRouteAndDistinguishesMods(string lang, string title, string tab) =>
        TestApp.Run(() =>
        {
            using var packs = ExtensionPacks.UseForTests();
            string previous = I18nCore.CurrentLang;
            try
            {
                I18nCore.CurrentLang = lang;
                var page = new PluginsPage();
                Assert.Equal("plugins", page.PageId);
                Assert.Equal(title, page.PageTitle);
                Assert.Equal(tab, ShellTabs.Label("plugins"));
                Assert.Equal("plugin", FileKinds.Plugin);
                Assert.NotEqual(FileKinds.Label(FileKinds.Mod), FileKinds.Label(FileKinds.Plugin));
            }
            finally
            {
                I18nCore.CurrentLang = previous;
            }
        });
}
