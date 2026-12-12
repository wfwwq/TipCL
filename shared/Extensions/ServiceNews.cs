using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>
/// Both clients use the same refresh chain. Cache-only never allocates a
/// downloader, touches a URL or writes the local cache. News owns serialization.
/// </summary>
public sealed partial class NewsPolicy
{
    internal static readonly NewsPolicy Standard = new(NewsMode.Official);

    internal List<object> Refresh(DownloadManager dm)
    {
        if (Mode == NewsMode.CacheOnly) return News.LoadCached();
        dm ??= new DownloadManager(2L);
        Exception? last = null;
        foreach (string url in News.URLS)
        {
            try
            {
                var rows = News._rows_from(dm.FetchJson(url, 15L));
                if (rows.Count == 0) continue;
                News.WriteCache(rows);
                return rows;
            }
            catch (Exception ex) { last = ex; }
        }
        var cached = News.LoadCached();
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
