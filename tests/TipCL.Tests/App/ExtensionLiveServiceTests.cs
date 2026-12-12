using Avalonia.Controls;
using TipCL.App.Pages.Settings;
using TipCL.Core.Plugins;
using TipCL.ExtensionUi;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class ExtensionLiveServiceTests
{
    [Theory]
    [InlineData(ExtensionPacks.Mcp)]
    [InlineData(ExtensionPacks.PhoneSync)]
    public void IdleSettingsRebindInPlaceAndDoNotOpenAPortOrPair(string id) => TestApp.Run(() =>
    {
        using var off = ExtensionPacks.UseForTests();
        var shell = new StackPanel();
        var unrelated = new TextBox { Text = "keep unsaved edits" };
        var slot = new ServiceSlot(id, () => id == ExtensionPacks.Mcp ? new McpSettings() : new PhoneSyncSettings());
        shell.Children.Add(unrelated);
        shell.Children.Add(slot);
        Assert.Null(slot.Child);
        Assert.False(slot.IsVisible);
        using (ExtensionPacks.UseForTests(id == ExtensionPacks.Mcp
            ? typeof(McpSettings).Assembly : typeof(PhoneSyncSettings).Assembly))
        {
            slot.Update();
            var first = slot.Child;
            Assert.NotNull(first);
            Assert.True(slot.IsVisible);
            Assert.Empty(ServiceLifetime.Blocker(id));
            slot.Update();
            Assert.NotNull(slot.Child);
            Assert.NotSame(first, slot.Child);
            Assert.Empty(ServiceLifetime.Blocker(id));
            Assert.Equal("keep unsaved edits", unrelated.Text);
        }
        slot.Update();
        Assert.Null(slot.Child);
        Assert.False(slot.IsVisible);
        Assert.Same(unrelated, shell.Children[0]);
        Assert.Equal(2, shell.Children.Count);
    });
}
