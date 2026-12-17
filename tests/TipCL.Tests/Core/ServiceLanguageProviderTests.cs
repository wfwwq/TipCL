using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>Acceptance for service.language through the composition host, not through a
/// package install: default, selected adapter, revocation, safe mode, missing provider and leases.</summary>
public sealed class ServiceLanguageProviderTests : IDisposable
{
    private const string Cap = LanguagePlan.Capability;
    private const string DefaultProvider = "tipcl.language";
    private const string Owner = "community.rule-language";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-language-provider-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static LanguagePlan RulesPlan()
    {
        var manifest = Assert.IsType<PyDict>(PyJson.Loads(File.ReadAllText(ReviewedPlan.Sample("rule-language"))));
        return Assert.IsType<LanguagePlan>(ProviderManifest.Read(manifest)
            .Single(entry => entry.Capability == Cap).Value);
    }

    [Fact]
    public void SelectedRulesChangeOrderingAndPreviewAndRevocationRestoresTheDefault()
    {
        var host = new CompositionHost(Profile);
        using var defaults = new DefaultServiceBundle(host);
        var stock = LanguagePlan.Current(host);
        Assert.Same(LanguagePlan.Default, stock);
        Assert.Equal(new[] { "zh_CN", "en" }, stock.Order(new[] { "en", "zh_CN" }));

        var plan = RulesPlan();
        using var lease = host.RegisterAdapter<LanguagePlan>(Cap, Owner, plan, "1.0.0",
            Array.Empty<string>(), new[] { Cap });
        host.Select(Cap, Owner + "@1.0.0");
        var selected = LanguagePlan.Current(host);
        Assert.Same(plan, selected);
        Assert.Equal(new[] { "en", "zh_CN" }, selected.Order(new[] { "zh_CN", "en" }));
        Assert.Equal(new[] { "实例库", "下载", "模组", "设置" }, selected.Preview);
        Assert.Equal("en", selected.Resolve("en-GB", _ => false));
        Assert.Equal("1.0.0", host.Version(Cap));

        host.Select(Cap, null);
        Assert.Same(stock, LanguagePlan.Current(host));
        Assert.Equal(new[] { "zh_CN", "en" }, LanguagePlan.Current(host).Order(new[] { "en", "zh_CN" }));
        Assert.Equal(DefaultProvider, host.Provider(Cap));
    }

    [Fact]
    public void SafeModeIgnoresTheSavedSelectionAndStaysReadOnly()
    {
        File.WriteAllText(Profile, JsonSerializer.Serialize(new
        {
            schema = 1,
            layers = new[] { new { id = "user", select = new Dictionary<string, string> { [Cap] = Owner + "@1.0.0" } } }
        }));
        string before = File.ReadAllText(Profile);
        var host = new CompositionHost(Profile, safeMode: true);
        using var defaults = new DefaultServiceBundle(host);
        using var lease = host.RegisterAdapter<LanguagePlan>(Cap, Owner, RulesPlan(), "1.0.0",
            Array.Empty<string>(), new[] { Cap });
        Assert.True(host.SafeMode);
        Assert.Same(LanguagePlan.Default, LanguagePlan.Current(host));
        Assert.Equal(DefaultProvider, host.Provider(Cap));
        Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Owner));
        Assert.Equal(before, File.ReadAllText(Profile));
    }

    [Fact]
    public void MissingProviderAndVersionMismatchFailClosedWithoutCrashingOrRewritingTheProfile()
    {
        var host = new CompositionHost(Profile);
        using var defaults = new DefaultServiceBundle(host);
        var plan = RulesPlan();
        var registration = host.RegisterAdapter<LanguagePlan>(Cap, Owner, plan, "1.0.0",
            Array.Empty<string>(), new[] { Cap });
        host.Select(Cap, Owner + "@1.0.0");
        string selected = File.ReadAllText(Profile);

        Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Owner + "@9.9.9"));
        Assert.Same(plan, LanguagePlan.Current(host));
        Assert.Equal(selected, File.ReadAllText(Profile));

        registration.Dispose();
        Assert.Contains(Cap, host.Pending);
        Assert.False(LanguagePlan.Current(host).Available);
        Assert.Equal(selected, File.ReadAllText(Profile));

        host.Select(Cap, null);
        Assert.Empty(host.Pending);
        Assert.Same(LanguagePlan.Default, LanguagePlan.Current(host));
        Assert.Contains("\"service.language\":null", File.ReadAllText(Profile));
    }

    [Fact]
    public void ABusySelectionRejectsTheSwitchWhileAnotherCapabilityRemainsIndependent()
    {
        var host = new CompositionHost(Profile);
        using var defaults = new DefaultServiceBundle(host);
        using var adapter = host.RegisterAdapter<LanguagePlan>(Cap, Owner, RulesPlan(), "1.0.0",
            Array.Empty<string>(), new[] { Cap });

        using (host.Acquire(Cap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Owner));
            Assert.Equal(DefaultProvider, host.Provider(Cap));
            host.Select(AppearancePlan.Capability, "tipcl.appearance");
            Assert.Equal("tipcl.appearance", host.Provider(AppearancePlan.Capability));
        }

        host.Select(Cap, Owner);
        Assert.Equal(Owner, host.Provider(Cap));
    }
}
