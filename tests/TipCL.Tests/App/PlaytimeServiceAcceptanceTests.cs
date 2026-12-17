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
public sealed class PlaytimeServiceAcceptanceTests : IDisposable
{
    private const string FormatCap = "service.playtime";
    private const string PlanCap = "service.playtime.summary";
    private const string Owner = "community.acceptance.playtime";
    private readonly string _original = Utils.ROOT;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-s1-playtime-").FullName;
    private string Profile => Path.Combine(_home, "composition.json");
    private string Ledger => Path.Combine(_home, "playtime.json");

    public PlaytimeServiceAcceptanceTests()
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

    private static PlaytimeFormat Rules(bool seconds) =>
        new("rules", PlaytimeFormat.Units.Words, seconds);

    [Fact]
    public void FormatAlternativeIsSelectableReversibleSafeAndPending()
    {
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);
        string normal = PlaytimeFormat.Standard.Kind == "publisher" ? "1 小时 1 分钟" : "3661 秒";

        // A: the shared formatting entry resolves the registered default.
        Assert.Equal("tipcl.playtime", host.Provider(FormatCap));
        Assert.Equal(normal, Playtime.FormatDuration(3661L));

        var adapter = host.RegisterAdapter<PlaytimeFormat>(FormatCap, Owner, Rules(true),
            "1.0.0", Array.Empty<string>(), new[] { FormatCap });

        // F: a held lease blocks this capability, an unrelated one stays switchable.
        using (host.Acquire(FormatCap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(FormatCap, Owner));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        // B: the selected rules change the real formatting output.
        host.Select(FormatCap, Owner + "@1.0.0");
        Assert.Equal(Owner, host.Provider(FormatCap));
        Assert.Equal("1 小时 1 分钟 1 秒", Playtime.FormatDuration(3661L));
        Assert.Equal("1 分钟 1 秒", Playtime.FormatDuration(61L));

        // D: safe mode ignores the saved selection and stays read-only.
        byte[] saved = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.playtime", safe.Provider(FormatCap));
            Assert.Equal(normal, Playtime.FormatDuration(3661L));
            Assert.Throws<InvalidOperationException>(() => safe.Select(FormatCap, null));
        }
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        // C: clearing the choice restores the default without touching user files.
        File.WriteAllText(Ledger, """{"instances":{"alpha":{"total":3661}}}""");
        host.Select(FormatCap, null);
        Assert.Equal("tipcl.playtime", host.Provider(FormatCap));
        Assert.Equal(normal, Playtime.FormatDuration(3661L));
        Assert.Equal("""{"instances":{"alpha":{"total":3661}}}""", File.ReadAllText(Ledger));

