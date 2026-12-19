using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public sealed class CatalogFavoritesPlan
{
    public const string Capability = "service.catalog.favorites";
    public string Kind { get; }
    public bool Available => Kind != "off";
    internal bool InsertFirst { get; }
    private readonly string[] _order;
    private readonly bool _legacyLast;

    internal CatalogFavoritesPlan(string kind, string[] order, bool legacyLast, bool insertFirst)
    {
        Kind = kind;
        _order = order;
        _legacyLast = legacyLast;
        InsertFirst = insertFirst;
    }

    private static readonly CatalogFavoritesPlan Off = new("off", Array.Empty<string>(), false, false);
    public static CatalogFavoritesPlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "catalog-favorites.json"),
        "01149d189bb0afc4ca33d691c39da0d1a571686132592bda2fb7d43eee604825",
        spec => ProviderManifest.FavoriteRules(spec, "publisher"), Off);

    public static CatalogFavoritesPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    internal static CatalogFavoritesPlan Require()
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available) throw new InvalidOperationException(I18nCore.Tr("收藏扩展不可用，请在扩展系统中恢复或重新选择。"));
        return plan;
    }

    // Sort a projection only. Changing the active provider must never reorder the stored list.
    internal List<object> Present(List<object> rows)
    {
        // A non-object in saved data is not a favorite; omit it without removing it from storage.
        IEnumerable<PyDict> result = rows.OfType<PyDict>();
        foreach (string field in _order.Reverse())
            result = result.OrderBy(row => Py.S(row[field]), StringComparer.OrdinalIgnoreCase);
        if (_legacyLast) result = result.OrderBy(row => !Py.Truthy(row["kind"]));
        return result.Cast<object>().ToList();
    }
}

public static partial class ProviderManifest
{
    internal static CatalogFavoritesPlan FavoriteRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "order", "legacy", "insert");
        var order = Items(spec.Get("order"), 3);
        if (order.Any(field => field is not ("name" or "source" or "kind")) || order.Distinct().Count() != order.Count ||
            spec.Get("legacy") is not ("inline" or "last") || spec.Get("insert") is not ("first" or "last"))
            throw Error("invalid favorite ordering");
        return new CatalogFavoritesPlan(source, order.Cast<string>().ToArray(),
            spec.Get("legacy") is "last", spec.Get("insert") is "first");
    }
}
