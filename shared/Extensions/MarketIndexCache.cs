using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TipCL.Core.Plugins;

public sealed partial class PluginMarket
{
    private readonly object _cacheLock = new object();
    private (List<string> Sources, List<PyDict> Entries, List<object> Errors) _cachedIndex;
    private DateTime _cachedAt;
    private long _latestFetch;

    internal static bool SupportsCatalogRelease(PyDict entry)
    {
        string engine = entry.Get("engines") is PyDict engines ? Py.S(engines.Get("tipcl")) : "";
        return engine.Length == 0 || SemVer.Satisfies(Launcher.AppInfo.APP_VERSION, engine);
    }

    // Ignore unusable metadata before assigning this ID to its first catalog.
    private static bool HasCatalogDownload(PyDict download)
    {
        if (download == null || string.IsNullOrWhiteSpace(Py.S(download.Get("url")))) return false;
        string digest = Py.S(download.Get("sha256"));
        return digest.Length == 64 && digest.All(Uri.IsHexDigit);
    }

    public List<PyDict> Entries(bool refresh) => ReadIndex(refresh).Entries;

    private (List<string> Sources, List<PyDict> Entries, List<object> Errors) ReadIndex(bool refresh)
    {
        var sources = IndexUrls();
        long request;
        lock (_cacheLock)
        {
            if (!refresh && _cachedIndex.Sources != null && sources.SequenceEqual(_cachedIndex.Sources) &&
                DateTime.UtcNow - _cachedAt < TimeSpan.FromMinutes(10)) return _cachedIndex;
            request = ++_latestFetch;
        }

        var got = new List<(string, PyDict)>();
        var errors = new List<object>();
        foreach (string url in sources)
        {
            try
            {
                object json = File.Exists(url) ? PyJson.Loads(File.ReadAllText(url, Encoding.UTF8).TrimStart('\ufeff')) : FetchJson(url);
                if (!(json is PyDict index) || Py.IntOr(index.Get("schema"), 1L) != 1)
                    throw new ValueError("索引格式不对（schema 必须是 1）");
                got.Add((url, index));
            }
            catch (Exception ex)
            {
                errors.Add(PyDict.Of("market", url, "error", ex is PyException ? Py.ExcStr(ex) : ex.Message));
            }
        }
        var snapshot = (sources, MergeIndexes(got), errors);
        lock (_cacheLock)
        {
            // An older, slower refresh still returns its own consistent response,
            // but must not displace the result of the more recent refresh.
            if (request == _latestFetch)
            {
                _cachedIndex = snapshot;
                _cachedAt = DateTime.UtcNow;
            }
        }
        return snapshot;
    }
}
