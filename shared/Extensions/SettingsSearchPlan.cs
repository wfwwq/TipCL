using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Data only: the renderer owns the query, localized labels, visibility and actual controls.
/// Neither a form value nor a search string is passed to plugin code.</summary>
public sealed class SettingsSearchPlan
{
    public const string Capability = "service.settings.search";
    public string Kind { get; }
    public bool Available => Kind != "off";
    public bool FocusEditor { get; }
    private readonly Dictionary<string, string> _aliases;
    private readonly Dictionary<string, (string Key, string Terms)> _groups;
    private readonly Rule[] _rules;
    internal sealed class Rule
    {
        internal string? Match, Kind, Scope;
        internal bool? CompactAlias;
        internal int Rank;
    }

    internal SettingsSearchPlan(string kind, bool focusEditor, Dictionary<string, string> aliases,
        Dictionary<string, (string, string)> groups, Rule[] rules)
    {
        Kind = kind;
        FocusEditor = focusEditor;
        _aliases = aliases;
        _groups = groups;
        _rules = rules;
    }

    internal static readonly SettingsSearchPlan Off = new("off", false, new(), new(), Array.Empty<Rule>());
    public static SettingsSearchPlan Default { get; } = Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "settings-search.json"));
    public static SettingsSearchPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    internal static SettingsSearchPlan Load(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return Off;
            using var stream = File.OpenRead(path);
            if (stream.Length > 65536) return Off;
            using var reader = new BinaryReader(stream);
            byte[] bytes = reader.ReadBytes((int)stream.Length);
            if (VerifiedPack.Hash(bytes) != "4fc9ad023df72dba0d9d58b2e5a5a7e9478371730a190073e14bdd8ed4bcb96e")
                return Off;
            return ProviderManifest.SettingsRules((PyDict)PyJson.Loads(Encoding.UTF8.GetString(bytes)), "publisher");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return Off;
        }
    }

    private static string Fold(string text) =>
        new string(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public int Select(string query, string key, string title, string terms, string scope, string kind,
        bool compact, string section = "")
    {
        if (!Available) return -1;
        string needle = Fold(query);
        if (needle.Length == 0) return -1;
        if (_aliases.TryGetValue(key, out var aliases)) terms += " " + aliases;
        if (_groups.TryGetValue(scope, out var group))
        {
            string words = I18nCore.Tr(group.Key, "zh_CN") + " " + I18nCore.Tr(group.Key, "en") + " " + group.Terms;
            if (kind == "group") terms += " " + words;
            else section += " " + words;
        }
        string name = Fold(title), synonyms = Fold(terms);
        string match;
        if (name == needle) match = "exact";
        else if (name.StartsWith(needle, StringComparison.Ordinal)) match = "prefix";
        else if (name.Contains(needle)) match = "substring";
        else if (synonyms.Contains(needle)) match = "alias";
        else
        {
            string parent = Fold(section);
            foreach (string part in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Fold))
                if (!name.Contains(part) && !synonyms.Contains(part) && !parent.Contains(part)) return -1;
            match = "tokens";
        }
        bool wholeAlias = compact && terms.Split(' ').Contains(query, StringComparer.OrdinalIgnoreCase);
        foreach (var rule in _rules)
            if ((rule.Match == null || rule.Match == match) && (rule.Kind == null || rule.Kind == kind)
                && (rule.Scope == null || rule.Scope == scope) && (rule.CompactAlias == null || rule.CompactAlias == wholeAlias))
                return rule.Rank;
        return -1;
    }
}

public static partial class ProviderManifest
{
    internal static SettingsSearchPlan SettingsRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "focus", "aliases", "groups", "rules");
        if (spec.Get("focus") is not ("editor" or "section")) throw Error("invalid search focus");
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        if (spec.ContainsKey("aliases"))
            foreach (var pair in Object(spec.Get("aliases")))
                aliases.Add(Text(pair.Key, 80), Text(pair.Value, 192));
        var groups = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
        if (spec.ContainsKey("groups"))
            foreach (var pair in Object(spec.Get("groups")))
            {
                var group = Object(pair.Value);
                Fields(group, "key", "terms");
                groups.Add(Text(pair.Key, 48), (Text(group.Get("key"), 80), Text(group.Get("terms"), 192)));
            }

        var rules = new List<SettingsSearchPlan.Rule>();
        foreach (var item in Items(spec.Get("rules"), 32))
        {
            var row = Object(item);
            Fields(row, "match", "scope", "kind", "compactAlias", "rank");
            if (!(row.Get("rank") is long rank) || rank < -1 || rank > 99 ||
                row.ContainsKey("match") && row.Get("match") is not ("exact" or "prefix" or "substring" or "alias" or "tokens") ||
                row.ContainsKey("kind") && row.Get("kind") is not ("page" or "group" or "field") ||
                row.ContainsKey("compactAlias") && !(row.Get("compactAlias") is bool))
                throw Error("invalid search rule");
            rules.Add(new SettingsSearchPlan.Rule
            {
                Match = row.Get("match") as string, Kind = row.Get("kind") as string,
                Scope = row.ContainsKey("scope") ? Text(row.Get("scope"), 48) : null,
                CompactAlias = row.Get("compactAlias") as bool?, Rank = (int)rank
            });
        }
        if (rules.Count == 0) throw Error("expected search rules");
        return new SettingsSearchPlan(source, spec.Get("focus") is "editor", aliases, groups, rules.ToArray());
    }
}
