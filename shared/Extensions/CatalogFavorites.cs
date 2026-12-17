using System;
using System.Collections.Generic;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>Use the same favorite identity on both desktops. Older entries have no known kind.</summary>
public static class CatalogFavorites
{
    private static readonly object Gate = new();

    public static (string Kind, string Source, string Project) Key(
        string? kind, string? source, string? slug, object? id, string? name) => (
        kind ?? "", (source ?? "").ToUpperInvariant(),
        !string.IsNullOrEmpty(slug) ? slug! : Py.Truthy(id) ? Py.Str(id) : name ?? "");

    private static (string Kind, string Source, string Project) Key(PyDict item) =>
        Key(Py.S(item["kind"]), Py.S(item["source"]), Py.S(item["slug"]), item["id"], Py.S(item["name"]));

    public static List<object> List() => CatalogFavoritesPlan.Require().Present(Stored());

    private static List<object> Stored() =>
        Py.ListCtor(Py.Or(Config.CONFIG.Get("catalog_favorites"), new List<object>()));

    public static List<object> Toggle(object value)
    {
        if (value is not PyDict item) throw new AttributeError("'" + Py.TypeName(value) + "' object has no attribute 'get'");
        var key = Key(item);
        if (key.Kind.Length > 0 && !CatalogFiles.KIND_CF.ContainsKey(key.Kind))
            throw new ValueError("Unknown favorite kind: " + key.Kind);
        using var lease = CompositionHost.Current.Acquire(CatalogFavoritesPlan.Capability);
        lock (Gate)
        {
            var plan = CatalogFavoritesPlan.Require();
            var rows = Stored();
            if (rows.RemoveAll(row => row is PyDict saved && Key(saved) == key) == 0)
            {
                var entry = PyDict.Of("name", item["name"], "source", item["source"], "slug", item["slug"], "id", item["id"]);
                if (key.Kind.Length > 0) entry["kind"] = key.Kind;
                rows.Insert(plan.InsertFirst ? 0 : rows.Count, entry);
            }
            var view = plan.Present(rows);
            Config.CONFIG.Set("catalog_favorites", rows);
            Config.CONFIG.Save();
            return view;
        }
    }
}
