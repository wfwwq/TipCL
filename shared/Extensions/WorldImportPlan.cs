using System;
using System.IO;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only an admission rule and conflict decisions, never a path or authority to replace a world.</summary>
internal sealed class WorldImportPlan
{
    internal const string Capability = "service.saves.import";
    private static readonly WorldImportPlan Rescue = new("rescue", true, 0, "refuse", "refuse");
    internal static readonly WorldImportPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "world-import.json"),
        "bbd16bd6690fff668469250c07ddbb30132ff4186a8c2447175e37d253dc233c", spec => ProviderManifest.WorldImportRules(spec, "publisher"), Rescue);

    internal string Kind { get; }
    private readonly bool _level;
    private readonly int _maxDepth;
    private readonly string _manual, _catalog;

    internal WorldImportPlan(string kind, bool level, int maxDepth, string manual, string catalog) =>
        (Kind, _level, _maxDepth, _manual, _catalog) = (kind, level, maxDepth, manual, catalog);

    internal static WorldImportPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);

    internal void RequireAvailable()
    {
        if (Kind == "rescue") throw new WorldError(I18nCore.Tr("当前存档导入规则不可用，请在扩展管理中恢复或重新选择。"));
    }

    internal bool AcceptsDirectory(bool hasLevel) => !_level || hasLevel;
    internal bool AcceptsArchive(int depth) => depth <= _maxDepth;
    internal string Conflict(bool catalog) => catalog ? _catalog : _manual;
}

public static partial class ProviderManifest
{
    internal static WorldImportPlan WorldImportRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "directory", "maxDepth", "manualConflict", "catalogConflict");
        if (spec.Get("capability") is not WorldImportPlan.Capability ||
            spec.Get("directory") is not ("recognized" or "level") ||
            spec.Get("maxDepth") is not long depth || depth < 0 || depth > 64 ||
            spec.Get("manualConflict") is not ("number" or "refuse") ||
            !(spec.Get("catalogConflict") is "number" or "refuse" ||
              source == "publisher" && spec.Get("catalogConflict") is "protect"))
            throw Error("invalid world import rules");
        return new WorldImportPlan(source, spec.Get("directory") is "level", (int)depth,
            (string)spec["manualConflict"], (string)spec["catalogConflict"]);
    }
}
