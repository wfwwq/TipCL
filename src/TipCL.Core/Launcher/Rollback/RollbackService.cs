// 对外门面（§4 RollbackService）：UI、AI 工具、MCP、命令行验收都只走这里。
// 启动前 BeginSession 拍基线；退出后 EndSession 算 diff、过滤噪声、聚类成操作并落时间线。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public sealed class RollbackService
{
    private const string PendingName = "pending.json";

    public static string TimeMachineRoot(string instanceDir) => Path.Combine(instanceDir, "backups", "timemachine");

    public static bool Enabled => RollbackOptions.FromConfig().Enabled;

    public static List<string> ListWorlds(string gameDir)
    {
        List<string> list = new List<string>();
        string saves = Path.Combine(gameDir, "saves");
        if (!Directory.Exists(saves)) return list;
        foreach (string dir in Directory.EnumerateDirectories(saves))
        {
            if (File.Exists(Path.Combine(dir, "level.dat"))) list.Add(Path.GetFileName(dir));
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static SnapshotStore StoreFor(string gameDir, string worldName)
        => new SnapshotStore(gameDir, worldName, Path.Combine(gameDir, "saves", worldName));

    /// <summary>方块状态表（时间线里存的是它的 id，跨进程要靠 states.idx 保持一致）。</summary>
    public static Anvil.BlockStateTable TableFor(SnapshotStore store)
    {
        Anvil.BlockStateTable table = Anvil.BlockStateTable.Load(store.StatesPath);
        Anvil.BlockStateTable.UseShared(table);
        return table;
    }

    private sealed class PendingWorld
    {
        public string World = "";
        public string WorldPath = "";
        public string SnapshotId = "";
        public long StartedAt;
    }

    private static string PendingPath(string gameDir) => Path.Combine(TimeMachineRoot(gameDir), PendingName);

    /// <summary>
    /// 启动前：给每个世界拍一份基线。大存档第一次会慢（要复制整个 region），
    /// 之后只复制变化的文件。返回拍了几个世界。
    /// </summary>
    public static int BeginSession(Instance instance, string gameDir, Action<string, long, long>? progress = null)
    {
        if (!Enabled) return 0;
        RollbackOptions options = RollbackOptions.FromConfig();
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        List<PendingWorld> pending = new List<PendingWorld>();
        long startedAt = (long)Py.Time();
        List<string> worlds = ListWorlds(gameDir);
        foreach (string world in worlds)
        {
            try
            {
                SnapshotStore store = StoreFor(gameDir, world);
                Anvil.BlockStateTable table = TableFor(store);
                _ = table;
                SnapshotManifest? previous = store.Latest();
                string id = "base-" + stamp;
                store.TakeSnapshot(store.WorldPath, id, previous, progress);
                pending.Add(new PendingWorld { World = world, WorldPath = store.WorldPath, SnapshotId = id, StartedAt = startedAt });
            }
            catch (Exception)
            {
                // 单个世界坏了不该挡住启动
            }
        }
        try
        {
            Directory.CreateDirectory(TimeMachineRoot(gameDir));
            List<object> arr = new List<object>();
            foreach (PendingWorld p in pending)
            {
                arr.Add(PyDict.Of("world", p.World, "world_path", p.WorldPath, "snapshot", p.SnapshotId, "started", p.StartedAt));
            }
            Utils.WriteJson(PendingPath(gameDir), PyDict.Of("started", startedAt, "worlds", arr));
        }
        catch (Exception)
        {
        }
        PruneOldSessions(gameDir, options);
        return pending.Count;
    }

    /// <summary>退出后：对每个有待处理基线的世界算 diff、聚类、落时间线。</summary>
    public static List<SessionRecord> EndSession(Instance instance, string gameDir, Action<string>? log = null)
    {
        List<SessionRecord> result = new List<SessionRecord>();
        string pendingPath = PendingPath(gameDir);
        if (!File.Exists(pendingPath)) return result;
        PyDict? pending = null;
        try { pending = Utils.ReadJson(pendingPath) as PyDict; } catch (Exception) { }
        if (pending == null) return result;
        RollbackOptions options = RollbackOptions.FromConfig();
        try { File.Delete(pendingPath); } catch (Exception) { }

        if (pending.Get("worlds") is not IEnumerable<object> worlds) return result;
        foreach (object o in worlds)
        {
            if (o is not PyDict wd) continue;
            string world = Py.Str(Py.Or(wd.Get("world"), ""));
            string snapshotId = Py.Str(Py.Or(wd.Get("snapshot"), ""));
            if (world.Length == 0 || snapshotId.Length == 0) continue;
            try
            {
                SessionRecord? s = Analyze(gameDir, world, snapshotId, (long)Py.Int(Py.Or(wd.Get("started"), 0L)), log, options);
                if (s != null) result.Add(s);
            }
            catch (Exception ex)
            {
                log?.Invoke("时光机: 分析 " + world + " 失败: " + ex.Message);
            }
        }
        return result;
    }

    /// <summary>算一个世界的会话（diff → 噪声过滤 → 聚类 → 命名 → 落盘）。</summary>
    public static SessionRecord? Analyze(string gameDir, string world, string snapshotId, long startedAt,
        Action<string>? log, RollbackOptions? options = null)
    {
        options ??= RollbackOptions.FromConfig();
        SnapshotStore store = StoreFor(gameDir, world);
        Anvil.BlockStateTable table = TableFor(store);
        SnapshotManifest? manifest = store.LoadManifest(snapshotId);
        if (manifest == null) return null;

        string endedId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        // 会话 id 是时间线的主键,只到秒:退出游戏后同一秒内又来一次回滚(自动化 / 测试)会把上一条覆盖掉。
        // 撞了就加 -2、-3 后缀,保证「回滚自身」这条会话总是新的一条。
        HashSet<string> taken = new HashSet<string>(TimelineStore.LoadSessions(store).Select(s => s.Id), StringComparer.Ordinal);
        if (taken.Contains(endedId))
        {
            string baseId = endedId;
            for (int n = 2; ; n++)
            {
                endedId = baseId + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!taken.Contains(endedId)) break;
            }
        }
        DiffResult diff = WorldDiff.Diff(manifest, store, store.WorldPath, table, log);
        int natural = NoiseFilter.MarkNatural(diff.Changes, table);

        List<BlockChange> real = diff.Changes.Where(c => !c.Natural).ToList();
        List<BlockChange> naturalChanges = diff.Changes.Where(c => c.Natural).ToList();

        List<WorldOperation> ops = ChangeClusterer.Cluster(real, table, options);
        foreach (WorldOperation op in ops)
        {
            op.Name = OperationNamer.Name(op, table);
            if (string.IsNullOrEmpty(op.Id)) op.Id = "op-" + (ops.IndexOf(op) + 1);
        }

        SessionRecord session = new SessionRecord
        {
            Id = endedId,
            WorldName = world,
            WorldPath = store.WorldPath,
            StartedAt = startedAt > 0 ? startedAt : manifest.CreatedAt,
            EndedAt = (long)Py.Time(),
            DataVersion = manifest.DataVersion,
            GameVersion = manifest.GameVersion,
            SnapshotId = snapshotId,
            ChangeCount = diff.Changes.Count,
            NaturalCount = natural,
            NewChunkCount = diff.NewChunks,
            Analyzed = true,
            Operations = ops,
            NaturalChanges = naturalChanges,
        };
        if (diff.HasLz4) session.Note = "存档里有 LZ4 压缩区块，本版本暂不支持回滚";
        else if (diff.Warnings.Count > 0) session.Note = string.Join("; ", diff.Warnings.Take(3));
        if (ops.Count == 0 && session.Note.Length == 0) session.Note = "这次没有检测到方块变化";
        TimelineStore.SaveFull(store, session);
        log?.Invoke($"时光机: {world} 检测到 {ops.Count} 个操作（{real.Count} 块）+ {naturalChanges.Count} 处自然变化");
        return session;
    }

    public static List<SessionRecord> Sessions(string gameDir, string world)
        => TimelineStore.LoadSessions(StoreFor(gameDir, world));

    public static SessionRecord? Session(string gameDir, string world, string sessionId)
        => TimelineStore.LoadFull(StoreFor(gameDir, world), sessionId);

    /// <summary>
    /// 生成回滚计划（三方比对），不写盘。
    /// <paramref name="sessionId"/> 非空时只在该会话里找操作：AI 工具的 id 带会话前缀，
    /// 同一个世界多个会话的操作 id 会重名（都是 op-1、op-2…），不带这一层会回滚到别的会话。
    /// </summary>
    public static RollbackPlan Preview(string gameDir, string world, IEnumerable<string> operationIds, string conflictMode = "skip",
        string? sessionId = null)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        Anvil.BlockStateTable table = TableFor(store);
        List<SessionRecord> sessions = TimelineStore.LoadSessions(store);
        HashSet<string> wanted = new HashSet<string>(operationIds ?? Array.Empty<string>(), StringComparer.Ordinal);
        List<BlockChange> changes = new List<BlockChange>();
        RollbackPlan plan = new RollbackPlan { ConflictMode = conflictMode };
        foreach (SessionRecord index in sessions)
        {
            if (!string.IsNullOrEmpty(sessionId) && index.Id != sessionId) continue;
            if (!index.Operations.Any(o => wanted.Contains(o.Id))) continue;
            SessionRecord? full = TimelineStore.LoadFull(store, index.Id);
            if (full == null) continue;
            foreach (WorldOperation op in full.Operations)
            {
                if (!wanted.Contains(op.Id)) continue;
                // 不同会话的操作 id 可能重名，带会话前缀更稳；这里按会话顺序取第一个匹配。
                if (plan.OperationIds.Contains(op.Id)) continue;
                plan.OperationIds.Add(op.Id);
                changes.AddRange(op.Changes);
                wanted.Remove(op.Id);
            }
        }
        if (changes.Count == 0) return plan;
        using HeadWorld head = new HeadWorld(store.WorldPath, table);
        plan = RollbackPlanner.Plan(changes, head, conflictMode);
        plan.OperationIds = new List<string>(operationIds ?? Array.Empty<string>());
        plan.ConflictMode = conflictMode;
        return plan;
    }

    /// <summary>执行回滚：整档备份 → 写回 → 把这次写回本身登记成一个会话（撤销回滚就是再回滚它）。</summary>
    public static RollbackApplyResult Apply(Instance instance, string world, RollbackPlan plan,
        Action<string, long, long>? progress = null, Action<string>? log = null)
    {
        RollbackApplyResult result = new RollbackApplyResult();
        if (!plan.Writes.Any() && !plan.Conflicts.Any())
        {
            result.Errors.Add("没有可写入的改动");
            return result;
        }
        string worldDir = Path.Combine(instance.path, "saves", world);
        if (!Directory.Exists(worldDir))
        {
            result.Errors.Add("存档不存在: " + world);
            return result;
        }
        // 顺序：先整档备份，再抢 session.lock，最后才动 region。
        // 反过来会把 session.lock 自己锁住，备份的 zip 读不了它（实测：FileShare.None 下 Saves.BackupSave 直接失败）。
        try
        {
            Saves.BackupSave(instance, world, null, (Action<string, long, long>)((msg, d, t) => progress?.Invoke("备份: " + msg, d, t)));
        }
        catch (Exception ex)
        {
            result.Errors.Add("回滚前备份失败: " + ex.Message);
            return result;
        }
        using FileStream? lockStream = TryAcquireWorldLock(worldDir);
        if (lockStream == null)
        {
            result.Errors.Add("存档正被游戏占用（session.lock 锁不住），请先退出游戏");
            return result;
        }

        SnapshotStore store = StoreFor(instance.path, world);
        Anvil.BlockStateTable table = TableFor(store);
        // forceRehash：size+mtime 只到秒，同一秒内的改动会被误判成「没变」，撤销会话就会记错内容。
        SnapshotManifest before = store.TakeSnapshot(worldDir, "base-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), store.Latest(), null,
            forceRehash: true);
        long startedAt = (long)Py.Time();

        RollbackApplyResult applied = RollbackApplier.Apply(plan, worldDir, table, progress);
        result.BlocksWritten = applied.BlocksWritten;
        result.BlockEntitiesWritten = applied.BlockEntitiesWritten;
        result.RegionsTouched = applied.RegionsTouched;
        result.Errors.AddRange(applied.Errors);
        if (!applied.Ok)
        {
            log?.Invoke("时光机: 写回失败，安全备份仍在 " + Saves.BackupsDir(instance));
            return result;
        }

        try
        {
            SessionRecord? inverse = Analyze(instance.path, world, before.Id, startedAt, log);
            if (inverse != null)
            {
                inverse.IsRollback = true;
                inverse.RollbackOf = string.Join(",", plan.OperationIds);
                inverse.Note = "这次回滚自身，可撤销";
                TimelineStore.SaveFull(store, inverse);
                result.UndoSessionId = inverse.Id;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke("时光机: 回滚已写入，但登记撤销会话失败: " + ex.Message);
        }
        return result;
    }

    private static FileStream? TryAcquireWorldLock(string worldDir)
    {
        try
        {
            string path = Path.Combine(worldDir, "session.lock");
            Directory.CreateDirectory(worldDir);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>保留策略（§6.3）：超出 keep_sessions / keep_days 的会话连同清单一起清理。</summary>
    public static void PruneOldSessions(string gameDir, RollbackOptions options)
    {
        foreach (string world in ListWorlds(gameDir))
        {
            try
            {
                SnapshotStore store = StoreFor(gameDir, world);
                List<SessionRecord> sessions = TimelineStore.LoadSessions(store);
                long cutoff = (long)Py.Time() - (long)options.KeepDays * 86400L;
                HashSet<string> keep = new HashSet<string>(StringComparer.Ordinal);
                int n = 0;
                foreach (SessionRecord s in sessions.OrderByDescending(x => x.StartedAt))
                {
                    bool tooOld = options.KeepDays > 0 && s.StartedAt < cutoff;
                    bool tooMany = options.KeepSessions > 0 && n >= options.KeepSessions;
                    if (tooOld || tooMany)
                    {
                        TimelineStore.Delete(store, s.Id);
                        continue;
                    }
                    keep.Add(s.SnapshotId);
                    n++;
                }
                // 刚拍的基线还没有对应的时间线会话（等退出后才算 diff），必须显式保住，
                // 否则首次拍快照就会被 GC 清空对象块。
                SnapshotManifest? latest = store.Latest();
                if (latest != null) keep.Add(latest.Id);
                store.CollectGarbage(keep);
            }
            catch (Exception)
            {
            }
        }
    }
}
