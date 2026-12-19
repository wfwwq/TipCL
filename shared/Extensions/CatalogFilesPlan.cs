using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>The source API owns IDs, URLs and payloads; these rules can only filter, order and present its rows.</summary>
public sealed class CatalogFilesPlan
{
    public const string Capability = "service.catalog.files";
    public string Kind { get; }
    public bool Available => Kind != "off";
    public int VisibleRows { get; }
    internal bool RetryUnfiltered { get; }
    private readonly string[] _order;
    private readonly bool _includeUnknown;
    private readonly string[] _details;
    internal static readonly string[] DefaultDetails = { "summary", "author", "tags", "updated" };

    internal CatalogFilesPlan(string kind, string[] order, bool includeUnknown, bool retry, int visibleRows, string[]? details = null)
    {
        Kind = kind;
        _order = order;
        _includeUnknown = includeUnknown;
        _details = details ?? DefaultDetails;
        RetryUnfiltered = retry;
        VisibleRows = visibleRows;
    }

    private static readonly CatalogFilesPlan Off = new("off", Array.Empty<string>(), false, false, 0);
    public static CatalogFilesPlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "catalog-files.json"),
        "d8de33e6dde655e404f2a4ae0244fba710bfacd210a00ad06246249e4bfaf933",
        spec => ProviderManifest.FileRules(spec, "publisher"), Off);

    public static CatalogFilesPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    public static CatalogFilesPlan Require()
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available) throw new InvalidOperationException(I18nCore.Tr("目录版本扩展不可用，请在扩展系统中恢复或重新选择。"));
        return plan;
    }

    public void CheckCurrent()
    {
        if (!ReferenceEquals(this, Current(CompositionHost.Current)))
            throw new InvalidOperationException(I18nCore.Tr("目录版本规则已变更，请重新选择。"));
    }

    public bool Matches(IEnumerable<string>? games, IEnumerable<string>? loaders, string? game, string? loader)
    {
        bool Match(IEnumerable<string>? tags, string? query, StringComparer comparer) =>
            string.IsNullOrEmpty(query) || (tags == null || !tags.Any() ? _includeUnknown : tags.Contains(query, comparer));
        return Available && Match(games, game, StringComparer.Ordinal) &&
            Match(loaders, loader, StringComparer.OrdinalIgnoreCase);
    }

    // Only the host reads the immutable source fields. The declaration supplies section names, never text or links.
    public string DescribeProject(string? summary, string? author, IEnumerable<string>? tags, string? updated)
    {
        CheckCurrent();
        if (!Available) return "";
        var sections = new List<string>();
        foreach (string section in _details)
        {
            var (label, text) = section switch
            {
                "summary" => ("介绍", Bounded(summary, 640)),
                "author" => ("作者", Bounded(author, 120)),
                "tags" => ("标签", string.Join(" · ", (tags ?? Enumerable.Empty<string>()).Take(8)
                    .Select(tag => Bounded(tag, 32)).Where(tag => tag.Length != 0))),
                "updated" => ("更新", Bounded(updated, 40)),
                _ => throw new InvalidOperationException(section)
            };
            if (text.Length != 0) sections.Add(I18nCore.Tr(label) + "\n" + text);
        }
        return string.Join("\n\n", sections);
    }

    private static string Bounded(string? value, int limit)
    {
        string text = value?.Trim() ?? "";
        if (text.Length <= limit) return text;
        if (char.IsHighSurrogate(text[limit - 1])) limit--;
        return text.Substring(0, limit) + "…";
    }

    internal List<object> Apply(List<object> files, string? game, string? loader)
    {
        CheckCurrent();
        IEnumerable<PyDict> rows = files.Cast<PyDict>();
        if (!RetryUnfiltered && (!string.IsNullOrEmpty(game) || !string.IsNullOrEmpty(loader)))
            rows = rows.Where(row => Matches(Py.ListOr(row["game_versions"]).OfType<string>(),
                Py.ListOr(row["loaders"]).OfType<string>(), game, loader));

        // Stable sorts, least significant first. Exact ties keep the source's order.
        foreach (string field in _order.Reverse())
            rows = field switch
            {
                "release" => rows.OrderByDescending(row => row["release_type"] is "release"),
                "downloads" => rows.OrderByDescending(row => Py.Int(row["downloads"])),
                "date" => rows.OrderByDescending(row => Py.S(row["date"]), StringComparer.Ordinal),
                _ => throw new InvalidOperationException(field)
            };
        return rows.Cast<object>().ToList();
    }
}

public static partial class ProviderManifest
{
    internal static CatalogFilesPlan FileRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "order", "unknownLabels", "retryUnfiltered", "visibleRows", "details");
        var order = Items(spec.Get("order"), 3);
        var details = spec.ContainsKey("details") ? Items(spec.Get("details"), 4) : null;
        if (details != null && (details.Any(key => key is not ("summary" or "author" or "tags" or "updated")) ||
            details.Distinct().Count() != details.Count))
            throw Error("invalid catalog detail sections");
        if (order.Any(key => key is not ("release" or "downloads" or "date")) || order.Distinct().Count() != order.Count ||
            spec.Get("unknownLabels") is not ("include" or "exclude") ||
            spec.Get("retryUnfiltered") is not bool retry ||
            spec.Get("visibleRows") is not long rows || rows < 1 || rows > 200)
            throw Error("invalid catalog file rules");
        return new CatalogFilesPlan(source, order.Cast<string>().ToArray(),
            spec.Get("unknownLabels") is "include", retry, (int)rows, details?.Cast<string>().ToArray());
    }
}
