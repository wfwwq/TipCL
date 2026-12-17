using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Plugins;

/// <summary>Ranking only: plans cannot see IDs, queries, package locations or installation receipts.</summary>
public sealed class MarketBrowsePlan
{
    public const string Capability = "service.market.browse";
    public string Kind { get; }
    private readonly string[] _cards, _index;

    internal MarketBrowsePlan(string kind, string[] cards, string[] index)
    {
        Kind = kind;
        _cards = cards;
        _index = index;
    }

    // Keep browsing usable if the publisher file or a reviewed selection is unavailable.
    private static readonly MarketBrowsePlan Rescue = new("rescue", new[] { "updates" }, Array.Empty<string>());
    public static MarketBrowsePlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "market-browse.json"),
        "565b530899d267ea9db269d1f1035533408415c38c291ec81e0d92ac4c543c76", spec => ProviderManifest.MarketBrowseRules(spec, "publisher"), Rescue);

    public static MarketBrowsePlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Rescue);

    private static int Rank(string[] keys, bool updates, bool installed, bool declarative)
    {
        int rank = 0;
        foreach (string key in keys)
            rank = rank * 2 + ((key switch { "updates" => updates, "installed" => installed, _ => declarative }) ? 1 : 0);
        return rank;
    }

    internal int CardRank(bool updates, bool installed, bool declarative) =>
        Rank(_cards, updates, installed, declarative);

    // Run only on copies created by Rows, never on the installer's canonical source order.
    internal List<object> PresentIndex(List<object> rows)
    {
        if (_index.Length == 0) return rows;
        return rows.Cast<PyDict>().OrderByDescending(row => Rank(_index, Py.Truthy(row.Get("updatable")),
            Py.Truthy(row.Get("installed")), row.Get("runtime") is "declarative")).Cast<object>().ToList();
    }
}

public static partial class ProviderManifest
{
    internal static MarketBrowsePlan MarketBrowseRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "cards", "index");
        string[] Keys(string field)
        {
            var list = Items(spec.Get(field), 3);
            if (list.Any(k => k is not ("updates" or "installed" or "declarative")) ||
                list.Distinct().Count() != list.Count)
                throw Error("invalid market ranking");
            return list.Cast<string>().ToArray();
        }
        return new MarketBrowsePlan(source, Keys("cards"), Keys("index"));
    }
}
