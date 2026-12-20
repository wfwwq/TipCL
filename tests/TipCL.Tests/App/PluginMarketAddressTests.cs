using System.Collections.Generic;
using TipCL.App.Pages.Plugins;
using Xunit;

namespace TipCL.Tests.App;

public class PluginMarketAddressTests
{
    [Fact]
    public void ReopeningSavedIndexesPreservesPunctuationAndSourceOrder()
    {
        const string first = "https://catalog.example.invalid/releases;stable/index.json?languages=en,fr";
        const string second = "https://fallback.example.invalid/a,b/index.json";
        var saved = new List<object> { first, second, first };
        Assert.Equal(new[] { first, second }, PluginSettingsCard.ParseIndexes(saved));
    }
}
