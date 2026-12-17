using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

// The shipped version-browse policy is a package artifact: it must parse from its
// exact pinned bytes, and its selected provider must change the real projection
// that the download and AI entry points read through CompositionHost.
public sealed class OfficialPolicyProviderTests : IDisposable
{
    private const string Capability = "service.download.versions";
    private const string DefaultProvider = "tipcl.download.versions";
    private const string Adapter = "community.version-list";
    private const string Pin = "2d7593acd0666f322d1b40073938040c23310106c4f8d6e59df6c18221c71ef2";

    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-official-policy-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static VersionBrowsePlan Shipped()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 10 && directory != null; i++, directory = directory.Parent)
        {
            string path = Path.Combine(directory.FullName, "official", "version-browse", "default.json");
            if (!File.Exists(path)) continue;
            var fallback = VersionBrowsePlan.Create("source", new[] { "release", "snapshot", "archive" }, "source", 20);
            var plan = OfficialPlan.Load(path, Pin,
                spec => ProviderManifest.VersionBrowseRules(spec, "publisher"), fallback);
            Assert.Equal("publisher", plan.Kind);
            return plan;
        }
        throw new InvalidOperationException("official/version-browse/default.json must exist in the checkout");
    }

    private static VersionBrowsePlan Rules() =>
        VersionBrowsePlan.Create("rules", new[] { "release" }, "oldest", 20);

    private static PyDict Feed() => (PyDict)PyJson.Loads("""
        {
          "1.20.1":{"type":"release","releaseTime":"2023-01-01"},
          "1.20.3":{"type":"release","releaseTime":"2023-03-01"},
          "1.20.4-pre1":{"type":"snapshot","releaseTime":"2023-04-01"},
          "a1":{"type":"old_alpha","releaseTime":"2010-07-01"}
        }
        """);

    private static string[] Versions(VersionBrowsePlan plan) =>
        plan.Rows(Feed()).Cast<PyDict>().Select(row => Py.S(row.Get("version"))).ToArray();

    private static readonly string[] PublishedOrder = { "1.20.4-pre1", "1.20.3", "1.20.1", "a1" };
    private static readonly string[] AdapterOrder = { "1.20.1", "1.20.3" };

    [Fact]
    public void ShippedPolicyLoadsFromItsPinnedBytesAndIsTheActiveDefault()
    {
        var host = new CompositionHost(Profile);
        using var registration = host.RegisterDefault(Capability, DefaultProvider, Shipped());

        Assert.False(host.HasProfile);
        Assert.Equal(DefaultProvider, host.Provider(Capability));
        Assert.Equal("1.0.0", host.Version(Capability));
        Assert.Equal(PublishedOrder, Versions(host.Resolve<VersionBrowsePlan>(Capability)!));
        Assert.Equal("publisher", VersionBrowsePlan.Current(host).Kind);
    }

    [Fact]
    public void AdapterSelectionChangesTheEntryPointProjectionAndRevokingKeepsUserData()
    {
        string config = Path.Combine(_home, "config.json");
        string world = Path.Combine(_home, ".minecraft", "saves", "probe", "level.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(world)!);
        File.WriteAllText(config, """{"ui_nav_style":"grouped"}""");
        File.WriteAllBytes(world, new byte[] { 1, 2, 3 });

        var host = new CompositionHost(Profile);
        using var baseline = host.RegisterDefault(Capability, DefaultProvider, Shipped());
        using var alternate = host.RegisterAdapter<VersionBrowsePlan>(Capability, Adapter, Rules(),
            "1.0.0", Array.Empty<string>(), new[] { Capability });

        host.Select(Capability, Adapter);
        Assert.Equal(Adapter, host.Provider(Capability));
        Assert.Equal(AdapterOrder, Versions(host.Resolve<VersionBrowsePlan>(Capability)!));
        Assert.Equal(AdapterOrder, Versions(VersionBrowsePlan.Current(host)));

        host.Select(Capability, null);
        Assert.Equal(DefaultProvider, host.Provider(Capability));
        Assert.Equal(PublishedOrder, Versions(VersionBrowsePlan.Current(host)));
        Assert.Equal("""{"ui_nav_style":"grouped"}""", File.ReadAllText(config));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(world));
    }

    [Fact]
    public void SafeModeUsesTheShippedPolicyAndRejectsANewSelection()
    {
        var writer = new CompositionHost(Profile);
        using (writer.RegisterDefault(Capability, DefaultProvider, Shipped()))
        using (writer.RegisterAdapter<VersionBrowsePlan>(Capability, Adapter, Rules(),
                   "1.0.0", Array.Empty<string>(), new[] { Capability }))
        {
            writer.Select(Capability, Adapter);
            Assert.Equal(Adapter, writer.Provider(Capability));
        }
        byte[] saved = File.ReadAllBytes(Profile);

        var safe = new CompositionHost(Profile, safeMode: true);
        using var baseline = safe.RegisterDefault(Capability, DefaultProvider, Shipped());
        using var alternate = safe.RegisterAdapter<VersionBrowsePlan>(Capability, Adapter, Rules(),
            "1.0.0", Array.Empty<string>(), new[] { Capability });

        Assert.True(safe.SafeMode);
        Assert.Equal(DefaultProvider, safe.Provider(Capability));
        Assert.Equal(PublishedOrder, Versions(VersionBrowsePlan.Current(safe)));
        Assert.Throws<InvalidOperationException>(() => safe.Select(Capability, Adapter));
        Assert.Equal(saved, File.ReadAllBytes(Profile));
    }

    [Fact]
    public void MissingProviderFallsBackWithoutCrashingAndTheSelectionStaysPending()
    {
        File.WriteAllText(Profile, """
            {"schema":1,"layers":[{"id":"custom","select":{"service.download.versions":"community.gone@1.0.0"}}]}
            """);
        byte[] saved = File.ReadAllBytes(Profile);

        var host = new CompositionHost(Profile);
        using var registration = host.RegisterDefault(Capability, DefaultProvider, Shipped());

        Assert.Contains(Capability, host.Pending);
        Assert.Equal(DefaultProvider, host.Provider(Capability));
        Assert.NotNull(host.Resolve<VersionBrowsePlan>(Capability));
        Assert.Equal("source", VersionBrowsePlan.Current(host).Kind);
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        host.Select(Capability, null);
        Assert.Empty(host.Pending);
        Assert.Equal(PublishedOrder, Versions(VersionBrowsePlan.Current(host)));
    }

    [Fact]
    public void HeldLeaseRefusesTheRelatedSwitchButNotUnrelatedCapabilities()
    {
        var host = new CompositionHost(Profile);
        using var baseline = host.RegisterDefault(Capability, DefaultProvider, Shipped());
        using var alternate = host.RegisterAdapter<VersionBrowsePlan>(Capability, Adapter, Rules(),
            "1.0.0", Array.Empty<string>(), new[] { Capability });
        host.RegisterDefault<INewsPolicy>("service.news", "tipcl.news", new NewsPolicy(NewsMode.Official));
        host.Register<INewsPolicy>("service.news", "tipcl.news.cached", new NewsPolicy(NewsMode.CacheOnly));

        using (host.Acquire(Capability))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(Capability, Adapter));
            Assert.Equal(DefaultProvider, host.Provider(Capability));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        host.Select(Capability, Adapter);
        Assert.Equal(Adapter, host.Provider(Capability));
        Assert.Equal(AdapterOrder, Versions(VersionBrowsePlan.Current(host)));
    }
}
