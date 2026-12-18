using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F acceptance for service.catalog.manage: a declarative rule changes the
/// displayed order and narrows host actions, while the host still owns every
/// file operation. Safe mode, revocation, and leases keep the stock behavior.
/// </summary>
public sealed class ScopeCatalogManagementAcceptanceTests : IDisposable
{
    private const string Cap = CatalogManagementPlan.Capability;
    private const string Provider = "community.scope-manage";
    private const string Stock = "tipcl.catalog.manage";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-manage-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices(string provider) =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.catalog.manage":""" + "\"" + provider + "\"" + """}}]}""";

    private static CatalogManagementPlan Rules() =>
        new("rules", reverse: true, disabledFirst: true, new[] { "enable" });

    private static List<object> Mods() => new()
    {
        PyDict.Of("filename", "a.jar", "enabled", true),
        PyDict.Of("filename", "b.jar.disabled", "enabled", false),
        PyDict.Of("filename", "z.jar", "enabled", true)
    };

    private static string[] Names(CatalogManagementPlan plan) =>
        plan.PresentMods(Mods()).Cast<PyDict>().Select(row => Py.S(row["filename"])).ToArray();

    [Fact]
    public void ASelectedRuleReordersInstalledRowsAndOnlyNarrowsHostActions()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "a.jar", "b.jar.disabled", "z.jar" }, Names(CatalogManagementPlan.Current(host)));
        _ = CatalogManagementPlan.Require("delete-mod");

        using var adapter = host.RegisterAdapter<CatalogManagementPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
        Assert.Equal(new[] { "b.jar.disabled", "z.jar", "a.jar" }, Names(CatalogManagementPlan.Current(host)));
        Assert.Throws<InvalidOperationException>(() => CatalogManagementPlan.Require("delete-mod"));
        _ = CatalogManagementPlan.Require("enable");

        host.Select(Cap, null);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "a.jar", "b.jar.disabled", "z.jar" }, Names(CatalogManagementPlan.Current(host)));
    }

    [Fact]
    public void SafeModeAndARevokedProviderNeverRewriteTheProfile()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] before = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        using (safe.RegisterAdapter<CatalogManagementPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]))
        {
            Assert.True(safe.SafeMode);
            Assert.Equal(Stock, safe.Provider(Cap));
            Assert.Same(CatalogManagementPlan.Default, CatalogManagementPlan.Current(safe));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Provider));
            Assert.Equal(before, File.ReadAllBytes(Profile));
        }

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            var adapter = host.RegisterAdapter<CatalogManagementPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
            Assert.Equal(Provider, host.Provider(Cap));
            adapter.Dispose();
            Assert.Equal(Stock, host.Provider(Cap));
            Assert.Contains(Cap, host.Pending);
            var off = CatalogManagementPlan.Current(host);
            Assert.False(off.Available);
            Assert.Equal(new[] { "a.jar", "b.jar.disabled", "z.jar" }, Names(off));
            Assert.Throws<InvalidOperationException>(() => CatalogManagementPlan.Require());
            Assert.Equal(before, File.ReadAllBytes(Profile));

            host.Select(Cap, null);
            Assert.Empty(host.Pending);
            Assert.Same(CatalogManagementPlan.Default, CatalogManagementPlan.Current(host));
        }
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedSelectionUntilItIsReleased()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<CatalogManagementPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);

        using (host.Acquire(Cap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Provider));
            host.Select("service.news", "tipcl.news.cached");
        }
        Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
    }

    [Fact]
    public void PresentProjectsANewOrderWithoutMutatingTheCallersList()
    {
        var input = new List<string> { "a.jar", "b.jar", "c.jar" };
        List<string> presented = Rules().Present(input);
        Assert.Equal(new[] { "a.jar", "b.jar", "c.jar" }, input);
        Assert.Equal(new[] { "c.jar", "b.jar", "a.jar" }, presented);
    }
}
