using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Filtering is a view concern. Never use a filtered list for path resolution or name allocation.</summary>
internal static class LibraryFilter
{
    internal static bool Matches(string mode, string text, string query)
    {
        if (query.Length == 0) return true;
        const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
        return mode switch
        {
            "phrase" => text.IndexOf(query, cmp) >= 0,
            "prefix" => text.StartsWith(query, cmp),
            "tokens" => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .All(word => text.IndexOf(word, cmp) >= 0),
            _ => string.Equals(text, query, cmp)
        };
    }
}

/// <summary>The root stays first. An extension can rank the inventory, not hide or manufacture an instance.</summary>
internal sealed class InstanceIndex
{
    internal static readonly InstanceIndex Rescue = new("rescue", "source", "exact", Array.Empty<string>());
    internal static readonly InstanceIndex Standard = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "instance-library.json"),
        "f609003f502979aa4bd94ca1ba8f131e863d551cf6cbe691cd57a922c970e2f3", spec => ProviderManifest.InstanceRules(spec, "publisher"), Rescue);
    internal static readonly InstanceIndex Sorted = new("preset", "name", "phrase", Array.Empty<string>());

    internal string Kind { get; }
    private readonly string _order, _match;
    private readonly string[] _priority;

    internal InstanceIndex(string kind, string order, string match, string[] priority)
    {
        Kind = kind;
        _order = order;
        _match = match;
        _priority = priority;
    }

    internal bool Matches(string text, string query) => LibraryFilter.Matches(_match, text, query);

    private int Rank(string name)
    {
        for (int i = 0; i < _priority.Length; i++)
            if (name.StartsWith(_priority[i], StringComparison.OrdinalIgnoreCase)) return i;
        return _priority.Length;
    }

    internal List<object> Names(string root, IEnumerable<object> local, IEnumerable<string> external)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { root, "" };
        var managed = local.Select(x => Py.Str(x)).Where(seen.Add).ToList();
        var links = external.Where(seen.Add).ToList();
        var names = _order == "externalFirst" ? links.Concat(managed) : managed.Concat(links);
        var ranked = names.OrderBy(Rank);
        if (_order == "name") ranked = ranked.ThenBy(n => n, StringComparer.OrdinalIgnoreCase);
        if (_order == "descending") ranked = ranked.ThenByDescending(n => n, StringComparer.OrdinalIgnoreCase);
        var result = new List<object> { root };
        result.AddRange(ranked);
        return result;
    }
}

/// <summary>The classic list and the grouped save manager use the same immutable ordering rules.</summary>
internal sealed class SaveIndex
{
    internal static readonly SaveIndex Rescue = new("rescue", "name", "name", "exact");
    internal static readonly SaveIndex Standard = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "save-catalog.json"),
        "bcc675d545dd2243a4a8cc965de91b19d42751561dc564837cf08556169f5ffa", spec => ProviderManifest.SaveRules(spec, "publisher"), Rescue);
    internal static readonly SaveIndex Latest = new("preset", "newest", "newest", "phrase");

    internal string Kind { get; }
    private readonly string _worlds, _backups, _match;

    internal SaveIndex(string kind, string worlds, string backups, string match)
    {
        Kind = kind;
        _worlds = worlds;
        _backups = backups;
        _match = match;
    }

    internal bool Includes(string text, string query) => LibraryFilter.Matches(_match, text, query);

    private static IOrderedEnumerable<T> Sort<T>(IEnumerable<T> rows, string order, Func<T, string> name, Func<T, long> modified) =>
        order switch
        {
            "oldest" => rows.OrderBy(modified).ThenBy(name, StringComparer.OrdinalIgnoreCase),
            "newest" => rows.OrderByDescending(modified).ThenBy(name, StringComparer.OrdinalIgnoreCase),
            _ => rows.OrderBy(name, StringComparer.OrdinalIgnoreCase)
        };

    internal List<string> Folders(IEnumerable<string> names, Func<string, long> modified) =>
        Sort(names, _worlds, n => n, modified).ToList();

    internal List<object> Worlds(List<object> worlds) =>
        Sort(worlds, _worlds, x => Py.Str(Py.D(x)["name"]), x => Py.Int(Py.D(x)["mtime"])).ToList();

    internal List<object> Backups(List<PyDict> backups) =>
        Sort(backups, _backups, x => Py.Str(x["name"]), x => Py.Int(x["mtime"])).Cast<object>().ToList();

    // A backup picker for one world must never receive a fuzzy match for a different world.
    internal bool Matches(object filter, string save)
    {
        if (!Py.Truthy(filter)) return true;
#if NETFRAMEWORK
        return Py.Eq(save, filter);
#else
        return string.Equals(save, Py.Str(filter), StringComparison.OrdinalIgnoreCase);
#endif
    }
}

public static partial class ProviderManifest
{
    private static string LibraryMatch(PyDict spec) => spec.Get("match") is "phrase" or "prefix" or "tokens" or "exact"
        ? (string)spec["match"] : throw Error("invalid library filter");

    internal static InstanceIndex InstanceRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "order", "match", "prioritize");
        if (spec.Get("capability") is not BusinessServices.Instances ||
            spec.Get("order") is not ("source" or "name" or "descending" or "externalFirst"))
            throw Error("invalid instance order");
        var priority = Items(spec.Get("prioritize"), 16).Select(x => Text(x, 32)).ToArray();
        if (priority.Distinct(StringComparer.OrdinalIgnoreCase).Count() != priority.Length)
            throw Error("duplicate instance priority");
        return new InstanceIndex(source, (string)spec["order"], LibraryMatch(spec), priority);
    }

    internal static SaveIndex SaveRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "worlds", "backups", "match");
        if (spec.Get("capability") is not BusinessServices.Saves ||
            spec.Get("worlds") is not ("name" or "oldest" or "newest") ||
            spec.Get("backups") is not ("name" or "oldest" or "newest"))
            throw Error("invalid save order");
        return new SaveIndex(source, (string)spec["worlds"], (string)spec["backups"], LibraryMatch(spec));
    }
}
