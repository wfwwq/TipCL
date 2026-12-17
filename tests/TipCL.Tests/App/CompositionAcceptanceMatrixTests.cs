using TipCL.Core.Plugins;
using TipCL.Presentation;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CompositionAcceptanceMatrixTests
{
    private static string Home() => Directory.CreateTempSubdirectory("tipcl-matrix-").FullName;

    private static (CompositionHost Host, IDisposable Services, IDisposable Pages) Bundle(string? home = null, bool safeMode = false)
    {
        var host = new CompositionHost(Path.Combine(home ?? Home(), "composition.json"), safeMode);
        var services = new DefaultServiceBundle(host);
        var pages = new DesktopPageBundle(host);
        return (host, services, pages);
    }

    [Fact]
    public void EveryCapabilityHasOneTrustedDefaultAtVersionOne()
    {
        var (host, services, pages) = Bundle();
        using var _ = services;
        using var __ = pages;

        var entries = host.Describe();
        Assert.NotEmpty(entries);

        var byCapability = entries.GroupBy(entry => entry.Capability, StringComparer.Ordinal).ToArray();
        Assert.All(byCapability, group =>
        {
            var defaults = group.Where(entry => entry.IsDefault).ToArray();
            Assert.Single(defaults);
            Assert.Equal("1.0.0", defaults[0].Version);
            Assert.StartsWith("tipcl.", defaults[0].Provider, StringComparison.Ordinal);
        });

        // A capability name and provider pair must identify exactly one offer.
        Assert.Equal(entries.Count, entries.Select(entry => entry.Capability + "\u0000" + entry.Provider).Distinct().Count());
    }

    private static readonly string[] ExpectedCapabilities =
    {
        "page.account", "page.ai", "page.download", "page.instance", "page.launch", "page.library",
        "page.multiplayer", "page.plugins", "page.settings", "page.tasks",
        "service.ai", "service.appearance", "service.auth.status", "service.catalog",
        "service.catalog.export", "service.catalog.favorites", "service.catalog.files",
        "service.catalog.manage", "service.crash.diagnosis", "service.download.search",
        "service.download.transfer", "service.download.versions", "service.first.run",
        "service.game.location", "service.install.assets", "service.install.loader",
        "service.instances", "service.instances.copy", "service.instances.repair",
        "service.java.runtime", "service.language", "service.launch", "service.launch.account",
        "service.launch.workflow", "service.market.browse", "service.modpack.export",
        "service.mods.global", "service.news", "service.playtime", "service.playtime.summary",
        "service.saves", "service.saves.backup", "service.saves.backup.remove", "service.saves.copy",
        "service.saves.datapack", "service.saves.export", "service.saves.import",
        "service.saves.remove", "service.saves.restore", "service.settings.search",
        "service.update.notice", "slot.download.sources", "slot.launch.news"
    };

    [Fact]
    public void InventoryMatchesTheDocumentedBusinessSurface()
    {
        var (host, services, pages) = Bundle();
        using var _ = services;
        using var __ = pages;

        var described = host.Describe().Select(entry => entry.Capability).Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal).ToArray();
        Assert.Equal(ExpectedCapabilities.OrderBy(value => value, StringComparer.Ordinal), described);
    }

    [Fact]
    public void DefaultsAreActiveWithoutAProfileAndDescribeReportsThemSelected()
    {
        var (host, services, pages) = Bundle();
        using var _ = services;
        using var __ = pages;

        Assert.False(host.HasProfile);
        foreach (var group in host.Describe().GroupBy(entry => entry.Capability, StringComparer.Ordinal))
        {
            var active = group.Single(entry => entry.Selected);
            Assert.True(active.IsDefault, active.Capability);
            Assert.Equal(active.Provider, host.Provider(active.Capability));
            Assert.Equal("1.0.0", host.Version(active.Capability));
        }
    }

    [Fact]
    public void EveryOfferedAlternativeCanBeSelectedAndRevokedBackToTheDefault()
    {
        var (host, services, pages) = Bundle();
        using var _ = services;
        using var __ = pages;

        var alternatives = host.Describe().Where(entry => !entry.IsDefault).ToArray();
        Assert.NotEmpty(alternatives);

        foreach (var alternative in alternatives)
        {
            host.Select(alternative.Capability, alternative.Provider);
            Assert.Equal(alternative.Provider, host.Provider(alternative.Capability));
            Assert.True(host.Describe().Single(entry => entry.Capability == alternative.Capability && entry.Selected).Provider == alternative.Provider);

            host.Select(alternative.Capability, null);
            var active = host.Describe().Single(entry => entry.Capability == alternative.Capability && entry.Selected);
            Assert.True(active.IsDefault, alternative.Capability);
            Assert.Empty(host.Pending);
        }
    }

    [Fact]
    public void SafeModeIgnoresSelectingAnAlternative()
    {
        var home = Home();
        var (host, services, pages) = Bundle(home);
        using var _ = services;
        using var __ = pages;

        var alternative = host.Describe().First(entry => !entry.IsDefault);
        host.Select(alternative.Capability, alternative.Provider);
        Assert.Equal(alternative.Provider, host.Provider(alternative.Capability));

        var (safe, safeServices, safePages) = Bundle(home, safeMode: true);
        using var ___ = safeServices;
        using var ____ = safePages;
        Assert.True(safe.SafeMode);
        var active = safe.Describe().Single(entry => entry.Capability == alternative.Capability && entry.Selected);
        Assert.True(active.IsDefault, alternative.Capability);
    }

    [Fact]
    public void CorruptProfileStartsReadOnlyOnDefaultsAndLeavesTheFileAlone()
    {
        var home = Home();
        var path = Path.Combine(home, "composition.json");
        File.WriteAllText(path, "{ not json");
        var (host, services, pages) = Bundle(home);
        using var _ = services;
        using var __ = pages;

        Assert.True(host.SafeMode);
        Assert.NotNull(host.LastError);
        Assert.Equal("{ not json", File.ReadAllText(path));
        Assert.All(host.Describe().Where(entry => entry.Selected), entry => Assert.True(entry.IsDefault, entry.Capability));
    }

    [Fact]
    public void UnknownProviderInAProfileStaysPendingAndKeepsTheDefaultActive()
    {
        var home = Home();
        var path = Path.Combine(home, "composition.json");
        File.WriteAllText(path, """
            {"schema":1,"layers":[{"id":"custom","select":{"service.news":"community.not-installed@1.0.0"}}]}
            """);
        var (host, services, pages) = Bundle(home);
        using var _ = services;
        using var __ = pages;

        Assert.False(host.SafeMode);
        Assert.Contains("service.news", host.Pending);
        var active = host.Describe().Single(entry => entry.Capability == "service.news" && entry.Selected);
        Assert.True(active.IsDefault);
        Assert.Equal("tipcl.news", active.Provider);
    }

    [Fact]
    public void HeldLeaseRefusesTheRelatedSwitchButLeavesUnrelatedCapabilitiesFree()
    {
        var (host, services, pages) = Bundle();
        using var _ = services;
        using var __ = pages;

        var capability = "service.news";
        var alternative = host.Describe().Single(entry => entry.Capability == capability && !entry.IsDefault);
        var other = host.Describe().First(entry => !entry.IsDefault && entry.Capability != capability);
        using (host.Acquire(capability))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(capability, alternative.Provider));
            host.Select(other.Capability, other.Provider);
            Assert.Equal(other.Provider, host.Provider(other.Capability));
            host.Select(other.Capability, null);
            Assert.True(host.Describe().Single(entry => entry.Capability == other.Capability && entry.Selected).IsDefault);
        }
        host.Select(capability, alternative.Provider);
        Assert.Equal(alternative.Provider, host.Provider(capability));
        host.Select(capability, null);
        Assert.Equal("tipcl.news", host.Provider(capability));
    }
}
