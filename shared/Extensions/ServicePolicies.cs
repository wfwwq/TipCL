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
    {
        if (source != DownloadSourceChoice.Auto && source != DownloadSourceChoice.Modrinth
            && source != DownloadSourceChoice.CurseForge)
            throw new ArgumentOutOfRangeException(nameof(source));
        Source = source;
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
    }
}
