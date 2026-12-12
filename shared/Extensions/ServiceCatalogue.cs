using System;
using System.Collections.Generic;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Project discovery, independent from installing a hit. Only default/all searches
/// can be narrowed. A world's sole supported backend and an explicit user source
/// keep their original meaning. The trusted host remains the only HTTP adapter.
/// </summary>
public sealed partial class DownloadSearchPolicy
{
    internal static readonly DownloadSearchPolicy Standard = new(DownloadSourceChoice.Auto);

    internal string SelectSource(string requested, string kind)
    {
        if (kind == "world" || (requested != "" && requested != "all" && requested != "全部"))
            return requested;
        return Source switch
        {
            DownloadSourceChoice.Modrinth => "modrinth",
            DownloadSourceChoice.CurseForge => "curseforge",
            _ => requested
        };
    }

    internal List<object> Find(DownloadManager dm, string kind, object query, object source, PyDict extra)
    {
        extra ??= new PyDict();
        dm ??= new DownloadManager(2L);
        kind = Py.Lower((Py.Or(kind, "mod") as string) ?? "mod");
        string requested = Py.Lower(Py.Str(Py.Or(source, extra["source"], "")));
        string selected = SelectSource(requested, kind);
        bool all = selected == "" || selected == "all" || selected == "全部";
        string version = CatalogFiles._game_version(new PyDict(extra)
            { ["game_version"] = Py.Or(extra["game_version"], extra["version"]) });
        object label = Py.Or(extra["category"], extra["type"], "");
        string text = Py.Strip(Py.S(query));
        var hits = new List<object>();

        // A failed source never discards good results from the other source.
        if ((all || selected == "modrinth") && CatalogFiles.KIND_MR.TryGetValue(kind, out string projectType))
        {
            try
            {
                var categories = CatalogFiles.CategoryFacets(label);
                var rows = kind == "mod"
                    ? Mods.SearchMods(dm, text, 30L, version, categories)
                    : Mods.SearchModrinthProjects(dm, text, projectType, 30L, version, categories);
                foreach (PyDict row in rows)
                    hits.Add(CatalogFiles.HitRow(row, "modrinth"));
            }
            catch (Exception) { /* Original best-effort catalogue semantics. */ }
        }
        if (kind == "world" || all || selected.StartsWith("curse", StringComparison.Ordinal))
        {
            try
            {
                long category = CatalogFiles.KIND_CF.TryGetValue(kind, out long cf) ? cf : 6L;
                var rows = CatalogFiles.SearchCurseForge(dm, text, category, version, label);
                foreach (PyDict row in rows)
                {
                    PyDict hit = CatalogFiles.HitRow(row, "curseforge");
                    hit["description"] = Py.Or(row["summary"], hit["description"]);
                    hits.Add(hit);
                }
            }
            catch (Exception) { /* Original best-effort catalogue semantics. */ }
        }
        return Mods.RankHits(hits, text, kind);
    }
}

/// <summary>Only the execution plan varies. HTTP, hashes, targets, retries and cancellation stay in DownloadManager.</summary>
internal sealed class TransferPlan
{
    internal static readonly TransferPlan Standard = new(false);
    private readonly bool _serial;
    internal TransferPlan(bool serial) => _serial = serial;
    internal int WorkerCount(int threads, int count) => _serial ? 1 : Math.Min(threads, Math.Max(1, count));
}

internal sealed class CatalogIndex
{
    internal static readonly CatalogIndex Standard = new();

    internal bool CacheValid(double now, double fetchedAt) => now - fetchedAt < 4 * 60 * 60;

    // Retain the legacy JSON errors, duplicate-last-wins behaviour and order.
    internal PyDict Versions(object manifest)
    {
        var versions = new PyDict();
        foreach (object item in Py.ListOr((manifest as PyDict)?.Get("versions", new List<object>())))
        {
            if (item is string)
                throw new TypeError("string indices must be integers, not 'str'");
            if (item is List<object>)
                throw new TypeError("list indices must be integers or slices, not str");
            if (item is not PyDict record)
            {
                string kind = item == null ? "NoneType" : item is bool ? "bool" :
                    item is long ? "int" : item is double ? "float" : "object";
                throw new TypeError("'" + kind + "' object is not subscriptable");
            }
            versions[Py.Str(record.Req("id"))] = item;
        }
        return versions;
    }

    internal bool IsCurseForge(string explicitSource, bool hasId, bool hasSlug)
    {
        if (explicitSource.StartsWith("curse", StringComparison.Ordinal)) return true;
        if (explicitSource.StartsWith("modrinth", StringComparison.Ordinal)) return false;
        return hasId && !hasSlug;
    }
}
