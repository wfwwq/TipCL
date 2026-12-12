using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public sealed partial class RollbackService
{
    public static string CreateCheckpoint(string gameDir, string world, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160) throw new ArgumentException(I18nCore.Tr("名称需为 1–160 个字符"));
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, I18nCore.Tr("创建存档点"));
        string id = SaveManager.SnapshotNow(gameDir, world);
        // SnapshotNow 首次创建 world-id 后仓库位置会变化，不能继续使用旧的按名称仓库。
        StoreFor(gameDir, world).UpdateMetadata(id, name, "", true);
        return id;
    }

    public static void DeleteCheckpoint(string gameDir, string world, string id)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, PurposePrune);
        SnapshotManifest snapshot = store.LoadManifest(id) ?? throw new IOException(I18nCore.Tr("存档点不存在"));
        if (snapshot.Pinned) throw new IOException(I18nCore.Tr("请先解除存档点锁定"));
        if (ReadApplyIntent(store) != null || SnapshotPending(gameDir).Any(p => p.SnapshotId == id))
            throw new IOException(I18nCore.Tr("活动会话或未完成事务正在使用此存档点"));
        List<SessionRecord> sessions = TimelineStore.LoadSessions(store, out bool damaged);
        if (damaged || sessions.Any(s => s.SnapshotId == id || s.HeadSnapshotId == id))
            throw new IOException(I18nCore.Tr("时间线仍引用此存档点；请先处理对应会话"));
        string local = Path.Combine(store.SessionsDir, id + ".json");
        if (!File.Exists(local) || store.FallbackRoots.Any(root => File.Exists(Path.Combine(root, "sessions", id + ".json"))))
            throw new IOException(I18nCore.Tr("旧仓库中的只读快照不能在这里删除"));
        File.Delete(local);
        var keep = new HashSet<string>(store.ListManifests().Select(m => m.Id), StringComparer.Ordinal);
        // 空集合只清理孤儿对象；最后一份清单已显式删除，也应该释放它的内容块。
        store.CollectGarbage(keep);
    }
}
