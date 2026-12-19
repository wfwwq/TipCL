using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Both clients use the same refresh chain. Cache-only never allocates a
/// downloader, touches a URL or writes the local cache. News owns serialization.
/// </summary>
public sealed partial class NewsPolicy
{
    internal static readonly NewsPolicy CacheFallback = new("fallback", Array.Empty<int>());
    internal static readonly NewsPolicy Standard = LoadPublisher();

    private static NewsPolicy LoadPublisher() => OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "news.json"),
        "2975c484e5d7436e762fb34da6c8d0c0313ec3e19d0055995cd8b9da98b7ee0b", ProviderManifest.PublisherNews, CacheFallback);

    public string Kind { get; }
    private readonly int[] _sources;
    private readonly int _limit;
    private readonly bool _onePerVersion;

    internal NewsPolicy(string kind, int[] sources, int limit = 0, bool onePerVersion = false)
    {
        Kind = kind;
        _sources = sources;
        Mode = sources.Length == 0 ? NewsMode.CacheOnly : NewsMode.Official;
        _limit = limit;
        _onePerVersion = onePerVersion;
    }

    public static NewsPolicy Current(CompositionHost host) =>
        host.ResolveKeepingPending<INewsPolicy>(BusinessServices.News, Standard, CacheFallback) as NewsPolicy ?? CacheFallback;

    internal List<object> Cached()
    {
        var rows = News.ReadCache();
        if (_limit == 0) return rows;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var summary = new List<object>();
        foreach (var item in rows.OfType<PyDict>())
        {
            if (string.IsNullOrWhiteSpace(Py.S(item.Get("title")))) continue;
            string version = Py.S(item.Get("version")).Trim();
            if (_onePerVersion && version.Length != 0 && !seen.Add(version)) continue;
            summary.Add(item);
            if (summary.Count == _limit) break;
        }
        return summary;
    }

    internal List<object> Refresh(DownloadManager dm)
    {
        // A new publisher refresh must still have its verified sidecar.
        // A previous refresh already holding its policy may finish.
        if (_sources.Length == 0 ||
            (Kind == "publisher" && ReferenceEquals(LoadPublisher(), CacheFallback))) return Cached();
        dm ??= new DownloadManager(2L);
        Exception? last = null;
        foreach (int source in _sources)
        {
            try
            {
                var rows = News._rows_from(dm.FetchJson(News.URLS[source], 15L));
                if (rows.Count == 0) continue;
                News.WriteCache(rows);
                return rows;
            }
            catch (Exception ex) { last = ex; }
        }
        var cached = Cached();
        if (cached.Count != 0 || last == null) return cached;
#if NETFRAMEWORK
        // WPF's fetch contract reports the source error when no cache exists.
        ExceptionDispatchInfo.Capture(last).Throw();
#else
        // Avalonia renders a decorative home feed; failure must not fail the page.
        News.LogFailure(last);
#endif
        return cached;
    }
}

public static partial class ProviderManifest
{
    internal static NewsPolicy PublisherNews(PyDict spec)
    {
        Fields(spec, "capability", "sources");
        if (spec.Get("capability") is not "service.news") throw Error("wrong news capability");
        var sources = Items(spec.Get("sources"), 2).Select(item => item switch
        {
            "primary" => 0, "legacy" => 1, _ => throw Error("unknown official news source")
        }).ToArray();
        if (sources.Length == 0 || sources.Distinct().Count() != sources.Length) throw Error("invalid source order");
        return new NewsPolicy("publisher", sources);
    }

    internal static NewsPolicy CachedNews(PyDict spec)
    {
        Fields(spec, "capability", "requires", "limit", "onePerVersion");
        if (spec.Get("limit") is not long n || n is < 1 or > 12 || spec.Get("onePerVersion") is not bool group)
            throw Error("invalid cached news summary");
        return new NewsPolicy("rules", Array.Empty<int>(), (int)n, group);
    }
}
