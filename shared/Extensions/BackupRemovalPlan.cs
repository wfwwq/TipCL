using System;
using System.IO;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

internal sealed class BackupRemovalPlan
{
    internal const string Capability = "service.saves.backup.remove";
    private static readonly BackupRemovalPlan Rescue = new("rescue", "none");
    internal static readonly BackupRemovalPlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "backup-removal.json"),
        "51f29ff2b0d0106d1f9418ed4f1bebf39e154117282d50cd44c31da739a358f4", spec => ProviderManifest.BackupRemovalRules(spec, "publisher"), Rescue);

    internal static BackupRemovalPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Rescue);
    internal string Kind { get; }
    private readonly string _scope;

    internal BackupRemovalPlan(string kind, string scope) => (Kind, _scope) = (kind, scope);

    // Automatic retention may prune rollback archives only while the selected
    // rule still permits deleting backups. A "none" rule protects every archive.
    internal bool AllowsAutomaticRemoval => _scope != "none";

    internal void Check(bool rollback)
    {
        if (_scope == "none")
            throw new SaveError(I18nCore.Tr("当前规则禁止删除备份，仍可从备份还原。"));
        if (_scope == "rollbackOnly" && !rollback)
            throw new SaveError(I18nCore.Tr("当前规则保护手动备份，只允许删除时光机自动备份。"));
    }
}

public static partial class ProviderManifest
{
    internal static BackupRemovalPlan BackupRemovalRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "scope");
        if (spec.Get("capability") is not BackupRemovalPlan.Capability ||
            spec.Get("scope") is not ("all" or "rollbackOnly" or "none") ||
            (source != "publisher" && spec.Get("scope") is "all"))
            throw Error("invalid backup removal policy");
        return new BackupRemovalPlan(source, (string)spec["scope"]);
    }
}
