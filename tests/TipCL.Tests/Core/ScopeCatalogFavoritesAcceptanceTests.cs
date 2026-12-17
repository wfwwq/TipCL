using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F acceptance for service.catalog.favorites: persisted row order is never
/// rewritten, the projection changes only after selection, safe mode ignores the
/// selection, and revoking the provider fails closed until the user resets it.
/// </summary>
public sealed class ScopeCatalogFavoritesAcceptanceTests : IDisposable
{
    private const string Cap = CatalogFavoritesPlan.Capability;
    private const string Provider = "community.scope-favorites";
    private const string Stock = "tipcl.catalog.favorites";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-favorites-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices(string provider) =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.catalog.favorites":""" + "\"" + provider + "\"" + """}}]}""";

    private static CatalogFavoritesPlan Rules() =>
        new("rules", new[] { "source", "name" }, legacyLast: true, insertFirst: true);

    private static List<object> Rows() => new()
    {
        PyDict.Of("name", "alpha", "source", "modrinth", "slug", "a", "kind", "mod"),
        PyDict.Of("name", "Zeta", "source", "modrinth", "slug", "z", "kind", "mod"),
        PyDict.Of("name", "legacy", "source", "curseforge", "id", 1L)
    };

    private static string[] Names(CatalogFavoritesPlan plan) =>
        plan.Present(Rows()).Cast<PyDict>().Select(row => Py.S(row["name"])).ToArray();

    [Fact]
    public void ASelectedRuleReordersTheProjectionAndRevokesWithoutMutatingStoredRows()
    {
        var saved = Rows();
        string savedJson = PyJson.Dumps(PyDict.Of("catalog_favorites", saved));
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "alpha", "Zeta", "legacy" }, Names(CatalogFavoritesPlan.Current(host)));

        using var adapter = host.RegisterAdapter<CatalogFavoritesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
        Assert.Equal(new[] { "alpha", "Zeta", "legacy" }, Names(CatalogFavoritesPlan.Current(host)));
        Assert.True(CatalogFavoritesPlan.Current(host).InsertFirst);
        Assert.Equal(savedJson, PyJson.Dumps(PyDict.Of("catalog_favorites", saved)));

        host.Select(Cap, null);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(new[] { "alpha", "Zeta", "legacy" }, Names(CatalogFavoritesPlan.Current(host)));
    }

    [Fact]
    public void SafeModeAndARevokedProviderNeverRewriteTheProfileOrStoredRows()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] before = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        using (safe.RegisterAdapter<CatalogFavoritesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]))
        {
            Assert.True(safe.SafeMode);
            Assert.Equal(Stock, safe.Provider(Cap));
            Assert.Same(CatalogFavoritesPlan.Default, CatalogFavoritesPlan.Current(safe));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Provider));
            Assert.Equal(before, File.ReadAllBytes(Profile));
        }

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            var adapter = host.RegisterAdapter<CatalogFavoritesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
            Assert.Equal(Provider, host.Provider(Cap));
            adapter.Dispose();
            Assert.Equal(Stock, host.Provider(Cap));
            Assert.Contains(Cap, host.Pending);
            var off = CatalogFavoritesPlan.Current(host);
            Assert.False(off.Available);
            Assert.Equal(new[] { "alpha", "Zeta", "legacy" }, Names(off));
            Assert.Throws<InvalidOperationException>(() => CatalogFavoritesPlan.Require());
            Assert.Equal(before, File.ReadAllBytes(Profile));

            host.Select(Cap, null);
            Assert.Empty(host.Pending);
            Assert.Same(CatalogFavoritesPlan.Default, CatalogFavoritesPlan.Current(host));
        }
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedSelectionUntilItIsReleased()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<CatalogFavoritesPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);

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
