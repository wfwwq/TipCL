using System;

namespace TipCL.Core.Plugins;

/// <summary>
/// Data-only selection for trusted search adapters. No plugin receives query text,
/// cookies, API keys, HTTP handles or a callback through this capability.
/// </summary>
public enum DownloadSourceChoice { Auto, Modrinth, CurseForge }

public interface IDownloadSearchPolicy
{
    DownloadSourceChoice Source { get; }
}

public sealed partial class DownloadSearchPolicy : IDownloadSearchPolicy
{
    public DownloadSourceChoice Source { get; }

    public DownloadSearchPolicy(DownloadSourceChoice source)
        : this("source", source, false, 30, 60, "relevance", false) { }

    internal DownloadSearchPolicy(string kind, DownloadSourceChoice source, bool curseFirst,
        int perSource, int limit, string rank, bool mergeTitles)
    {
        if (source != DownloadSourceChoice.Auto && source != DownloadSourceChoice.Modrinth
            && source != DownloadSourceChoice.CurseForge)
            throw new ArgumentOutOfRangeException(nameof(source));
        Source = source;
        Kind = kind;
        _curseFirst = curseFirst;
        PerSource = perSource;
        _limit = limit;
        _rank = rank;
        _mergeTitles = mergeTitles;
    }
}

/// <summary>News adapters may suppress the host refresh. They cannot supply an endpoint.</summary>
public enum NewsMode { Official, CacheOnly }

public interface INewsPolicy
{
    NewsMode Mode { get; }
}

public sealed partial class NewsPolicy : INewsPolicy
{
    public NewsMode Mode { get; }

    public NewsPolicy(NewsMode mode)
    {
        if (mode != NewsMode.Official && mode != NewsMode.CacheOnly)
            throw new ArgumentOutOfRangeException(nameof(mode));
        Mode = mode;
        // Preserve the public mode constructor without reintroducing official routing if the policy is absent.
        _sources = mode == NewsMode.Official ? Standard._sources : Array.Empty<int>();
        Kind = mode == NewsMode.Official ? Standard.Kind : "cacheOnly";
    }
}
