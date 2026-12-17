using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Selection only. A step can rank numeric major versions, not provide paths,
/// commands, repository addresses or new permissions to provision a runtime.</summary>
internal sealed class JavaRuntimePlan
{
    internal const string Capability = "service.java.runtime";
    internal enum Pick { Exact, First, Nearest, Newest }
    internal readonly struct Step
    {
        internal readonly bool Managed;
        internal readonly Pick Mode;
        internal readonly long MinRequired;
        internal Step(bool managed, Pick mode, long minRequired) =>
            (Managed, Mode, MinRequired) = (managed, mode, minRequired);

        internal IEnumerable<int> Rank(long[] versions, long required)
        {
            var eligible = Enumerable.Range(0, versions.Length).Where(index => versions[index] >= required);
            return Mode switch
            {
                Pick.Exact => eligible.Where(index => versions[index] == required),
                Pick.Nearest => eligible.OrderBy(index => versions[index]),
                Pick.Newest => eligible.OrderByDescending(index => versions[index]),
                _ => eligible
            };
        }
    }

    internal string Kind { get; }
    internal bool Available => Kind != "off";
    internal bool Provision { get; }
    internal IReadOnlyList<Step> Launch { get; }
    internal IReadOnlyList<Step> Installer { get; }

    internal JavaRuntimePlan(string kind, Step[] launch, Step[] installer, bool provision)
    {
        Kind = kind;
        Launch = Array.AsReadOnly(launch);
        Installer = Array.AsReadOnly(installer);
        Provision = provision;
    }

    private static readonly JavaRuntimePlan Off = new("off", Array.Empty<Step>(), Array.Empty<Step>(), false);
    internal static JavaRuntimePlan Default { get; } = OfficialPlan.Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "java-runtime.json"), "af2e26fec2d6cddafbbdbe414670a9ca12094658da17f14bf9e5ab289d992980",
        spec => ProviderManifest.JavaRuntimeRules(spec, "publisher"), Off);
    internal static JavaRuntimePlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);
    internal static JavaRuntimePlan Require()
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available) throw new LaunchError(I18nCore.Tr("Java 自动选择扩展不可用，请恢复扩展或手动指定兼容的 Java。"));
        return plan;
    }

    internal void CheckActive()
    {
        if (Require() != this) throw new LaunchError(I18nCore.Tr("Java 选择规则已更改，请重新尝试。"));
    }

    internal void CheckProvision(long required)
    {
        CheckActive();
        if (!Provision)
            throw new LaunchError(Py.Fmt(I18nCore.Tr("当前 Java 规则不自动下载，请先安装合适的 Java {0}。"), required));
    }
}

public static partial class ProviderManifest
{
    internal static JavaRuntimePlan JavaRuntimeRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "schema", "launch", "installer", "provision");
        if (spec.Get("capability") is not JavaRuntimePlan.Capability || spec.Get("schema") is not 1L ||
            spec.Get("provision") is not bool provision) throw Error("invalid runtime selection contract");

        JavaRuntimePlan.Step[] Sequence(string key)
        {
            var rows = Items(spec.Get(key), 12);
            if (rows.Count == 0) throw Error("missing runtime selection steps");
            var seen = new HashSet<(bool, JavaRuntimePlan.Pick, long)>();
            var steps = rows.Select(raw =>
            {
                var row = Object(raw);
                Fields(row, "pool", "pick", "minRequired");
                bool managed = row.Get("pool") switch
                {
                    "managed" => true,
                    "system" => false,
                    _ => throw Error("unknown runtime pool")
                };
                var pick = row.Get("pick") switch
                {
                    "exact" => JavaRuntimePlan.Pick.Exact,
                    "first" => JavaRuntimePlan.Pick.First,
                    "nearest" => JavaRuntimePlan.Pick.Nearest,
                    "newest" => JavaRuntimePlan.Pick.Newest,
                    _ => throw Error("unknown runtime ranking")
                };
                if (row.Get("minRequired", 1L) is not long min || min is < 1 or > 255 || !seen.Add((managed, pick, min)))
                    throw Error("invalid or duplicate runtime step");
                return new JavaRuntimePlan.Step(managed, pick, min);
            }).ToArray();
            // A package may turn provisioning off, but cannot force a download
            // by ignoring compatible installed runtimes.
            if (provision && steps.Where(s => s.MinRequired == 1 && s.Mode != JavaRuntimePlan.Pick.Exact)
                .Select(s => s.Managed).Distinct().Count() != 2)
                throw Error("provisioning requires a complete local search");
            return steps;
        }

        return new JavaRuntimePlan(source, Sequence("launch"), Sequence("installer"), provision);
    }
}
