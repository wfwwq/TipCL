using System.Text.Json;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Tests.Core;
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

    [Theory]
    [InlineData("selected")]
    [InlineData("unselected")]
    [InlineData("disabled")]
    [InlineData("safe")]
    [InlineData("bad-state")]
    [InlineData("bad-state-with-backup")]
    public async Task ColdCatalogCommandUsesOnlyTheNamedApprovedDeclaration(string state)
    {
        const string id = "rule-versions", cap = "service.download.versions", owner = "community.rule-versions";
        var home = Directory.CreateTempSubdirectory("tipcl-cli-catalog-");
        var profile = Path.Combine(home.FullName, "composition.json");
        var original = Utils.ROOT;
        try
        {
            Utils.SetRoot(home.FullName);
            var first = new CompositionHost(profile);
            await ReviewedPlan.WithManager(first, home.FullName, plugins =>
            {
                ReviewedPlan.Install(plugins, first, id, cap, ReviewedPlan.Package(home.FullName, id));
                if (state == "unselected") first.Select(cap, null);
                if (state == "disabled") plugins.SetEnabled(id, false);
                return Task.CompletedTask;
            });
            byte[] before = File.ReadAllBytes(profile);
            string receipts = new PluginDirs().StateFile;
            bool corrupt = state.StartsWith("bad-state", StringComparison.Ordinal);
            string backup = receipts + ".corrupt";
            if (corrupt) File.WriteAllText(receipts, "broken-state");
            if (state == "bad-state-with-backup") File.WriteAllText(backup, "previous-rescue");
            byte[] grants = File.ReadAllBytes(receipts);
            int Run(StringWriter output, params string[] args)
            {
                using var scope = CompositionHost.UseForTests(new CompositionHost(profile, state == "safe"));
                return BundleCommand.Run([BundleCommand.Flag, ..args], output, TextWriter.Null);
            }
            var listed = new StringWriter();
            Assert.Equal(0, Run(listed, "list"));
            using var json = JsonDocument.Parse(listed.ToString());
            var status = json.RootElement;
            Assert.Equal(state == "safe", status.GetProperty("safeMode").GetBoolean());
            Assert.Equal(state == "disabled" || corrupt, status.GetProperty("pending").EnumerateArray().Any(v => v.GetString() == cap));
            Assert.Equal(state == "selected" ? owner : "tipcl.download.versions", status.GetProperty("selected").GetProperty(cap).GetString());
            Assert.Equal(before, File.ReadAllBytes(profile));
            bool allowed = state is "selected" or "unselected";
            Assert.Equal(allowed ? 0 : 1, Run(new StringWriter(), "select", cap, owner + "@1.0.0"));
            if (!allowed) Assert.Equal(before, File.ReadAllBytes(profile));
            Assert.Equal(grants, File.ReadAllBytes(receipts));
            if (corrupt)
            {
                Assert.Equal(1, Run(new StringWriter(), "doctor"));
                Assert.Equal(0, Run(new StringWriter(), "inventory"));
                Assert.Equal(before, File.ReadAllBytes(profile));
                Assert.Equal(grants, File.ReadAllBytes(receipts));
                if (state == "bad-state-with-backup") Assert.Equal("previous-rescue", File.ReadAllText(backup));
                else Assert.False(File.Exists(backup));
                _ = new PluginStateStore(receipts); // The normal desktop recovery still preserves the bad file.
                Assert.Equal(grants, File.ReadAllBytes(backup));
            }
        }
        finally { Utils.SetRoot(original); home.Delete(true); }
    }
}
