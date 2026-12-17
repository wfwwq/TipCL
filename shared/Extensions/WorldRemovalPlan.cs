using System;
using System.IO;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

// Declarative protection only. A provider cannot nominate a world, trigger a
// removal, skip the host's prompt or grant itself a permanent-delete fallback.
internal sealed class WorldRemovalPlan
{
    internal const string Capability = "service.saves.remove";
    private static readonly WorldRemovalPlan Rescue = new("rescue", false, false);
    internal static readonly WorldRemovalPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "world-removal.json"),
        "adea86dbb84fdea31d980a57f8f60098f0073484ddb7f30ed77a55db4b22f152", spec => ProviderManifest.WorldRemovalRules(spec, "publisher"), Rescue);

    internal static WorldRemovalPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);
    internal string Kind { get; }
    internal bool BackupBeforeRecycle { get; }
    internal bool AllowPermanent { get; }

    internal WorldRemovalPlan(string kind, bool backupBeforeRecycle, bool allowPermanent) =>
        (Kind, BackupBeforeRecycle, AllowPermanent) = (kind, backupBeforeRecycle, allowPermanent);

    internal string Notice => BackupBeforeRecycle
        ? "\n" + I18nCore.Tr("移到回收站前会先保留一份可还原的 ZIP。备份失败时不删除。") : "";

    internal void Check(bool permanent)
    {
        if (Kind == "rescue") throw new SaveError(I18nCore.Tr("当前存档删除规则不可用，请在扩展管理中恢复或重新选择。"));
        if (permanent && !AllowPermanent) throw new SaveError(I18nCore.Tr("当前规则不允许永久删除，请在存档管理中移到回收站。"));
    }
}

public static partial class ProviderManifest
{
    internal static WorldRemovalPlan WorldRemovalRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "backupBeforeRecycle", "fallback");
        if (spec.Get("capability") is not WorldRemovalPlan.Capability ||
            spec.Get("backupBeforeRecycle") is not bool backup ||
            spec.Get("fallback") is not ("keep" or "confirm") ||
            (source != "publisher" && (!backup || spec.Get("fallback") is "confirm")))
            throw Error("invalid world removal protections");
        return new WorldRemovalPlan(source, backup, spec.Get("fallback") is "confirm");
    }
}
