using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CrashAuthServiceAcceptanceTests : IDisposable
{
    private const string CrashCap = "service.crash.diagnosis";
    private const string AuthCap = "service.auth.status";
    private const string Owner = "community.acceptance.crash";
    private const string Mixed = "java.lang.OutOfMemoryError\nhas been compiled by a more recent version of the Java Runtime (class file version 55.0)";
    private readonly string _original = Utils.ROOT;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-s1-crash-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");

    public CrashAuthServiceAcceptanceTests()
    {
        Utils.SetRoot(_home);
        Config.Reset();
    }

    public void Dispose()
    {
        Utils.SetRoot(_original);
        Config.Reset();
        Directory.Delete(_home, true);
    }

    private static CrashPlan Rules() => new("rules", new[]
    {
        new[]
        {
            new CrashPlan.Rule(CrashFact.ClassVersion55, "need_java11",
                Array.Empty<CrashFact>(), Array.Empty<CrashFact>())
        }
    });

    private static string[] Codes(PyDict report) =>
        Py.ListOr(report.Get("reasons")).Cast<PyDict>().Select(row => Py.S(row.Get("code"))).ToArray();

    [Fact]
    public void CrashDiagnosisAlternativeIsSelectableReversibleSafeAndPending()
    {
        var game = new Instance(Instances.RootName());
        game.EnsureStandardDirs();
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);
        PyDict Analyze() => Crash.AnalyzeLaunch(game, 13L, Mixed.Split('\n'), version: "1.20.1");

        // A: the same analysis entry used by launch and the crash page resolves the default.
        Assert.Equal("tipcl.crash.diagnosis", host.Provider(CrashCap));
        var report = Analyze();
        Assert.Equal("publisher", report["diagnosis"]);
        Assert.Equal(new[] { "oom", "need_java11" }, Codes(report));
        Assert.True(Py.Truthy(report["is_crash"]));
        Assert.Equal(13L, report["exit_code"]);

        var adapter = host.RegisterAdapter<CrashPlan>(CrashCap, Owner, Rules(),
            "1.0.0", Array.Empty<string>(), new[] { CrashCap });

        // F: a held lease blocks this capability, an unrelated one stays switchable.
        using (host.Acquire(CrashCap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(CrashCap, Owner));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        // B: the selected recipe changes the reasons and the report source.
        host.Select(CrashCap, Owner + "@1.0.0");
        Assert.Equal(Owner, host.Provider(CrashCap));
        report = Analyze();
        Assert.Equal("rules", report["diagnosis"]);
        Assert.Equal("need_java11", Assert.Single(Codes(report)));
        Assert.True(Py.Truthy(report["is_crash"]));

        // D: safe mode ignores the saved selection and refuses writes.
        byte[] saved = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.crash.diagnosis", safe.Provider(CrashCap));
            Assert.Equal("publisher", Crash.AnalyzeLaunch(game, 13L, Mixed.Split('\n'), version: "1.20.1")["diagnosis"]);
            Assert.Throws<InvalidOperationException>(() => safe.Select(CrashCap, null));
        }
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        // C: clearing the choice restores the default diagnosis; the log and settings
        // files are never rewritten by diagnosis.
        string log = Path.Combine(Directory.CreateDirectory(Path.Combine(game.path, "logs")).FullName, "latest.log");
        File.WriteAllText(log, Mixed);
        host.Select(CrashCap, null);
        Assert.Equal(new[] { "oom", "need_java11" }, Codes(Analyze()));
        Assert.Equal(Mixed, File.ReadAllText(log));

        // E: a removed, missing or mismatched provider keeps the crash report itself
        // and only disables authored reasons.
        host.Select(CrashCap, Owner + "@1.0.0");
        adapter.Dispose();
        Assert.Contains(CrashCap, host.Pending);
        Assert.Equal("tipcl.crash.diagnosis", host.Provider(CrashCap));
        report = Analyze();
        Assert.Equal("off", report["diagnosis"]);
        Assert.Empty(Codes(report));
        Assert.True(Py.Truthy(report["is_crash"]));
        Assert.Equal(13L, report["exit_code"]);
        Assert.Equal(Mixed, File.ReadAllText(log));
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        var cold = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(cold))
        using (new DefaultServiceBundle(cold))
        {
            Assert.Contains(CrashCap, cold.Pending);
            Assert.Equal("off", Crash.AnalyzeLaunch(game, 13L, Mixed.Split('\n'), version: "1.20.1")["diagnosis"]);
            using (cold.RegisterAdapter<CrashPlan>(CrashCap, Owner, Rules(),
                       "1.0.1", Array.Empty<string>(), new[] { CrashCap }))
            {
                Assert.Contains(CrashCap, cold.Pending);
                Assert.Equal("off", Crash.AnalyzeLaunch(game, 13L, Mixed.Split('\n'), version: "1.20.1")["diagnosis"]);
            }
            using var restored = cold.RegisterAdapter<CrashPlan>(CrashCap, Owner, Rules(),
                "1.0.0", Array.Empty<string>(), new[] { CrashCap });
            Assert.Empty(cold.Pending);
            Assert.Equal("need_java11", Assert.Single(Codes(
                Crash.AnalyzeLaunch(game, 13L, Mixed.Split('\n'), version: "1.20.1"))));
            Assert.Equal(saved, File.ReadAllBytes(Profile));
        }
    }

    [Fact]
    public void AccountStatusIsTheOnlyProjectionAndRejectsAnyAlternative()
    {
        Utils.WriteJson(Auth.ACCOUNTS_FILE, PyDict.Of("active", "One", "accounts", new List<object>
        {
            PyDict.Of("name", "One", "type", "offline", "uuid", "one-uuid"),
            PyDict.Of("name", "Two", "type", "offline", "uuid", "two-uuid")
        }));
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);

        // A: AccountManager status rows are projected through the selected provider.
        Assert.Equal("tipcl.auth", host.Provider(AuthCap));
        var rows = new AccountManager().StatusRows().Cast<PyDict>().ToArray();
        Assert.Equal(new[] { "One", "Two" }, rows.Select(row => Py.S(row.Get("name"))).ToArray());
        Assert.Equal(new object[] { true, false }, rows.Select(row => row.Get("active")).ToArray());
        Assert.All(rows, row => Assert.Equal(9, row.Count));
        Assert.All(rows, row => Assert.Equal("offline", row["type"]));

        // B/C: account data is a closed system capability. There is no installable
        // alternative: only the one default is registered and adapters are refused.
        Assert.Single(host.Describe(), entry => entry.Capability == AuthCap);
        Assert.DoesNotContain(host.Describe(), entry => entry.Capability == AuthCap && !entry.IsDefault);
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<AccountStatus>(AuthCap,
            "community.acceptance.auth", AccountStatus.Standard, "1.0.0",
            Array.Empty<string>(), new[] { AuthCap }));
        Assert.Throws<InvalidOperationException>(() => host.Select(AuthCap, "community.acceptance.auth"));
        Assert.Equal("tipcl.auth", host.Provider(AuthCap));

        // D: safe mode projects the same account rows and does not permit selection.
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.auth", safe.Provider(AuthCap));
            Assert.Equal(new[] { "One", "Two" },
                new AccountManager().StatusRows().Cast<PyDict>().Select(row => Py.S(row.Get("name"))).ToArray());
            Assert.Throws<InvalidOperationException>(() => safe.Select(AuthCap, null));
        }

        // E: the projection owns no settings or provider file, so a missing or corrupt
        // provider cannot exist; a corrupt account store is handled by AccountManager
        // (preserved on disk, no exception from the projection).
        byte[] accounts = File.ReadAllBytes(Auth.ACCOUNTS_FILE);
        File.WriteAllText(Auth.ACCOUNTS_FILE, "{");
        var damaged = new AccountManager();
        Assert.True(damaged.LoadFailed);
        Assert.Empty(damaged.StatusRows());
        Assert.Equal("{", File.ReadAllText(Auth.ACCOUNTS_FILE));
        File.WriteAllBytes(Auth.ACCOUNTS_FILE, accounts);
        Assert.False(File.Exists(Profile));
    }
}
