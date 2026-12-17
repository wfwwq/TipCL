using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F acceptance for service.catalog.files: a declarative rule changes both
/// visibility and order, can be revoked, is ignored in safe mode, and a removed
/// provider fails closed without rewriting the saved choice or throwing.
/// </summary>
public sealed class ScopeCatalogFilesAcceptanceTests : IDisposable
{
    private const string Cap = CatalogFilesPlan.Capability;
    private const string Provider = "community.scope-files";
    private const string Stock = "tipcl.catalog.files";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-files-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices(string provider) =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.catalog.files":""" + "\"" + provider + "\"" + """}}]}""";

    private static CatalogFilesPlan Rules() =>
        new("rules", new[] { "release", "downloads" }, includeUnknown: true, retry: true, visibleRows: 5);

    private static List<object> Rows() => new()
    {
        PyDict.Of("id", "alpha", "release_type", "beta", "downloads", 100L, "date", "2024-01-01",
            "game_versions", new List<object> { "1.21.1" }, "loaders", new List<object> { "forge" }),
        PyDict.Of("id", "beta", "release_type", "release", "downloads", 10L, "date", "2023-01-01",
            "game_versions", new List<object> { "1.21.1" }, "loaders", new List<object> { "forge" }),
        PyDict.Of("id", "gamma", "release_type", "release", "downloads", 90L, "date", "2022-01-01",
            "game_versions", new List<object> { "1.21.1" }, "loaders", new List<object> { "forge" })
    };

    private static string[] Order(CatalogFilesPlan plan) =>
        plan.Apply(Rows(), "1.21.1", "forge").Cast<PyDict>().Select(row => Py.S(row["id"])).ToArray();

    [Fact]
    public void AnInstalledRuleChangesOrderThenRevokesToTheStockSourceOrder()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, Order(CatalogFilesPlan.Current(host)));

        using var adapter = host.RegisterAdapter<CatalogFilesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
        Assert.Equal(new[] { "gamma", "beta", "alpha" }, Order(CatalogFilesPlan.Current(host)));
        Assert.Equal(5, CatalogFilesPlan.Current(host).VisibleRows);

        host.Select(Cap, null);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, Order(CatalogFilesPlan.Current(host)));
    }

    [Fact]
    public void SafeModeIgnoresTheSavedChoiceAndKeepsTheProfileByteIdentical()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] before = File.ReadAllBytes(Profile);
        var host = new CompositionHost(Profile, safeMode: true);
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<CatalogFilesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);

        Assert.True(host.SafeMode);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Same(CatalogFilesPlan.Default, CatalogFilesPlan.Current(host));
        Assert.Equal(new[] { "alpha", "beta", "gamma" }, Order(CatalogFilesPlan.Current(host)));
        Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Provider));
        Assert.Equal(before, File.ReadAllBytes(Profile));
    }

    [Fact]
    public void RemovingTheProviderLeavesTheChoicePendingAndFailsClosedWithoutWriting()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] saved = File.ReadAllBytes(Profile);
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        var adapter = host.RegisterAdapter<CatalogFilesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
        Assert.Equal(Provider, host.Provider(Cap));
        Assert.Equal(new[] { "gamma", "beta", "alpha" }, Order(CatalogFilesPlan.Current(host)));

        adapter.Dispose();
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Contains(Cap, host.Pending);
        var off = CatalogFilesPlan.Current(host);
        Assert.False(off.Available);
        Assert.Empty(Order(off));
        Assert.Throws<InvalidOperationException>(() => CatalogFilesPlan.Require());
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        host.Select(Cap, null);
        Assert.Empty(host.Pending);
        Assert.Same(CatalogFilesPlan.Default, CatalogFilesPlan.Current(host));
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedSelectionUntilItIsReleased()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<CatalogFilesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);

        using (host.Acquire(Cap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Provider));
            host.Select("service.news", "tipcl.news.cached");
        }
        Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
    }
}
