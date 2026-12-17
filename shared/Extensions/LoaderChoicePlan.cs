using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Closed data-only rules. The host owns the URLs, artifact identity and all install effects.</summary>
public sealed class LoaderChoicePlan
{
    public const string Capability = "service.install.loader";
    public string Kind { get; }
    private readonly Dictionary<(string Family, string Mc), Rule> rules;

    internal sealed class Rule
    {
        internal int Sources = 1, Preview = int.MaxValue;
        internal string Recommend = "manual";
        internal string[]? Members;

        internal List<LoaderMeta.Entry> Project(List<LoaderMeta.Entry> admitted)
        {
            if (Members == null) return admitted;
            var entries = admitted.ToDictionary(e => e.Id, StringComparer.Ordinal);
            return Members.Where(entries.ContainsKey).Select(id => entries[id]).ToList();
        }

        internal string? Suggest(List<LoaderMeta.Entry> rows)
        {
            if (Recommend == "manual" || rows.Count == 0) return null;
            if (Recommend == "first") return rows[0].Id;
            string? stable = rows.FirstOrDefault(r => r.Stable).Id;
            return stable ?? (Recommend == "stable-first" ? rows[0].Id : null);
        }
    }

    internal LoaderChoicePlan(string kind, Dictionary<(string, string), Rule> rules) =>
        (Kind, this.rules) = (kind, rules);

    private static readonly Rule Manual = new();
    private static readonly LoaderChoicePlan Pending = new("pending", new());
    public static LoaderChoicePlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "loader-choice.json"),
        "ab4aaff38377775ad9799d3f7e746537d4937b4ceae89adf0f697117b39d2ec1", spec => ProviderManifest.LoaderRules(spec, "publisher"), new LoaderChoicePlan("manual", new()));

    public static LoaderChoicePlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Pending);

    internal Rule For(string family, string mc)
    {
        if (Kind == "pending") throw new InstallError("加载器规则已停用，请重新选择扩展。");
        return rules.TryGetValue((family, mc), out var exact) ? exact :
            rules.TryGetValue((family, ""), out var fallback) ? fallback : Manual;
    }

    internal void RequireCurrent()
    {
        if (Current(CompositionHost.Current) != this)
            throw new InstallError("加载器规则已变化，请重新确认版本。");
    }
}

public static partial class ProviderManifest
{
    internal static LoaderChoicePlan LoaderRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "rules");
        var rules = new Dictionary<(string, string), LoaderChoicePlan.Rule>();
        foreach (var item in Items(spec.Get("rules"), 48))
        {
            var row = Object(item);
            Fields(row, "loader", "mc", "members", "sources", "preview", "recommend");
            string family = Text(row.Get("loader"), 16);
            string mc = row.ContainsKey("mc") ? Text(row.Get("mc"), 128) : "";
            if (!LoaderMeta.IsFamily(family) || (row.ContainsKey("mc") && !LoaderMeta.IsVersionToken(mc)) ||
                rules.ContainsKey((family, mc))) throw Error("invalid or duplicate loader family and version");
            var rule = new LoaderChoicePlan.Rule { Recommend = Text(row.Get("recommend"), 16) };
            if (rule.Recommend is not ("stable" or "stable-first" or "first" or "manual"))
                throw Error("invalid loader recommendation");
            if (row.ContainsKey("sources"))
            {
                if (row.Get("sources") is not long sources || sources < 1 || sources > LoaderMeta.SourceCount(family))
                    throw Error("invalid loader metadata budget");
                rule.Sources = (int)sources;
            }
            if (row.ContainsKey("preview"))
            {
                if (row.Get("preview") is not long preview || preview is < 1 or > 80)
                    throw Error("invalid loader preview size");
                rule.Preview = (int)preview;
            }
            if (row.ContainsKey("members"))
            {
                var members = Items(row.Get("members"), 128).Select(id => Text(id, 128)).ToArray();
                if (mc.Length == 0 || members.Length == 0 || members.Any(id => !LoaderMeta.IsVersionToken(id)) ||
                    members.Distinct(StringComparer.Ordinal).Count() != members.Length)
                    throw Error("expected unique loader members for a specific Minecraft version");
                rule.Members = members;
            }
            rules.Add((family, mc), rule);
        }
        if (rules.Count == 0) throw Error("empty loader policy");
        return new LoaderChoicePlan(kind, rules);
    }
}
