using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>The source API owns IDs, URLs and payloads; these rules can only filter and order its rows.</summary>
public sealed class CatalogFilesPlan
{
    public const string Capability = "service.catalog.files";
    public string Kind { get; }
    public bool Available => Kind != "off";
    public int VisibleRows { get; }
    internal bool RetryUnfiltered { get; }
    private readonly string[] _order;
    private readonly bool _includeUnknown;

    internal CatalogFilesPlan(string kind, string[] order, bool includeUnknown, bool retry, int visibleRows)
    {
        Kind = kind;
        _order = order;
        _includeUnknown = includeUnknown;
        RetryUnfiltered = retry;
        VisibleRows = visibleRows;
    }

    private static readonly CatalogFilesPlan Off = new("off", Array.Empty<string>(), false, false, 0);
    public static CatalogFilesPlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "catalog-files.json"),
        "4eb802eee4300d894f59c55eadd9f3f58ba46b6c6d8ef9ab51972e8e23d70f78",
        spec => ProviderManifest.FileRules(spec, "publisher"), Off);

    public static CatalogFilesPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    public static CatalogFilesPlan Require()
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available) throw new InvalidOperationException(I18nCore.Tr("目录版本扩展不可用，请在扩展系统中恢复或重新选择。"));
        return plan;
    }

    public void CheckCurrent()
    {
        if (!ReferenceEquals(this, Current(CompositionHost.Current)))
            throw new InvalidOperationException(I18nCore.Tr("目录版本规则已变更，请重新选择。"));
    }

    public bool Matches(IEnumerable<string>? games, IEnumerable<string>? loaders, string? game, string? loader)
    {
        bool Match(IEnumerable<string>? tags, string? query, StringComparer comparer) =>
            string.IsNullOrEmpty(query) || (tags == null || !tags.Any() ? _includeUnknown : tags.Contains(query, comparer));
        return Available && Match(games, game, StringComparer.Ordinal) &&
            Match(loaders, loader, StringComparer.OrdinalIgnoreCase);
    }

    internal List<object> Apply(List<object> files, string? game, string? loader)
    {
        CheckCurrent();
        IEnumerable<PyDict> rows = files.Cast<PyDict>();
        if (!RetryUnfiltered && (!string.IsNullOrEmpty(game) || !string.IsNullOrEmpty(loader)))
            rows = rows.Where(row => Matches(Py.ListOr(row["game_versions"]).OfType<string>(),
                Py.ListOr(row["loaders"]).OfType<string>(), game, loader));

        // Stable sorts, least significant first. Exact ties keep the source's order.
        foreach (string field in _order.Reverse())
            rows = field switch
            {
                "release" => rows.OrderByDescending(row => row["release_type"] is "release"),
                "downloads" => rows.OrderByDescending(row => Py.Int(row["downloads"])),
                "date" => rows.OrderByDescending(row => Py.S(row["date"]), StringComparer.Ordinal),
                _ => throw new InvalidOperationException(field)
            };
        return rows.Cast<object>().ToList();
    }
}

public static partial class ProviderManifest
{
    internal static CatalogFilesPlan FileRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "order", "unknownLabels", "retryUnfiltered", "visibleRows");
        var order = Items(spec.Get("order"), 3);
        if (order.Any(key => key is not ("release" or "downloads" or "date")) || order.Distinct().Count() != order.Count ||
            spec.Get("unknownLabels") is not ("include" or "exclude") ||
            spec.Get("retryUnfiltered") is not bool retry ||
            spec.Get("visibleRows") is not long rows || rows < 1 || rows > 200)
            throw Error("invalid catalog file rules");
        return new CatalogFilesPlan(source, order.Cast<string>().ToArray(),
            spec.Get("unknownLabels") is "include", retry, (int)rows);
    }
}
