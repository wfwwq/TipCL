using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>
/// A–F acceptance for service.mods.global: a declarative rule may subtract
/// injection and narrow actions, never read paths or enable a jar. Safe mode,
/// revocation, and leases preserve the stock policy and the saved profile.
/// </summary>
public sealed class ScopeGlobalModsAcceptanceTests : IDisposable
{
    private const string Cap = GlobalModPlan.Capability;
    private const string Provider = "community.scope-global-mods";
    private const string Stock = "tipcl.mods.global";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-global-scope-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, true);

    private static string Choices(string provider) =>
        """{"schema":1,"layers":[{"id":"custom","select":{"service.mods.global":""" + "\"" + provider + "\"" + """}}]}""";

    private static GlobalModPlan Rules() =>
        new("rules", disabledFirst: true, inject: false, new[] { "Quiet" }, new[] { "enable" });

    private static List<object> Rows() => new()
    {
        PyDict.Of("filename", "a.jar", "enabled", true),
        PyDict.Of("filename", "z.jar.disabled", "enabled", false)
    };

    private static string[] Names(GlobalModPlan plan) =>
        plan.Present(Rows()).Cast<PyDict>().Select(row => Py.S(row["filename"])).ToArray();

    [Fact]
    public void ASelectedRuleNarrowsInjectionAndActionsThenRevokesToStock()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.True(GlobalModPlan.Current(host).Includes("QuietPack.jar"));
        Assert.Equal(new[] { "a.jar", "z.jar.disabled" }, Names(GlobalModPlan.Current(host)));
        _ = GlobalModPlan.Require("disable");

        using var adapter = host.RegisterAdapter<GlobalModPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
        host.Select(Cap, Provider);
        Assert.Equal(Provider, host.Provider(Cap));
        var plan = GlobalModPlan.Current(host);
        Assert.False(plan.Includes("QuietPack.jar"));
        Assert.False(plan.Includes("Other.jar"));
        Assert.Equal(new[] { "z.jar.disabled", "a.jar" }, Names(plan));
        Assert.Throws<InvalidOperationException>(() => GlobalModPlan.Require("disable"));
        _ = GlobalModPlan.Require("enable");

        host.Select(Cap, null);
        Assert.Equal(Stock, host.Provider(Cap));
        Assert.True(GlobalModPlan.Current(host).Includes("QuietPack.jar"));
    }

    [Fact]
    public void SafeModeAndARevokedProviderNeverRewriteTheProfile()
    {
        File.WriteAllText(Profile, Choices(Provider));
        byte[] before = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (var scope = CompositionHost.UseForTests(safe))
        using (var bundle = new DefaultServiceBundle(safe))
        using (safe.RegisterAdapter<GlobalModPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]))
        {
            Assert.True(safe.SafeMode);
            Assert.Equal(Stock, safe.Provider(Cap));
            Assert.Same(GlobalModPlan.Default, GlobalModPlan.Current(safe));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Provider));
            Assert.Equal(before, File.ReadAllBytes(Profile));
        }

        var host = new CompositionHost(Profile);
        using (var scope = CompositionHost.UseForTests(host))
        using (var bundle = new DefaultServiceBundle(host))
        {
            var adapter = host.RegisterAdapter<GlobalModPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);
            Assert.Equal(Provider, host.Provider(Cap));
            adapter.Dispose();
            Assert.Equal(Stock, host.Provider(Cap));
            Assert.Contains(Cap, host.Pending);
            var off = GlobalModPlan.Current(host);
            Assert.False(off.Available);
            Assert.Equal(new[] { "a.jar", "z.jar.disabled" }, Names(off));
            Assert.Throws<InvalidOperationException>(() => GlobalModPlan.Require());
            Assert.Equal(before, File.ReadAllBytes(Profile));

            host.Select(Cap, null);
            Assert.Empty(host.Pending);
            Assert.Same(GlobalModPlan.Default, GlobalModPlan.Current(host));
        }
    }

    [Fact]
    public void ALeaseRefusesOnlyTheAffectedSelectionUntilItIsReleased()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<GlobalModPlan>(Cap, Provider, Rules(), "1.0.0", [], [Cap]);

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
