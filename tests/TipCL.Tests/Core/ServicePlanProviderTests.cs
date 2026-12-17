using System.Text.Json;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>Host-level A-F acceptance for the remaining data-only service plans.
/// A provider is registered as an adapter from the same reviewed example manifests
/// the package installer parses, never hand-built in the test.</summary>
public sealed class ServicePlanProviderTests : IDisposable
{
    private const string Owner = "community.plan-example";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-plan-provider-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private string Profile => Path.Combine(_home, "composition.json");

    private static T Plan<T>(string example, string capability) where T : class
    {
        var manifest = Assert.IsType<PyDict>(PyJson.Loads(File.ReadAllText(ReviewedPlan.Sample(example))));
        return Assert.IsType<T>(ProviderManifest.Read(manifest)
            .Single(entry => entry.Capability == capability).Value);
    }

    private static void WriteProfile(string path, string capability, string provider) =>
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schema = 1,
            layers = new[] { new { id = "user", select = new Dictionary<string, string> { [capability] = provider } } }
        }));

    [Fact]
    public void AppearanceRulesReplaceTheDefaultPlanAndRevocationRestoresIt()
    {
        var host = new CompositionHost(Profile);
        using var defaults = new DefaultServiceBundle(host);
        var stock = AppearancePlan.Current(host);
        Assert.Same(AppearancePlan.Default, stock);
        Assert.True(stock.AllowMotion);
        Assert.Equal(500, stock.FpsSampleMs);

        var rules = Plan<AppearancePlan>("rule-appearance", AppearancePlan.Capability);
        using var adapter = host.RegisterAdapter<AppearancePlan>(AppearancePlan.Capability, Owner, rules,
            "1.0.0", Array.Empty<string>(), new[] { AppearancePlan.Capability });
        host.Select(AppearancePlan.Capability, Owner + "@1.0.0");
        var current = AppearancePlan.Current(host);
        Assert.Same(rules, current);
        Assert.False(current.AllowMotion);
        Assert.Equal(1000, current.FpsSampleMs);
        Assert.Equal("#191B30", current.Background("mist", true)![0]);
        Assert.Equal(Owner, host.Provider(AppearancePlan.Capability));

        host.Select(AppearancePlan.Capability, null);
        Assert.Same(stock, AppearancePlan.Current(host));
        Assert.True(AppearancePlan.Current(host).AllowMotion);
        Assert.Equal("tipcl.appearance", host.Provider(AppearancePlan.Capability));

        host.Select(AppearancePlan.Capability, Owner + "@1.0.0");
        Assert.Same(rules, AppearancePlan.Current(host));
        adapter.Dispose();
        var afterMissing = AppearancePlan.Current(host);
        Assert.False(afterMissing.Available);
        Assert.Contains(AppearancePlan.Capability, host.Pending);
        host.Select(AppearancePlan.Capability, null);
        Assert.Same(AppearancePlan.Default, AppearancePlan.Current(host));
    }

    [Fact]
    public void WizardRulesReplaceTheDefaultPlanAndRevocationRestoresIt()
    {
        var host = new CompositionHost(Profile);
        using var defaults = new DefaultServiceBundle(host);
        var stock = FirstRunPlan.Current(host);
        Assert.Same(FirstRunPlan.Default, stock);
        Assert.Equal(new[] { "directory", "runtime", "import", "ai", "tips" }, stock.Steps(true, true));

        var rules = Plan<FirstRunPlan>("rule-first-run", FirstRunPlan.Capability);
        using var adapter = host.RegisterAdapter<FirstRunPlan>(FirstRunPlan.Capability, Owner, rules,
            "1.0.0", Array.Empty<string>(), new[] { FirstRunPlan.Capability });
        host.Select(FirstRunPlan.Capability, Owner + "@1.0.0");
        var current = FirstRunPlan.Current(host);
        Assert.Same(rules, current);
        Assert.Equal(new[] { "runtime", "tips" }, current.Steps(true, true));
        Assert.Equal((6144, "mods"), current.Presets[1]);

        host.Select(FirstRunPlan.Capability, null);
        Assert.Same(stock, FirstRunPlan.Current(host));
        Assert.Equal(new[] { "directory", "runtime", "import", "ai", "tips" }, FirstRunPlan.Current(host).Steps(true, true));

        host.Select(FirstRunPlan.Capability, Owner + "@1.0.0");
        Assert.Same(rules, FirstRunPlan.Current(host));
        adapter.Dispose();
        Assert.False(FirstRunPlan.Current(host).Available);
        Assert.Contains(FirstRunPlan.Capability, host.Pending);
        host.Select(FirstRunPlan.Capability, null);
        Assert.Same(FirstRunPlan.Default, FirstRunPlan.Current(host));
    }

    [Fact]
    public void SettingsSearchRulesReplaceTheDefaultPlanAndRevocationRestoresIt()
    {
        var host = new CompositionHost(Profile);
        using var defaults = new DefaultServiceBundle(host);
        var stock = SettingsSearchPlan.Current(host);
        Assert.Same(SettingsSearchPlan.Default, stock);
        Assert.True(stock.FocusEditor);

        var rules = Plan<SettingsSearchPlan>("rule-settings-search", SettingsSearchPlan.Capability);
        using var adapter = host.RegisterAdapter<SettingsSearchPlan>(SettingsSearchPlan.Capability, Owner, rules,
            "1.0.0", Array.Empty<string>(), new[] { SettingsSearchPlan.Capability });
        host.Select(SettingsSearchPlan.Capability, Owner + "@1.0.0");
        var current = SettingsSearchPlan.Current(host);
        Assert.Same(rules, current);
        Assert.False(current.FocusEditor);
        Assert.Equal(0, current.Select("hydrate", "默认内存", "Default memory", "", "game", "field", false));
        Assert.Equal(-1, current.Select("xmx", "默认内存", "Default memory", "", "game", "field", false));

        host.Select(SettingsSearchPlan.Capability, null);
        Assert.Same(stock, SettingsSearchPlan.Current(host));
        Assert.Equal(0, SettingsSearchPlan.Current(host).Select("java", "Java", "Java", "", "java", "page", false));

        host.Select(SettingsSearchPlan.Capability, Owner + "@1.0.0");
        Assert.Same(rules, SettingsSearchPlan.Current(host));
        adapter.Dispose();
        Assert.False(SettingsSearchPlan.Current(host).Available);
        Assert.Contains(SettingsSearchPlan.Capability, host.Pending);
        host.Select(SettingsSearchPlan.Capability, null);
        Assert.Same(SettingsSearchPlan.Default, SettingsSearchPlan.Current(host));
    }

    [Fact]
    public void UpdateNoticeRulesReplaceTheDefaultPlanAndRevocationRestoresIt()
    {
        var host = new CompositionHost(Profile);
        using var defaults = new DefaultServiceBundle(host);
        var stock = StartupUpdatePlan.Current(host);
        Assert.Same(StartupUpdatePlan.Default, stock);
        Assert.Equal(3, stock.DelaySeconds(0));
        Assert.Equal("confirm", stock.Notice("9000.0.0"));

        var rules = Plan<StartupUpdatePlan>("rule-update-notice", StartupUpdatePlan.Capability);
        using var adapter = host.RegisterAdapter<StartupUpdatePlan>(StartupUpdatePlan.Capability, Owner, rules,
            "1.0.0", Array.Empty<string>(), new[] { StartupUpdatePlan.Capability });
        host.Select(StartupUpdatePlan.Capability, Owner + "@1.0.0");
        var current = StartupUpdatePlan.Current(host);
        Assert.Same(rules, current);
        Assert.Null(current.DelaySeconds(7));
        Assert.Equal(10, current.DelaySeconds(8));
        Assert.Equal(5, current.DelaySeconds(12));
        string minor = Updater._parse(AppInfo.APP_VERSION)[0] + ".999.0";
        Assert.Equal("toast", current.Notice(minor));
        Assert.Equal("confirm", current.Notice("9000.0.0"));
        Assert.Equal("skip", current.Notice("9000.0.0-preview"));

        host.Select(StartupUpdatePlan.Capability, null);
        Assert.Same(stock, StartupUpdatePlan.Current(host));
        Assert.Equal(3, StartupUpdatePlan.Current(host).DelaySeconds(8));

        host.Select(StartupUpdatePlan.Capability, Owner + "@1.0.0");
        Assert.Same(rules, StartupUpdatePlan.Current(host));
        adapter.Dispose();
        Assert.Equal("off", StartupUpdatePlan.Current(host).Kind);
        Assert.Contains(StartupUpdatePlan.Capability, host.Pending);
        host.Select(StartupUpdatePlan.Capability, null);
        Assert.Same(StartupUpdatePlan.Default, StartupUpdatePlan.Current(host));
    }

    [Fact]
    public void BusyPlansRejectTheirOwnSwitchButLeaveUnrelatedCapabilitiesSelectable()
    {
        var host = new CompositionHost();
        using var defaults = new DefaultServiceBundle(host);
        using var appearance = host.RegisterAdapter<AppearancePlan>(AppearancePlan.Capability, Owner,
            Plan<AppearancePlan>("rule-appearance", AppearancePlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { AppearancePlan.Capability });
        using var wizard = host.RegisterAdapter<FirstRunPlan>(FirstRunPlan.Capability, Owner,
            Plan<FirstRunPlan>("rule-first-run", FirstRunPlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { FirstRunPlan.Capability });
        using var search = host.RegisterAdapter<SettingsSearchPlan>(SettingsSearchPlan.Capability, Owner,
            Plan<SettingsSearchPlan>("rule-settings-search", SettingsSearchPlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { SettingsSearchPlan.Capability });
        using var notice = host.RegisterAdapter<StartupUpdatePlan>(StartupUpdatePlan.Capability, Owner,
            Plan<StartupUpdatePlan>("rule-update-notice", StartupUpdatePlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { StartupUpdatePlan.Capability });
        using var language = host.RegisterAdapter<LanguagePlan>(LanguagePlan.Capability, Owner,
            Plan<LanguagePlan>("rule-language", LanguagePlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { LanguagePlan.Capability });

        using (host.Acquire(AppearancePlan.Capability))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(AppearancePlan.Capability, Owner));
            host.Select(LanguagePlan.Capability, Owner);
            Assert.Equal(Owner, host.Provider(LanguagePlan.Capability));
        }
        Assert.Equal("tipcl.appearance", host.Provider(AppearancePlan.Capability));

        foreach (string capability in new[] { FirstRunPlan.Capability, SettingsSearchPlan.Capability, StartupUpdatePlan.Capability })
        {
            using (host.Acquire(capability))
                Assert.Throws<InvalidOperationException>(() => host.Select(capability, Owner));
            host.Select(capability, Owner);
            Assert.Equal(Owner, host.Provider(capability));
        }
        host.Select(AppearancePlan.Capability, Owner);
        Assert.Equal(Owner, host.Provider(AppearancePlan.Capability));
    }

    [Fact]
    public void SafeModeIgnoresSavedSelectionsAndStaysReadOnly()
    {
        WriteProfile(Profile, AppearancePlan.Capability, Owner + "@1.0.0");
        string before = File.ReadAllText(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using var defaults = new DefaultServiceBundle(safe);
        using var appearance = safe.RegisterAdapter<AppearancePlan>(AppearancePlan.Capability, Owner,
            Plan<AppearancePlan>("rule-appearance", AppearancePlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { AppearancePlan.Capability });
        using var wizard = safe.RegisterAdapter<FirstRunPlan>(FirstRunPlan.Capability, Owner,
            Plan<FirstRunPlan>("rule-first-run", FirstRunPlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { FirstRunPlan.Capability });
        using var search = safe.RegisterAdapter<SettingsSearchPlan>(SettingsSearchPlan.Capability, Owner,
            Plan<SettingsSearchPlan>("rule-settings-search", SettingsSearchPlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { SettingsSearchPlan.Capability });
        using var notice = safe.RegisterAdapter<StartupUpdatePlan>(StartupUpdatePlan.Capability, Owner,
            Plan<StartupUpdatePlan>("rule-update-notice", StartupUpdatePlan.Capability),
            "1.0.0", Array.Empty<string>(), new[] { StartupUpdatePlan.Capability });
        Assert.True(safe.SafeMode);
        Assert.Same(AppearancePlan.Default, AppearancePlan.Current(safe));
        Assert.Same(FirstRunPlan.Default, FirstRunPlan.Current(safe));
        Assert.Same(SettingsSearchPlan.Default, SettingsSearchPlan.Current(safe));
        Assert.Equal("off", StartupUpdatePlan.Current(safe).Kind);
        Assert.Equal("tipcl.appearance", safe.Provider(AppearancePlan.Capability));
        Assert.Equal("tipcl.first.run", safe.Provider(FirstRunPlan.Capability));
        Assert.Equal("tipcl.settings.search", safe.Provider(SettingsSearchPlan.Capability));
        Assert.Equal("tipcl.update.notice", safe.Provider(StartupUpdatePlan.Capability));
        Assert.Throws<InvalidOperationException>(() => safe.Select(AppearancePlan.Capability, Owner));
        Assert.Throws<InvalidOperationException>(() => safe.Select(FirstRunPlan.Capability, Owner));
        Assert.Throws<InvalidOperationException>(() => safe.Select(SettingsSearchPlan.Capability, Owner));
        Assert.Throws<InvalidOperationException>(() => safe.Select(StartupUpdatePlan.Capability, Owner));
        Assert.Equal(before, File.ReadAllText(Profile));
    }
}
