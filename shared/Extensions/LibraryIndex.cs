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
    internal static readonly InstanceIndex Rescue = new("rescue", "source", "phrase", Array.Empty<string>());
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
    internal static readonly SaveIndex Rescue = new("rescue", "name", "name", "phrase");
    internal static readonly SaveIndex Standard = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "save-catalog.json"),
        "c9a94be3b15112388f140d63bb6f672b9d1d3be5ff247a69ea503313e6cd3f35", spec => ProviderManifest.SaveRules(spec, "publisher"), Rescue);
    internal static readonly SaveIndex Latest = new("preset", "newest", "newest", "phrase");

    internal string Kind { get; }
    private readonly string _worlds, _backups, _match;
    private readonly SaveViewPlan? _presentation;

    internal bool HasOwnPresentation => _presentation != null;

    // A preset or legacy choice without its own display program still needs the
    // official catalog. Without it the only remaining presentation is the rescue one.
    internal bool Available => HasOwnPresentation || (Kind != "rescue" && Standard.HasOwnPresentation);

    // Legacy manifests still control list order/filter only; they do not acquire
    // control over the separate publisher display program.
    internal SaveViewPlan Presentation => _presentation ??
        (Kind == "rescue" ? SaveViewPlan.Rescue : Standard._presentation ?? SaveViewPlan.Rescue);

    internal SaveIndex(string kind, string worlds, string backups, string match, SaveViewPlan? presentation = null)
    {
        Kind = kind;
        _worlds = worlds;
        _backups = backups;
        _match = match;
        _presentation = presentation;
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

}

// A renderer interprets these closed host field IDs. No extension receives
// the underlying summaries, paths, identities, seed, controls or callbacks.
internal enum SaveViewFact { Version, Mode, Difficulty, Cheats, LastPlayed, Size, Owner }

internal sealed class SaveViewSection
{
    internal string Title { get; }
    internal bool ShowNested { get; }
    internal IReadOnlyList<SaveGroup> Groups { get; }

    internal SaveViewSection(string title, bool showNested, IEnumerable<SaveGroup> groups) =>
        (Title, ShowNested, Groups) = (title, showNested, Array.AsReadOnly(groups.ToArray()));
}

internal sealed class SaveViewPlan
{
    internal static readonly SaveViewPlan Rescue = new(true, Array.Empty<SaveViewFact>(), new[]
    {
        SaveViewFact.Version, SaveViewFact.Mode, SaveViewFact.Difficulty, SaveViewFact.Cheats,
        SaveViewFact.LastPlayed, SaveViewFact.Size, SaveViewFact.Owner
    });
    private readonly bool _byScope;
    internal IReadOnlyList<SaveViewFact> Tags { get; }
    internal IReadOnlyList<SaveViewFact> Facts { get; }

    internal SaveViewPlan(bool byScope, IEnumerable<SaveViewFact> tags, IEnumerable<SaveViewFact> facts) =>
        (_byScope, Tags, Facts) = (byScope, Array.AsReadOnly(tags.ToArray()), Array.AsReadOnly(facts.ToArray()));

    // The host supplies the already-validated scopes. Flattening can only place
    // one existing scope in each section, not merge saves or invent a target.
    internal IEnumerable<SaveViewSection> Groups(IEnumerable<SaveGroup> groups) => _byScope
        ? groups.Select(group => new SaveViewSection(group.Instance + " · " + group.Label, false, new[] { group }))
        : groups.GroupBy(group => group.Instance).Select(scopes => new SaveViewSection(scopes.Key, true, scopes));
}

internal enum ProviderReviewPurpose { None, SavePresentationV2 }

internal static class SavePresentationApproval
{
    internal const string Disclosure = "此版本还会调整存档分组，以及标签和详情字段的展示。它不会读取你的存档、种子或路径，也不能执行存档操作。";
    internal const string MissingReview = "需要重新确认新版存档分组和详情展示权限。";

    internal static bool Required(PluginManifest manifest) =>
        manifest.HasProviders && ProviderManifest.Read(manifest.Raw).Any(item => item.Value is SaveIndex { HasOwnPresentation: true });

    // Host-specific binding to the normal verifier's existing exact digest,
    // not a permission name or a receipt from another desktop host.
    internal static string Receipt(PluginRecord record)
    {
#if NETFRAMEWORK
        string digest = record.ViewReceipt;
        return digest.Length == 44 ? "wpf-save-presentation-v2:" + digest : "";
#else
        string digest = record.ContentHash;
        return digest.Length == 64 ? "av-save-presentation-v2:" + digest : "";
#endif
    }

    internal static bool Matches(PluginRecord record) =>
        record.SavePresentationReceipt.Length > 0 && record.SavePresentationReceipt == Receipt(record);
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
        bool v2 = spec.Get("schema") is 2L;
        if (v2)
            Fields(spec, "capability", "requires", "worlds", "backups", "match", "schema", "presentation");
        else
            Fields(spec, "capability", "requires", "worlds", "backups", "match");
        if (spec.Get("capability") is not BusinessServices.Saves ||
            spec.Get("worlds") is not ("name" or "oldest" or "newest") ||
            spec.Get("backups") is not ("name" or "oldest" or "newest"))
            throw Error("invalid save order");
        var presentation = v2 ? SavePresentation(Object(spec.Get("presentation"))) : null;
        return new SaveIndex(source, (string)spec["worlds"], (string)spec["backups"], LibraryMatch(spec), presentation);
    }

    private static SaveViewPlan SavePresentation(PyDict spec)
    {
        Fields(spec, "groupBy", "tags", "facts");
        var byScope = spec.Get("groupBy") switch
        {
            "instance" => false,
            "saveScope" => true,
            _ => throw Error("invalid save grouping")
        };
        if (!spec.ContainsKey("tags") || !spec.ContainsKey("facts"))
            throw Error("missing save presentation sections");

        static SaveViewFact Fact(object value) => value switch
        {
            "version" => SaveViewFact.Version,
            "mode" => SaveViewFact.Mode,
            "difficulty" => SaveViewFact.Difficulty,
            "cheats" => SaveViewFact.Cheats,
            "lastPlayed" => SaveViewFact.LastPlayed,
            "size" => SaveViewFact.Size,
            "owner" => SaveViewFact.Owner,
            _ => throw Error("invalid save detail field")
        };
        var tags = Items(spec.Get("tags"), 7).Select(Fact).ToArray();
        var facts = Items(spec.Get("facts"), 7).Select(Fact).ToArray();
        if (tags.Length + facts.Length != 7 || tags.Concat(facts).Distinct().Count() != 7)
            throw Error("each save detail field must appear once");
        return new SaveViewPlan(byScope, tags, facts);
    }
}
