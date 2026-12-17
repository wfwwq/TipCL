using System.Text.Json;
using TipCL.Core.Plugins;
using TipCL.ExtensionUi;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CompositionInventoryCommandTests
{
    [Fact]
    public void InventoryPrintsEveryOfferAsJsonLinesWithoutWritingState()
    {
        var home = Directory.CreateTempSubdirectory("tipcl-inventory-").FullName;
        var profile = Path.Combine(home, "composition.json");
        var host = new CompositionHost(profile);
        using var services = new DefaultServiceBundle(host);
        using var pages = new DesktopPageBundle(host);
        var output = new StringWriter();
        var errors = new StringWriter();

        int code = BundleCommand.Execute(host, new[] { "--composition", "inventory" }, output, errors);

        Assert.Equal(0, code);
        Assert.Equal("", errors.ToString());
        string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(host.Describe().Count, lines.Length);
        var first = JsonDocument.Parse(lines[0]).RootElement;
        Assert.True(first.TryGetProperty("Capability", out _));
        Assert.True(first.TryGetProperty("Provider", out _));
        Assert.True(first.TryGetProperty("Selected", out _));
        Assert.False(File.Exists(profile));
    }
}
