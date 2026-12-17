using System;
using System.IO;

namespace TipCL.Core.Plugins;

internal sealed class WorldExportPlan
{
    internal const string Capability = "service.saves.export";
    private static readonly WorldExportPlan Rescue = new("rescue", false, false);
    internal static readonly WorldExportPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "world-export.json"),
        "a8890c23d43f6a3753408e6740996be3c1526a59c3146435119e29cca11939db", spec => ProviderManifest.WorldExportRules(spec, "publisher"), Rescue);

    internal static WorldExportPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);
    internal string Kind { get; }
    internal bool ReplaceExisting { get; }

    internal bool NumberUnnamed { get; }

    internal WorldExportPlan(string kind, bool replaceExisting, bool numberUnnamed) =>
        (Kind, ReplaceExisting, NumberUnnamed) = (kind, replaceExisting, numberUnnamed);
}

public static partial class ProviderManifest
{
    internal static WorldExportPlan WorldExportRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "existing");
        if (spec.Get("capability") is not WorldExportPlan.Capability ||
            spec.Get("existing") is not ("replace" or "refuse" or "numberUnnamed") ||
            (source != "publisher" && spec.Get("existing") is "replace"))
            throw Error("invalid world export rule");
        return new WorldExportPlan(source, spec.Get("existing") is "replace", spec.Get("existing") is "numberUnnamed");
    }
}
