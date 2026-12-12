using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public sealed partial class RollbackService
{
    public static SnapshotRetentionPlan PreviewCleanup(string gameDir, string world)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, PurposePrune);
        var protectedIds = new HashSet<string>(SnapshotPending(gameDir).Select(p => p.SnapshotId), StringComparer.Ordinal);
        string before = ApplyIntentBefore(store, out bool intentExists);
        if (before.Length > 0) protectedIds.Add(before);
        if (intentExists)
            return new SnapshotRetentionPlan { Blocked = true, Notes = new List<string> { I18nCore.Tr("回档事务尚未完成，暂不清理") } };
        return store.PlanRetention(RollbackOptions.FromConfig(), protectedIds);
    }

    public static long Cleanup(string gameDir, string world, string expectedToken)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, PurposePrune);
        SnapshotRetentionPlan plan = PreviewCleanup(gameDir, world);
        if (plan.Blocked || plan.Token != expectedToken)
            throw new IOException(I18nCore.Tr("清理计划已变化或被阻止，请重新预览"));
        return ApplyRetention(store, plan);
    }

    private static long ApplyRetention(SnapshotStore store, SnapshotRetentionPlan plan)
    {
        if (plan.Blocked) return 0;
        List<SessionRecord> all = TimelineStore.LoadSessions(store);
        var removed = all.Where(s => plan.RemoveSessions.Contains(s.Id)).ToList();
        foreach (SessionRecord session in removed) TimelineStore.Delete(store, session.Id);
        PruneJournals(store, removed, all.Where(s => !plan.RemoveSessions.Contains(s.Id)));
        return store.CollectGarbage(plan.KeepSnapshots);
    }

    private static long PruneManaged(SnapshotStore store, RollbackOptions options, ISet<string> pendingSnaps)
    {
        string before = ApplyIntentBefore(store, out bool intentExists);
        if (intentExists) return 0;
        var protect = new HashSet<string>(pendingSnaps, StringComparer.Ordinal);
        if (before.Length > 0) protect.Add(before);
        return ApplyRetention(store, store.PlanRetention(options, protect));
    }
}
