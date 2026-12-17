using System;
using System.IO;
using System.IO.Compression;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F acceptance for service.modpack.export: archive choices are replaceable
/// data while inputs, paths, consent and writes stay in the host. Safe mode and
/// a revoked provider return to the stock policy without rewriting the profile.
/// </summary>
public sealed class ScopeModpackExportAcceptanceTests : IDisposable
{
    private const string Cap = ModpackExportPolicy.Capability;
    private const string Provider = "community.scope-modpack";
    private const string Stock = "tipcl.modpack.export";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-modpack-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices(string provider) =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.modpack.export":""" + "\"" + provider + "\"" + """}}]}""";

    private static ModpackExportPolicy Rules()
    {
        var private_ = new ModpackExportPolicy.Rule(CompressionLevel.NoCompression, bundleJars: false, new[] { "config" });
        var curse = new ModpackExportPolicy.Rule(CompressionLevel.Fastest, bundleJars: true, new[] { "shaderpacks" });
        return new ModpackExportPolicy("rules", private_, curse);
    }

    [Fact]
    public void ASelectedRuleChangesBothFormatsThenRevokesToStock()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(CompressionLevel.Optimal, ModpackExportPolicy.Current(host).For("mrpack").Compression);
        Assert.True(ModpackExportPolicy.Current(host).For("mrpack").Includes("resourcepacks"));

        using var adapter = host.RegisterAdapter<ModpackExportPolicy>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
        var plan = ModpackExportPolicy.Current(host);
        Assert.Equal(CompressionLevel.NoCompression, plan.For("mrpack").Compression);
        Assert.False(plan.For("mrpack").BundleJars);
        Assert.True(plan.For("mrpack").Includes("config"));
        Assert.False(plan.For("mrpack").Includes("resourcepacks"));
        Assert.Equal(CompressionLevel.Fastest, plan.For("curseforge").Compression);

        host.Select(Cap, null);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.Equal(CompressionLevel.Optimal, ModpackExportPolicy.Current(host).For("mrpack").Compression);
    }

    [Fact]
    public void SafeModeAndARevokedProviderNeverRewriteTheProfile()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] before = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        using (safe.RegisterAdapter<ModpackExportPolicy>(Cap, Provider, Rules(), "1.0.0", [], [Cap]))
        {
            Assert.True(safe.SafeMode);
            Assert.Equal(Stock, safe.Provider(Cap));
            Assert.Same(ModpackExportPolicy.Default, ModpackExportPolicy.Current(safe));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Provider));
            Assert.Equal(before, File.ReadAllBytes(Profile));
        }

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            var adapter = host.RegisterAdapter<ModpackExportPolicy>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
            Assert.Equal(Provider, host.Provider(Cap));
            adapter.Dispose();
            Assert.Equal(Stock, host.Provider(Cap));
            Assert.Contains(Cap, host.Pending);
            var off = ModpackExportPolicy.Current(host);
            Assert.Equal("off", off.Kind);
            Assert.Throws<ModpackError>(() => ModpackExportPolicy.Require(host));
            Assert.Equal(before, File.ReadAllBytes(Profile));

            host.Select(Cap, null);
            Assert.Empty(host.Pending);
            Assert.Same(ModpackExportPolicy.Default, ModpackExportPolicy.Current(host));
        }
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedSelectionUntilItIsReleased()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<ModpackExportPolicy>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);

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
