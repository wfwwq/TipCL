using System;
using System.IO;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// The policy sees no path, world, pack contents or account. All reads, locks
// and writes belong to the host, including the no-overwrite publish operation.
internal sealed class WorldDatapackPlan
{
    internal const string Capability = "service.saves.datapack";
    private static readonly WorldDatapackPlan Rescue = new("rescue", false, false);
    internal static readonly WorldDatapackPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "world-datapack.json"),
        "d1146f8af0feb0a9454c0a3059712137e5e4dc69fbe307ac19277e29204a2692", spec => ProviderManifest.WorldDatapackRules(spec, "publisher"), Rescue);

    internal static WorldDatapackPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);
    internal string Kind { get; }
    internal bool SharedFallback { get; }
    internal bool ReplaceExisting { get; }

    internal WorldDatapackPlan(string kind, bool sharedFallback, bool replaceExisting) =>
        (Kind, SharedFallback, ReplaceExisting) = (kind, sharedFallback, replaceExisting);

    internal void RequireAvailable()
    {
        if (Kind == "rescue") throw new SaveError(I18nCore.Tr("当前存档数据包规则不可用，请在扩展管理中恢复或重新选择。"));
    }
}

public static partial class ProviderManifest
{
    internal static WorldDatapackPlan WorldDatapackRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "sharedFallback", "existing");
        if (spec.Get("capability") is not WorldDatapackPlan.Capability ||
            spec.Get("sharedFallback") is not bool fallback ||
            spec.Get("existing") is not ("replace" or "refuse") ||
            (source != "publisher" && spec.Get("existing") is "replace"))
            throw Error("invalid world datapack rules");
        return new WorldDatapackPlan(source, fallback, spec.Get("existing") is "replace");
    }
}
