using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F acceptance for service.market.browse at the declarative adapter surface:
/// select, observable ranking change, revoke to the stock publisher, safe mode,
/// and a missing provider without losing the saved choice or crashing.
/// </summary>
public sealed class ScopeMarketBrowseAcceptanceTests : IDisposable
{
    private const string Cap = MarketBrowsePlan.Capability;
    private const string Provider = "community.scope-market";
    private const string Stock = "tipcl.market.browse";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-market-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices(string provider) =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.market.browse":""" + "\"" + provider + "\"" + """}}]}""";

    private static MarketBrowsePlan Ranking() =>
        new("rules", new[] { "updates", "declarative" }, new[] { "declarative" });

    private static List<object> Rows() => new()
    {
        PyDict.Of("id", "node-one", "runtime", "node", "updatable", true, "installed", false),
        PyDict.Of("id", "declarative-one", "runtime", "declarative", "updatable", false, "installed", false),
        PyDict.Of("id", "installed-one", "runtime", "node", "updatable", false, "installed", true)
    };

    private static string[] Order(MarketBrowsePlan plan) =>
        plan.PresentIndex(Rows()).Cast<PyDict>().Select(row => Py.S(row["id"])).ToArray();

    [Fact]
    public void AnInstalledAdapterIsSelectedForObservableRankingThenRevokedToStock()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "node-one", "declarative-one", "installed-one" }, Order(MarketBrowsePlan.Current(host)));

        using var adapter = host.RegisterAdapter<MarketBrowsePlan>(Cap, Provider, Ranking(), "1.0.0", [], [Cap]);
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
        Assert.Equal(new[] { "declarative-one", "node-one", "installed-one" }, Order(MarketBrowsePlan.Current(host)));

        host.Select(Cap, null);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "node-one", "declarative-one", "installed-one" }, Order(MarketBrowsePlan.Current(host)));
    }

    [Fact]
    public void SafeModeIgnoresTheSavedChoiceAndLeavesTheProfileByteIdentical()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] before = File.ReadAllBytes(Profile);
        var host = new CompositionHost(Profile, safeMode: true);
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<MarketBrowsePlan>(Cap, Provider, Ranking(), "1.0.0", [], [Cap]);

        Assert.True(host.SafeMode);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Same(MarketBrowsePlan.Default, MarketBrowsePlan.Current(host));
        Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter && entry.Selected);
        Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Provider));
        Assert.Equal(before, File.ReadAllBytes(Profile));
    }

    [Fact]
    public void RevokingTheInstalledAdapterKeepsTheChoicePendingAndUsesTheRescuePlan()
    {
        File.WriteAllText(Profile, Choices(Provider));
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        var adapter = host.RegisterAdapter<MarketBrowsePlan>(Cap, Provider, Ranking(), "1.0.0", [], [Cap]);
        Assert.Equal(Provider, host.Provider(Cap));
        byte[] saved = File.ReadAllBytes(Profile);

        adapter.Dispose();
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Contains(Cap, host.Pending);
        var rescue = MarketBrowsePlan.Current(host);
        Assert.Equal("rescue", rescue.Kind);
        Assert.Equal(new[] { "node-one", "declarative-one", "installed-one" }, Order(rescue));
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        host.Select(Cap, null);
        Assert.Empty(host.Pending);
        Assert.Same(MarketBrowsePlan.Default, MarketBrowsePlan.Current(host));
    }
}
