using System;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

internal sealed class WorldCopyPlan
{
    internal const string Capability = "service.saves.copy";
    private static readonly WorldCopyPlan Rescue = new("rescue", true, "refuse", "");
    internal static readonly WorldCopyPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "world-copy.json"),
        "249d7fea92808140cdaabef7323a15917ff37fddf2ec473659f9c34f1110fe70", spec => ProviderManifest.WorldCopyRules(spec, "publisher"), Rescue);

    internal static WorldCopyPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);
    internal string Kind { get; }
    private readonly bool _level;
    private readonly string _conflict, _suffix;

    internal WorldCopyPlan(string kind, bool level, string conflict, string suffix) =>
        (Kind, _level, _conflict, _suffix) = (kind, level, conflict, suffix);

    internal void CheckSource(bool hasLevel)
    {
        if (Kind == "rescue") throw new SaveError(I18nCore.Tr("当前存档复制规则不可用，请在扩展管理中恢复或重新选择。"));
        if (_level && !hasLevel) throw new SaveError(I18nCore.Tr("当前复制规则只接受含 level.dat 的存档。"));
    }

    internal string CollisionSuffix() => _conflict switch
    {
        "number" => "",
        "suffix" => "-" + _suffix,
        _ => throw new IOException(I18nCore.Tr("已经有同名的存档文件夹"))
    };
}

public static partial class ProviderManifest
{
    internal static WorldCopyPlan WorldCopyRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "source", "conflict", "suffix");
        string label = spec.ContainsKey("suffix") ? Text(spec.Get("suffix"), 16) : "";
        if (spec.Get("capability") is not WorldCopyPlan.Capability ||
            spec.Get("source") is not ("directory" or "level") ||
            spec.Get("conflict") is not ("number" or "refuse" or "suffix") ||
            (spec.Get("conflict") is "suffix") != (label.Length > 0) || !label.All(char.IsLetterOrDigit))
            throw Error("invalid world copy rules");
        return new WorldCopyPlan(source, spec.Get("source") is "level", (string)spec["conflict"], label);
    }
}
