using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F acceptance for service.catalog.export: output shape and destination
/// memory are replaceable data, never a path or write grant. Revocation fails
/// closed, safe mode ignores the selection, and leases block only the switch.
/// </summary>
public sealed class ScopeCatalogExportAcceptanceTests : IDisposable
{
    private const string Cap = CatalogExportPlan.Capability;
    private const string Provider = "community.scope-export";
    private const string Stock = "tipcl.catalog.export";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-export-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices(string provider) =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.catalog.export":""" + "\"" + provider + "\"" + """}}]}""";

    private static CatalogExportPlan Rules()
    {
        var files = new Dictionary<string, (bool Zip, string Prefix)>(StringComparer.Ordinal)
        {
            ["mod"] = (true, "Mod-"), ["datapack"] = (true, "Data-"),
            ["resourcepack"] = (true, "Res-"), ["shader"] = (true, "Shader-"),
            ["world"] = (true, "World-")
        };
        return new CatalogExportPlan("rules", remember: false, once: true, " ({n})", files);
    }

    [Fact]
    public void ASelectedRuleChangesPackagingAndBatchDedupThenRevokesToStock()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal((false, "a.jar"), CatalogExportPlan.Current(host).Choose("mod", "a.jar", false));
        Assert.Equal(2, CatalogExportPlan.Current(host).Batch(new object[] { "a.jar", "a.jar" }).Count());
        Assert.True(CatalogExportPlan.Current(host).Remember);

        using var adapter = host.RegisterAdapter<CatalogExportPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
        var plan = CatalogExportPlan.Current(host);
        Assert.Equal((true, "Mod-a.jar.zip"), plan.Choose("mod", "a.jar", false));
        Assert.Equal((true, "World-Home.zip"), plan.Choose("world", "Home", true));
        Assert.Single(plan.Batch(new object[] { "a.jar", "a.jar" }));
        Assert.False(plan.Remember);

        host.Select(Cap, null);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal((false, "a.jar"), CatalogExportPlan.Current(host).Choose("mod", "a.jar", false));
    }

    [Fact]
    public void SafeModeAndARevokedProviderNeverRewriteTheProfile()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] before = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        using (safe.RegisterAdapter<CatalogExportPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]))
        {
            Assert.True(safe.SafeMode);
            Assert.Equal(Stock, safe.Provider(Cap));
            Assert.Same(CatalogExportPlan.Default, CatalogExportPlan.Current(safe));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Provider));
            Assert.Equal(before, File.ReadAllBytes(Profile));
        }

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            var adapter = host.RegisterAdapter<CatalogExportPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
            Assert.Equal(Provider, host.Provider(Cap));
            adapter.Dispose();
            Assert.Equal(Stock, host.Provider(Cap));
            Assert.Contains(Cap, host.Pending);
            var off = CatalogExportPlan.Current(host);
            Assert.False(off.Available);
            Assert.Throws<ExportError>(() => CatalogExportPlan.Require());
            Assert.Equal(before, File.ReadAllBytes(Profile));

            host.Select(Cap, null);
            Assert.Empty(host.Pending);
            Assert.Same(CatalogExportPlan.Default, CatalogExportPlan.Current(host));
        }
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedSelectionUntilItIsReleased()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<CatalogExportPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);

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
