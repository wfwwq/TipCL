using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only the host contacts the two approved sources. Rules never receive queries or project data.</summary>
public sealed partial class DownloadSearchPolicy
{
    public const string Capability = "service.download.search";
    public string Kind { get; }
    public bool Available => Kind != "off";
    internal int PerSource { get; }
    private readonly bool _curseFirst, _mergeTitles;
    private readonly int _limit;
    private readonly string _rank;

    internal static readonly DownloadSearchPolicy Standard = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "catalog-search.json"),
        "129ce5470029b04a43e6d126dcfdea0ef510aeab0ce7c0c1efe5f02e2c19b66c",
        spec => ProviderManifest.SearchRules(spec, "publisher"),
        new DownloadSearchPolicy("off", DownloadSourceChoice.Auto, false, 0, 0, "", false));

    public static DownloadSearchPolicy Current(CompositionHost host) =>
        host.Resolve<IDownloadSearchPolicy>(Capability) as DownloadSearchPolicy ?? Standard;

    internal static DownloadSearchPolicy Require()
    {
        var policy = Current(CompositionHost.Current);
        if (!policy.Available)
            throw new InvalidOperationException(I18nCore.Tr("内容搜索扩展不可用，请在扩展系统中恢复或重新选择。"));
        return policy;
    }

    private void CheckCurrent()
    {
        if (!ReferenceEquals(this, Current(CompositionHost.Current)))
            throw new InvalidOperationException(I18nCore.Tr("搜索规则已变更，请重新搜索。"));
    }

    internal string SelectSource(string requested, string kind)
    {
        if (kind == "world") return "curseforge";
        if (requested.StartsWith("curse", StringComparison.Ordinal)) return "curseforge";
        if (requested.StartsWith("modrinth", StringComparison.Ordinal)) return "modrinth";
        if (requested != "" && requested != "all" && requested != "全部")
            throw new ValueError("Unknown catalog source.");
        return Source switch
        {
            DownloadSourceChoice.Modrinth => "modrinth",
            DownloadSourceChoice.CurseForge => "curseforge",
            _ => "all"
        };
    }

    internal List<object> Find(DownloadManager dm, string kind, object query, object source, PyDict extra,
        bool allowOfflineList = false)
    {
        extra ??= new PyDict();
        dm ??= new DownloadManager(2L);
        kind = Py.Lower((Py.Or(kind, "mod") as string) ?? "mod");
        if (!CatalogFiles.KIND_CF.TryGetValue(kind, out var cf)) throw new ValueError("Unknown catalog kind.");
        string selected = SelectSource(Py.Lower(Py.Strip(Py.Str(Py.Or(source, extra["source"], "")))), kind);
        string version = CatalogFiles._game_version(extra);
        object label = Py.Or(extra["category"], extra["type"], "");
        string text = Py.Strip(Py.S(query));
        var categories = CatalogFiles.CategoryFacets(label);
        var results = Gather(kind, selected, text,
            () => kind == "mod" ? Mods.SearchMods(dm, text, PerSource, version, categories)
                : Mods.SearchModrinthProjects(dm, text, CatalogFiles.KIND_MR[kind], PerSource, version, categories),
            () => CatalogFiles.SearchCurseForge(dm, text, cf, version, label, PerSource),
            allowOfflineList);

        var hits = new List<object>(results.Count);
        foreach (PyDict row in results)
        {
            var hit = CatalogFiles.HitRow(row, Py.S(row["source"]));
            if (row["source"] is "curseforge")
                hit["description"] = Py.Or(row["summary"], hit["description"]);
            hits.Add(hit);
        }
        return hits;
    }

    // On partial network failure keep the other source's results. A failed query is not an empty result.
    internal List<object> Gather(string kind, string selected, string text, Func<List<object>> modrinth,
        Func<List<object>> curseforge, bool allowOfflineList = false)
    {
        var sources = selected != "all" ? new[] { selected } : _curseFirst
            ? new[] { "curseforge", "modrinth" } : new[] { "modrinth", "curseforge" };
        var hits = new List<object>();
        Exception? failure = null;
        bool responded = false;
        foreach (string source in sources)
        {
            CheckCurrent();
            List<object> rows;
            try { rows = source == "modrinth" ? modrinth() : curseforge(); }
            catch (Exception ex) when (ex is ModError or ModpackError or DownloadError or NetError or IOException or System.Net.Http.HttpRequestException)
            {
                failure ??= ex;
                continue;
            }
            responded = true;
            foreach (PyDict row in rows)
            {
                row["source"] = source;
                hits.Add(row);
            }
        }
        if (!responded && !allowOfflineList && failure != null)
            ExceptionDispatchInfo.Capture(failure).Throw();
        return Rank(hits, text, kind, selected);
    }

    internal List<object> Rank(IEnumerable<object> hits, string text, string kind, string selected, bool curated = false)
    {
        CheckCurrent();
        var rows = hits.Cast<PyDict>().Where(row => selected == "all" || Py.S(row["source"]) == selected);
        if (selected == "all" && _rank == "source")
            rows = rows.OrderByDescending(row => row["source"] as string == (_curseFirst ? "curseforge" : "modrinth"));

        var ranked = _rank switch
        {
            "relevance" when !curated => Mods.RankHits(rows, text, kind).Cast<PyDict>(),
            "downloads" => rows.OrderByDescending(row => Py.Int(Py.Or(row["downloads"], 0L))),
            _ => rows
        };
        var result = new List<object>();
        var projects = new HashSet<(string, string)>();
        var titles = new Dictionary<(string, string), string>();
        int mr = 0, cf = 0;
        foreach (var row in ranked)
        {
            string source = Py.S(row["source"]);
            if (source is not ("modrinth" or "curseforge")) continue;
            if ((source == "modrinth" ? mr : cf) >= PerSource) continue;
            var project = Py.S(Py.Or(row["slug"], row["id"], ""));
            if (project.Length != 0 && !projects.Add((source, project))) continue;
            if (_mergeTitles)
            {
                var title = Py.S(Py.Or(row["title"], row["name"])).Trim().ToUpperInvariant();
                var author = Py.S(row["author"]).Trim().ToUpperInvariant();
                if (title is not ("" or "?") && author is not ("" or "?"))
                {
                    if (titles.TryGetValue((title, author), out var other) && other != source) continue;
                    titles[(title, author)] = source;
                }
            }
            result.Add(row);
            if (result.Count == _limit) break;
            if (source == "modrinth") mr++; else cf++;
        }
        return result;
    }
}

public static partial class ProviderManifest
{
    internal static DownloadSearchPolicy SearchRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "sources", "perSource", "limit", "rank", "merge");
        var sources = Items(spec.Get("sources"), 2);
        if (sources.Count == 0 || sources.Any(s => s is not ("modrinth" or "curseforge")) ||
            sources.Distinct().Count() != sources.Count ||
            spec.Get("perSource") is not long count || count is < 1 or > 30 ||
            spec.Get("limit") is not long limit || limit is < 1 or > 60 ||
            spec.Get("rank") is not ("source" or "relevance" or "downloads") ||
            spec.Get("merge") is not ("project" or "title-author"))
            throw Error("invalid catalog search rules");
        var choice = sources.Count == 2 ? DownloadSourceChoice.Auto :
            sources[0] is "modrinth" ? DownloadSourceChoice.Modrinth : DownloadSourceChoice.CurseForge;
        return new DownloadSearchPolicy(kind, choice, sources[0] is "curseforge", (int)count, (int)limit,
            (string)spec["rank"], spec["merge"] is "title-author");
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
