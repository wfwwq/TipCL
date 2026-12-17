using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F evidence for the two service capabilities that intentionally have no
/// declarative replacement surface. Their host lookup, fallback, safe mode and
/// lease behavior still must match the other services.
/// </summary>
public sealed class ScopeCatalogAndAiServiceAcceptanceTests : IDisposable
{
    private const string Catalog = "service.catalog";
    private const string Ai = "service.ai";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-services-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices() =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.catalog":"test.catalog","service.ai":"test.ai"}}]}""";

    [Fact]
    public void DefaultsAreRegisteredAndEveryLookupUsesTheHostWhileAdaptersAreRefused()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal("tipcl.catalog", host.Provider(Catalog));
        Assert.Equal("tipcl.ai", host.Provider(Ai));
        Assert.Same(BusinessServices.Metadata, host.Resolve<CatalogIndex>(Catalog));
        Assert.Same(BusinessServices.Models, host.Resolve<AiPresentation>(Ai));
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<CatalogIndex>(Catalog,
            "community.fake.catalog", new CatalogIndex(), "1.0.0", [], [Catalog]));
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<AiPresentation>(Ai,
            "community.fake.ai", new AiPresentation(), "1.0.0", [], [Ai]));

        using var catalog = host.Register(Catalog, "test.catalog", new CatalogIndex());
        using var ai = host.Register(Ai, "test.ai", new AiPresentation());
        host.Select(Catalog, "test.catalog");
        host.Select(Ai, "test.ai");
        Assert.Equal("test.catalog", host.Provider(Catalog));
        Assert.Equal("test.ai", host.Provider(Ai));
        Assert.Same(host.Resolve<CatalogIndex>(Catalog), BusinessServices.Metadata);
        Assert.Same(host.Resolve<AiPresentation>(Ai), BusinessServices.Models);

        host.Select(Catalog, null);
        host.Select(Ai, null);
        Assert.Equal("tipcl.catalog", host.Provider(Catalog));
        Assert.Equal("tipcl.ai", host.Provider(Ai));
        Assert.Same(CatalogIndex.Standard, BusinessServices.Metadata);
        Assert.Same(AiPresentation.Standard, BusinessServices.Models);
        Assert.Equal("model-a", BusinessServices.Models.Model(false, "model-a", "built-in"));
        Assert.True(BusinessServices.Metadata.CacheValid(14400, 1));
        Assert.False(BusinessServices.Metadata.CacheValid(14400, 0));
    }

    [Fact]
    public void SafeModeIgnoresSavedChoicesAndMissingProvidersKeepDefaultsAndTheProfile()
    {
        File.WriteAllText(Profile, Choices());
        byte[] before = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        using (safe.Register(Catalog, "test.catalog", new CatalogIndex()))
        using (safe.Register(Ai, "test.ai", new AiPresentation()))
        {
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.catalog", safe.Provider(Catalog));
            Assert.Equal("tipcl.ai", safe.Provider(Ai));
            Assert.Same(CatalogIndex.Standard, BusinessServices.Metadata);
            Assert.Same(AiPresentation.Standard, BusinessServices.Models);
            Assert.Throws<InvalidOperationException>(() => safe.Select(Catalog, "test.catalog"));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Ai, "test.ai"));
            Assert.Equal(before, File.ReadAllBytes(Profile));
        }

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            var catalog = host.Register(Catalog, "test.catalog", new CatalogIndex());
            var ai = host.Register(Ai, "test.ai", new AiPresentation());
            Assert.Equal("test.catalog", host.Provider(Catalog));
            Assert.Equal("test.ai", host.Provider(Ai));

            catalog.Dispose();
            ai.Dispose();
            Assert.Equal("tipcl.catalog", host.Provider(Catalog));
            Assert.Equal("tipcl.ai", host.Provider(Ai));
            Assert.Contains(Catalog, host.Pending);
            Assert.Contains(Ai, host.Pending);
            Assert.Same(CatalogIndex.Standard, BusinessServices.Metadata);
            Assert.Same(AiPresentation.Standard, BusinessServices.Models);
            Assert.Equal("model-a", BusinessServices.Models.Model(false, "model-a", "built-in"));
            Assert.True(BusinessServices.Metadata.CacheValid(14400, 1));
            Assert.Equal(before, File.ReadAllBytes(Profile));

            host.Select(Catalog, null);
            host.Select(Ai, null);
            Assert.Empty(host.Pending);
        }
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedServiceAndReleasesAfterTheTask()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var catalog = host.Register(Catalog, "test.catalog", new CatalogIndex());
        using var ai = host.Register(Ai, "test.ai", new AiPresentation());

        using (host.Acquire(Catalog))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(Catalog, "test.catalog"));
            host.Select(Ai, "test.ai");
        }
        Assert.Equal("test.ai", host.Provider(Ai));
        host.Select(Catalog, "test.catalog");
        Assert.Equal("test.catalog", host.Provider(Catalog));
    }
}
