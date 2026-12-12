using System.Linq;
using System.Text.Json;
using TipCL.Pages;
using Xunit;

namespace TipCL.Tests;

public sealed class HomeCardTests
{
    [Fact]
    public void CompactStarterIsIndependentAndKeepsOptionalCardsAvailable()
    {
        var prefs = new UiPrefs { LaunchZone = "custom editor" };
        string[] Visible(bool compact)
        {
            var cards = LaunchZone.HomeCards(prefs.GetHomeCards(compact), compact);
            var packed = LaunchZone.PackHome(cards, 6, 4);
            Assert.Empty(packed.Over);
            return cards.Where(i => packed.Out.ContainsKey(i.Id)).Select(i => i.Type).ToArray();
        }
        Assert.Equal(new[] { "hero" }, Visible(true));
        Assert.Equal(new[] { "hero", "play", "server", "short" }, Visible(false));
        prefs.SetHomeCards(new() { "server", "-play", "-short" });
        Assert.Equal(new[] { "hero", "server" }, Visible(true));
        prefs.SetHomeCards(new() { "short", "-play", "-server" }, true);
        prefs = JsonSerializer.Deserialize<UiPrefs>(JsonSerializer.Serialize(prefs))!;
        Assert.Equal(new[] { "hero", "short" }, Visible(true));
        Assert.Equal(new[] { "hero", "server" }, Visible(false));
        prefs.SetHomeCards(new(), true);
        prefs = JsonSerializer.Deserialize<UiPrefs>(JsonSerializer.Serialize(prefs))!;
        Assert.Equal(new[] { "hero" }, Visible(true));
        Assert.Equal(new[] { "hero", "server" }, Visible(false));
        Assert.Equal("custom editor", prefs.LaunchZone);
    }

    [Theory]
    [InlineData(480, 430)]
    [InlineData(720, 480)]
    [InlineData(1120, 710)]
    [InlineData(1920, 1080)]
    public void ReadingOrderAndWriteIsolationSurviveResizeAndRestart(int width, int height)
    {
        CheckLayout(width, height);
        CheckLayout(width, height - (48 - LaunchZone.MarginTop)); // transient edit toolbar
    }

    private static void CheckLayout(int width, double height)
    {
        var prefs = new UiPrefs { SimpleLayout = false, Notes = "unchanged", LaunchZone = "previous-layout" };
        prefs.SetHomeCards(new() { "server", "play", "short", "-server", "missing", "-hero" });
        var reloaded = JsonSerializer.Deserialize<UiPrefs>(JsonSerializer.Serialize(prefs))!;
        Assert.Equal("server", prefs.GetHomeCards().FirstOrDefault());
        Assert.Equal("server", reloaded.GetHomeCards().FirstOrDefault());
        var items = LaunchZone.HomeCards(reloaded.GetHomeCards());
        Assert.Equal("server", items[1].Type);
        double scale = LaunchZone.ScaleFor(width, height);
        int cols = LaunchZone.ColsFor(width, scale);
        var pack = LaunchZone.PackHome(items, cols, LaunchZone.RowsFor(height, scale));
        Assert.Empty(pack.Over);
        Assert.Equal(new[] { "hero", "server", "play", "short" }, items
            .OrderBy(i => pack.Out[i.Id].Y).ThenBy(i => pack.Out[i.Id].X).Select(i => i.Type));
        foreach (var cell in pack.Out.Values) Assert.InRange(cell.X + cell.W, 1, cols);

        string[] cards = { "play", "server", "short" };
        foreach (string first in cards)
        foreach (string next in cards.Where(c => c != first))
        {
            var order = new[] { first, next, cards.Single(c => c != first && c != next) };
            var arranged = LaunchZone.HomeCards(order);
            var cells = LaunchZone.PackHome(arranged, cols, LaunchZone.RowsFor(height, scale));
            Assert.Equal(order.Prepend("hero"), arranged
                .OrderBy(i => cells.Out[i.Id].Y).ThenBy(i => cells.Out[i.Id].X).Select(i => i.Type));
        }

        reloaded.SetHomeCards(new() { "-play", "-server", "-short" });
        Assert.Equal("hero", Assert.Single(LaunchZone.PackHome(LaunchZone.HomeCards(reloaded.GetHomeCards()), cols, 4).Out).Key);
        reloaded.SetHomeCards(new() { "-server", "play", "-short" });
        Assert.Equal(new[] { "hero", "play" }, LaunchZone.HomeCards(reloaded.GetHomeCards())
            .Where(i => !i.Hidden).Select(i => i.Type));
        reloaded.SetHomeCards(new());
        Assert.Equal(LaunchZone.Defaults().Select(i => i.Type), LaunchZone.HomeCards(reloaded.GetHomeCards()).Select(i => i.Type));
        Assert.Equal("previous-layout", reloaded.LaunchZone);
        Assert.Equal("unchanged", reloaded.Notes);
        Assert.False(reloaded.SimpleLayout);
    }
}
