using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// Listing policy does not participate in artifact resolution. In particular, hiding
// snapshots here never changes their identity, metadata URL, cache or explicit install.
internal sealed class VersionBrowsePlan
{
    internal const string Capability = "service.download.versions";
    internal string Kind { get; }
    private readonly string[] channels;
    private readonly string order;
    private readonly int aiLimit;
    private VersionBrowsePlan(string kind, string[] channels, string order, int aiLimit) =>
        (Kind, this.channels, this.order, this.aiLimit) = (kind, channels, order, aiLimit);

    private static readonly VersionBrowsePlan Rescue = new("source", new[] { "release", "snapshot", "archive" }, "source", 20);
    internal static readonly VersionBrowsePlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "version-browse.json"),
        "2d7593acd0666f322d1b40073938040c23310106c4f8d6e59df6c18221c71ef2", spec => ProviderManifest.VersionBrowseRules(spec, "publisher"), Rescue);
    internal static VersionBrowsePlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Rescue);
    internal static VersionBrowsePlan Create(string kind, string[] channels, string order, int aiLimit) =>
        new(kind, channels, order, aiLimit);

    internal static PyDict Cached()
    {
        var result = new PyDict();
        var manifest = Utils.ReadJson(PPath.Join(Utils.ROOT, "cache", "version_manifest.json")) as PyDict;
        foreach (object item in Py.ListOr(manifest?.Get("versions")))
            if (item is PyDict row && row.Get("id") is string id && LoaderMeta.IsVersionToken(id))
                result[id] = row;
        return result;
    }

    private sealed class Entry
    {
        internal readonly string Id, Type, Date;
        internal readonly PyDict Raw;
        internal Entry(string id, PyDict raw)
        {
            Id = id;
            Raw = raw;
            Type = raw.Get("type") switch
            {
                "release" => "release",
                "old_alpha" => "old_alpha",
                "old_beta" => "old_beta",
                _ => "snapshot"
            };
            string date = Py.S(Py.Or(raw.Get("releaseTime"), raw.Get("time"), ""));
            Date = date.Length > 10 ? date.Substring(0, 10) : date;
        }
        internal bool Matches(string kind) => Type == kind ||
            kind == "archive" && (Type == "old_alpha" || Type == "old_beta");
        internal PyDict Row() => PyDict.Of("version", Id, "type", Type, "date", Date);
    }

    private IEnumerable<Entry> Model(PyDict versions)
    {
        var rows = Read().Where(e => channels.Any(e.Matches));
        IEnumerable<Entry> Read()
        {
            foreach (var pair in versions)
                if (LoaderMeta.IsVersionToken(pair.Key) && pair.Value is PyDict value)
                    yield return new Entry(pair.Key, value);
        }
        return order switch
        {
            "recent" => rows.OrderByDescending(e => e.Date, StringComparer.Ordinal),
            "oldest" => rows.OrderBy(e => e.Date, StringComparer.Ordinal),
            _ => rows
        };
    }

    internal PyDict Project(PyDict versions)
    {
        var result = new PyDict();
        foreach (var row in Model(versions)) result[row.Id] = row.Raw;
        return result;
    }

    internal List<object> Rows(PyDict versions) => Model(versions).Select(e => (object)e.Row()).ToList();

    internal static List<object> Search(DownloadManager dm, object query, object kind)
    {
        var all = Cached();
        if (all.Count == 0) all = Manifest.ListRemoteVersions(dm);
        // A choice revoked while HTTP was in flight never affects this result.
        var selected = Current(CompositionHost.Current);
        string term = Py.S(query).Trim();
        string channel = Py.S(Py.Or(kind, "release")).Trim().ToLowerInvariant();
        return selected.Model(all).Where(e => (channel == "all" || e.Matches(channel)) &&
            e.Id.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
            .Take(selected.aiLimit).Select(e => (object)e.Row()).ToList();
    }
}

public static partial class ProviderManifest
{
    internal static VersionBrowsePlan VersionBrowseRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "channels", "order", "aiLimit");
        var channels = Items(spec.Get("channels"), 3).Select(item => Text(item, 8)).ToArray();
        if (channels.Length == 0 || channels.Distinct().Count() != channels.Length ||
            channels.Any(c => c is not ("release" or "snapshot" or "archive")) ||
            spec.Get("order") is not string order || order is not ("recent" or "oldest" or "source") ||
            spec.Get("aiLimit") is not long limit || limit is < 1 or > 20) throw Error("invalid version browsing rules");
        return VersionBrowsePlan.Create(kind, channels, order, (int)limit);
    }
}
