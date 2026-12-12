using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher.Rollback;

namespace TipCL.Core.Launcher;

internal static class TimelineSnapshots
{
    public static bool IsSnapshotComplete(SnapshotStore store, SnapshotManifest manifest, Dictionary<string, bool>? present = null)
    {
        foreach (SnapshotFile f in manifest.Files.Values)
        {
            if (string.IsNullOrEmpty(f.Sha)) return false;
            if (present != null && present.TryGetValue(f.Sha, out bool ok))
            {
                if (!ok) return false;
                continue;
            }
            bool exists;
            try { exists = File.Exists(store.ResolveObjectPath(f.Sha)); } catch (Exception) { exists = false; }
            if (present != null) present[f.Sha] = exists;
            if (!exists) return false;
        }
        return true;
    }

    /// <summary>对象齐全、能拿来还原的快照清单（新的在前）。会解析全部清单：不要在 UI 线程上调。</summary>
    public static List<SnapshotManifest> CompleteSnapshots(SnapshotStore store)
    {
        Dictionary<string, bool> present = new Dictionary<string, bool>(StringComparer.Ordinal);
        return store.ListManifests().Where(m => IsSnapshotComplete(store, m, present)).ToList();
    }

    internal static void Describe(WorldSummary s)
    {
        string gameDir = s.GameDir, folder = s.Folder;
        s.Format = WorldFormat.Probe(s.Path);
        if (s.VersionName.Length == 0) s.VersionName = s.Format.VersionName;
        s.TimeMachineGlobal = RollbackOptions.FromConfig().Enabled;
        s.TimeMachineWorld = SaveManager.IsTimeMachineEnabledFor(s.Path);
        s.WorldId = Rollback.Companion.WorldId.TryRead(s.Path) ?? "";
        // 仓库按世界真实位置定位（与时光机对话框 / 启动流程同一个 StoreFor），只数对象齐全的清单
        SnapshotStore store = RollbackService.StoreFor(gameDir, folder);
        foreach (SnapshotManifest m in CompleteSnapshots(store))
        {
            s.SnapshotCount++;
            long t = TimeUnits.ToSeconds(m.CreatedAt);
            if (t > s.LatestSnapshotAt) s.LatestSnapshotAt = t;
        }
    }

    /// <summary>时光机正在用这个世界（整理时间线 / 回滚 / 拍快照）时，存档管理的写操作等多久就放弃。</summary>
    public static string SnapshotNow(string gameDir, string folder, Action<string, long, long>? progress = null)
    {
        string worldDir = SaveSafety.Child(System.IO.Path.Combine(gameDir, "saves"), folder);
        if (!Directory.Exists(worldDir)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + folder);
        using (WorldLocks.Acquire(worldDir, I18nCore.Tr("手动拍快照"), SaveManager.BusyTimeout))
        {
            SaveManager.EnsureNotLocked(worldDir);
            Rollback.Companion.WorldId.Ensure(worldDir);
            SnapshotStore store = RollbackService.StoreFor(gameDir, folder);
            _ = RollbackService.TableFor(store);
            // 毫秒 + 随机后缀：同一秒点两次不会互相覆盖（A8）；前缀 manual- 让保留策略认得它
            string id = RollbackService.NewSnapshotId("manual");
            store.TakeSnapshot(store.WorldPath, id, store.Latest(), progress, forceRehash: true);
            return id;
        }
    }

}