        // E: a removed or mismatched provider degrades to plain seconds and keeps
        // the unresolved choice in the profile.
        host.Select(FormatCap, Owner + "@1.0.0");
        adapter.Dispose();
        Assert.Contains(FormatCap, host.Pending);
        Assert.Equal("tipcl.playtime", host.Provider(FormatCap));
        Assert.Equal("3661 秒", Playtime.FormatDuration(3661L));
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        var cold = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(cold))
        using (new DefaultServiceBundle(cold))
        {
            Assert.Contains(FormatCap, cold.Pending);
            Assert.Equal("3661 秒", Playtime.FormatDuration(3661L));
            using (cold.RegisterAdapter<PlaytimeFormat>(FormatCap, Owner, Rules(true),
                       "1.0.1", Array.Empty<string>(), new[] { FormatCap }))
            {
                Assert.Contains(FormatCap, cold.Pending);
                Assert.Equal("3661 秒", Playtime.FormatDuration(3661L));
            }
            using var restored = cold.RegisterAdapter<PlaytimeFormat>(FormatCap, Owner, Rules(true),
                "1.0.0", Array.Empty<string>(), new[] { FormatCap });
            Assert.Empty(cold.Pending);
            Assert.Equal("1 小时 1 分钟 1 秒", Playtime.FormatDuration(3661L));
            Assert.Equal(saved, File.ReadAllBytes(Profile));
        }
    }

    private byte[] Seed()
    {
        DateTime noon = DateTime.Today.AddHours(12);
        PyDict Row(string version, int days, int hours, long seconds) =>
            PyDict.Of("version", version, "start", new DateTimeOffset(noon.AddDays(-days).AddHours(hours)).ToUnixTimeSeconds(),
                "duration", seconds);
        var alpha = PyDict.Of("total", 4321L, "versions", PyDict.Of("v1", 2041L, "v2", 2100L, "v3", 180L),
            "sessions", new List<object>
            {
                Row("v1", 31, 0, 600), Row("v1", 2, 0, 400), Row("v2", 2, 1, 900),
                Row("v2", 1, 0, 1200), Row("v3", 1, 2, 180)
            });
        var beta = PyDict.Of("total", 3000L, "versions", PyDict.Of("v4", 3000L),
            "sessions", new List<object> { Row("v4", 2, 0, 500) });
        Utils.WriteJson(Ledger, PyDict.Of("instances", PyDict.Of("alpha", alpha, "beta", beta)));
        return File.ReadAllBytes(Ledger);
    }

    [Fact]
    public void SummaryAlternativeIsSelectableReversibleSafeAndPending()
    {
        byte[] ledger = Seed();
        long normal = PlaytimePlan.Default.Kind == "publisher" ? 7321L : 0L;
        var host = new CompositionHost(Profile);
        using var scope = CompositionHost.UseForTests(host);
        using var services = new DefaultServiceBundle(host);

        // A: every report entry resolves the registered default.
        Assert.Equal("tipcl.playtime.summary", host.Provider(PlanCap));
        Assert.Equal(normal == 0L, !Playtime.SummaryAvailable);
        Assert.Equal(normal, Playtime.GetTotalPlaytime());
        Assert.Equal(normal == 0L ? 0L : 4321L, Assert.IsType<PyDict>(Playtime.GetPlaytime("alpha"))["total"]);
        Assert.Equal(new[] { "alpha", "beta" }, Assert.IsType<PyDict>(Playtime.GetAllPlaytime()).Keys);

        var rule = new PlaytimePlan.Rule(300, 1200, 0, true);
        var adapter = host.RegisterAdapter<PlaytimePlan>(PlanCap, Owner,
            new PlaytimePlan("rules", PlaytimePlan.Aggregate.Sum, new[] { rule }),
            "1.0.0", Array.Empty<string>(), new[] { PlanCap });

        // F: a held lease blocks this capability, an unrelated one stays switchable.
        using (host.Acquire(PlanCap))
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(PlanCap, Owner));
            host.Select("service.news", "tipcl.news.cached");
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        }

        // B: the selected rules change totals, versions and runtime reports.
        host.Select(PlanCap, Owner + "@1.0.0");
        Assert.True(Playtime.FilteredSummary);
        Assert.Equal(3600L, Playtime.GetTotalPlaytime());
        var alpha = Assert.IsType<PyDict>(Playtime.GetPlaytime("alpha"));
        Assert.Equal(3100L, alpha["total"]);
        Assert.Equal(new object[] { 1000L, 2100L },
            Assert.IsType<PyDict>(alpha["versions"]).Values.Cast<object>().ToArray());
        Assert.Equal(new[] { "alpha", "beta" }, Assert.IsType<PyDict>(Playtime.GetAllPlaytime()).Keys);
        string filtered = Playtime.FormatSummary(alpha["total"]);
        Assert.Contains(" · ", filtered);
        Assert.EndsWith(Playtime.FormatDuration(alpha["total"]), filtered);

        // D: safe mode ignores the saved selection and refuses changes.
        byte[] saved = File.ReadAllBytes(Profile);
        var safe = new CompositionHost(Profile, safeMode: true);
        using (CompositionHost.UseForTests(safe))
        using (new DefaultServiceBundle(safe))
        {
            Assert.Equal("tipcl.playtime.summary", safe.Provider(PlanCap));
            Assert.Equal(normal, Playtime.GetTotalPlaytime());
            Assert.False(Playtime.FilteredSummary);
            Assert.Throws<InvalidOperationException>(() => safe.Select(PlanCap, null));
        }
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        // C: clearing restores the stored lifetime total and leaves the ledger alone.
        host.Select(PlanCap, null);
        Assert.Equal(normal, Playtime.GetTotalPlaytime());
        Assert.False(Playtime.FilteredSummary);
        Assert.Equal(ledger, File.ReadAllBytes(Ledger));

        // E: a removed or mismatched provider yields an empty report and a caption,
        // never the unfiltered ledger under the replacement's name.
        host.Select(PlanCap, Owner + "@1.0.0");
        adapter.Dispose();
        Assert.Contains(PlanCap, host.Pending);
        Assert.False(Playtime.SummaryAvailable);
        Assert.Equal(0L, Playtime.GetTotalPlaytime());
        Assert.Empty(Assert.IsType<PyDict>(Playtime.GetAllPlaytime()));
        Assert.Equal(Playtime.SummaryLabel, Playtime.FormatSummary(3661L));
        Assert.Equal(saved, File.ReadAllBytes(Profile));

        var cold = new CompositionHost(Profile);
        using (CompositionHost.UseForTests(cold))
        using (new DefaultServiceBundle(cold))
        {
            Assert.Contains(PlanCap, cold.Pending);
            Assert.False(Playtime.SummaryAvailable);
            using (cold.RegisterAdapter<PlaytimePlan>(PlanCap, Owner,
                       new PlaytimePlan("rules", PlaytimePlan.Aggregate.Sum, new[] { rule }),
                       "1.0.1", Array.Empty<string>(), new[] { PlanCap }))
            {
                Assert.Contains(PlanCap, cold.Pending);
                Assert.False(Playtime.SummaryAvailable);
            }
            using var restored = cold.RegisterAdapter<PlaytimePlan>(PlanCap, Owner,
                new PlaytimePlan("rules", PlaytimePlan.Aggregate.Sum, new[] { rule }),
                "1.0.0", Array.Empty<string>(), new[] { PlanCap });
            Assert.Empty(cold.Pending);
            Assert.Equal(3600L, Playtime.GetTotalPlaytime());
            Assert.Equal(ledger, File.ReadAllBytes(Ledger));
        }
    }
}
