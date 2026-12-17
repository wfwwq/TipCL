using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Plugins;

/// <summary>Data-only session selection. Rules see elapsed time and age, never an instance,
/// a version, a file or an account. Storage, clocks and process lifetime stay in the launcher.</summary>
internal sealed class PlaytimePlan
{
    internal const string Capability = "service.playtime.summary";
    internal enum Aggregate { Ledger, Sum, LongestPerDay }
    internal readonly struct Rule
    {
        internal readonly long Min, Max, Days;
        internal readonly bool Include;
        internal Rule(long min, long max, long days, bool include) =>
            (Min, Max, Days, Include) = (min, max, days, include);
    }

    private readonly Rule[] _rules;
    internal string Kind { get; }
    internal bool Available => Kind != "off";
    internal Aggregate Mode { get; }

    internal PlaytimePlan(string source, Aggregate mode, Rule[] rules) =>
        (Kind, Mode, _rules) = (source, mode, rules);

    internal bool Matches(long seconds, long age)
    {
        foreach (var rule in _rules)
            if (seconds >= rule.Min && seconds <= rule.Max &&
                (rule.Days == 0 || (age >= 0 && age < rule.Days * 86400L))) return rule.Include;
        return false;
    }

    private static readonly PlaytimePlan Off = new("off", Aggregate.Sum, Array.Empty<Rule>());
    internal static PlaytimePlan Default { get; } = Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "playtime-summary.json"));
    internal static PlaytimePlan Load(string path) => OfficialPlan.Load(path,
        "196abe2ed7d57e9c03598dd666c374af448690ece8bdd317cd7d4a7ee9c96ebb",
        spec => ProviderManifest.PlaytimeRules(spec, "publisher"), Off);
    internal static PlaytimePlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);
}

public static partial class ProviderManifest
{
    internal static PlaytimePlan PlaytimeRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "schema", "aggregate", "rules");
        if (spec.Get("capability") is not PlaytimePlan.Capability || spec.Get("schema") is not 1L)
            throw Error("invalid playtime summary contract");
        var mode = spec.Get("aggregate") switch
        {
            "ledger" => PlaytimePlan.Aggregate.Ledger,
            "sum" => PlaytimePlan.Aggregate.Sum,
            "longestPerDay" => PlaytimePlan.Aggregate.LongestPerDay,
            _ => throw Error("invalid playtime aggregate")
        };
        var raw = Items(spec.Get("rules"), 16);
        if (raw.Count == 0) throw Error("missing playtime rules");
        long Bound(PyDict row, string field, long fallback, long limit)
        {
            if (!row.ContainsKey(field)) return fallback;
            if (row[field] is not long value || value <= 0 || value > limit) throw Error("invalid playtime bound");
            return value;
        }

        var seen = new HashSet<(long, long, long)>();
        var rules = raw.Select((item, index) =>
        {
            var row = Object(item);
            Fields(row, "minSeconds", "maxSeconds", "withinDays", "include");
            if (row.Get("include") is not bool include || (row.Count == 1) != (index == raw.Count - 1))
                throw Error("expected a final unconditional playtime rule");
            var min = Bound(row, "minSeconds", 1, 31536000);
            var max = Bound(row, "maxSeconds", long.MaxValue, 31536000);
            var days = Bound(row, "withinDays", 0, 3650);
            if (min > max || !seen.Add((min, max, days))) throw Error("invalid or duplicate playtime range");
            return new PlaytimePlan.Rule(min, max, days, include);
        }).ToArray();
        // Historic totals can cover sessions no longer present in the bounded ledger.
        // Filtering those unknown records or inferring their dates would invent data.
        if (mode == PlaytimePlan.Aggregate.Ledger && (rules.Length != 1 || !rules[0].Include))
            throw Error("lifetime totals cannot be filtered");
        return new PlaytimePlan(source, mode, rules);
    }
}
