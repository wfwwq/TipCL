// 对外门面（§4 RollbackService）：UI、AI 工具、MCP、命令行验收都只走这里。
// 启动前 BeginSession 拍基线；退出后 EndSession 算 diff、过滤噪声、聚类成操作并落时间线。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Companion;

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
        public string WorldId = "";
        public string SessionId = "";
        public bool Companion;
    }

    private static string NewSnapshotId(string prefix)
        => prefix + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N");

    internal static string NewSessionId()
        => "s" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);

    private static string PendingPath(string gameDir) => Path.Combine(TimeMachineRoot(gameDir), PendingName);

    /// <summary>
    /// 启动前：给每个世界拍一份基线。大存档第一次会慢（要复制整个 region），
    /// 之后只复制变化的文件。返回拍了几个世界。
    /// </summary>
    public static int BeginSession(Instance instance, string gameDir, Action<string, long, long>? progress = null)
        => BeginSession(instance, gameDir, progress, null);

    internal static int BeginSession(Instance instance, string gameDir, Action<string, long, long>? progress,
        string? linkedSession)
    {
        if (!Enabled) return 0;
        RollbackOptions options = RollbackOptions.FromConfig();
        List<PendingWorld> pending = new List<PendingWorld>();
        long startedAt = (long)Py.Time();
        List<string> worlds = ListWorlds(gameDir);
        foreach (string world in worlds)
        {
            try
            {
                string worldDir = Path.Combine(gameDir, "saves", world);
                // 存档管理里关掉了这个世界的时光机（tipcl/timemachine.json enabled=false）：不拍基线
                if (!SaveManager.IsTimeMachineEnabledFor(worldDir)) continue;
                // 先保证 world-id 存在（世界改名 / 复制都不丢时间线），再建按 id 的仓库。
                string worldId = WorldId.Ensure(worldDir);
                SnapshotStore store = StoreFor(gameDir, world);
                Anvil.BlockStateTable table = TableFor(store);
                _ = table;
                SnapshotManifest? previous = store.Latest();
                string id = NewSnapshotId("base");
                store.TakeSnapshot(store.WorldPath, id, previous, progress);
                pending.Add(new PendingWorld
                {
                    World = world,
                    WorldPath = store.WorldPath,
                    SnapshotId = id,
                    StartedAt = startedAt,
                    WorldId = worldId,
                    SessionId = linkedSession ?? NewSessionId(),
                });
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
                arr.Add(PyDict.Of("world", p.World, "world_path", p.WorldPath, "snapshot", p.SnapshotId,
                    "started", p.StartedAt, "world_id", p.WorldId, "session", p.SessionId, "companion", p.Companion));
            }
            Utils.WriteJson(PendingPath(gameDir), PyDict.Of("started", startedAt, "worlds", arr));
        }
        catch (Exception)
        {
            return pending.Count; // Do not prune using an older pending file after a write failure.
        }
        PruneOldSessions(gameDir, options);
        return pending.Count;
    }

    /// <summary>
    /// 退出后：拍 Head 快照，按 SourceSelector 选来源（auto 时：有可用日志用日志，否则快照），
    /// 日志来源再对账，最后落时间线。<paramref name="source"/> 是用户强制指定。
    /// </summary>
    public static List<SessionRecord> EndSession(Instance instance, string gameDir, Action<string>? log = null,
        SourcePreference source = SourcePreference.Auto)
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
            long startedAt = (long)Py.Int(Py.Or(wd.Get("started"), 0L));
            string worldDir = Path.Combine(gameDir, "saves", world);
            string worldId = Py.Str(Py.Or(wd.Get("world_id"), ""));
            string sessionId = Py.Str(Py.Or(wd.Get("session"), ""));
            bool companion = Py.Truthy(wd.Get("companion"));
            try
            {
                if (worldId.Length == 0) worldId = WorldId.Ensure(worldDir);
                SnapshotStore store = StoreFor(gameDir, world);

                // 混合方案 §4：退出时也拍 Head，对账和事后切来源都靠它。
                string headId = "";
                try
                {
                    SnapshotManifest head = store.TakeSnapshot(store.WorldPath,
                        NewSnapshotId("head"), store.Latest());
                    headId = head.Id;
                }
                catch (Exception ex)
                {
                    log?.Invoke("时光机: 拍 Head 快照失败: " + ex.Message);
                }

                if (!companion)
                {
                    // 启动挂接没记注入标记时，以「本次会话有日志」为准（模组在跑就是证据）。
                    companion = JournalReader.HasJournal(JournalReader.JournalDir(worldDir), sessionId);
                }
                SessionStub stub = new SessionStub
                {
                    SessionId = sessionId,
                    WorldId = worldId,
                    WorldName = world,
                    WorldPath = worldDir,
                    StartMs = startedAt,
                    BaseSnapshot = snapshotId,
                    HeadSnapshot = headId,
                    CompanionInjected = companion,
                    CompanionReason = companion ? "" : I18nCore.Tr("没有伴生模组日志"),
                };
                SessionRecord? s = AnalyzeWithSource(gameDir, world, snapshotId, startedAt, log, options, source, stub);
                if (s != null) result.Add(s);
            }
            catch (Exception ex)
            {
                log?.Invoke("时光机: 分析 " + world + " 失败: " + ex.Message);
            }
        }
        return result;
    }

    /// <summary>算一个世界的会话（快照 diff → 噪声过滤 → 聚类 → 命名 → 落盘）。行为与旧版一致。</summary>
    public static SessionRecord? Analyze(string gameDir, string world, string snapshotId, long startedAt,
        Action<string>? log, RollbackOptions? options = null)
    {
        options ??= RollbackOptions.FromConfig();
        SnapshotStore store = StoreFor(gameDir, world);
        SnapshotManifest? manifest = store.LoadManifest(snapshotId);
        if (manifest == null) return null;
        SessionRecord? session = SnapshotDiffSource.BuildSession(store, world, manifest, startedAt, log, options);
        if (session == null) return null;
        TimelineStore.SaveFull(store, session);
        return session;
    }


    /// <summary>
    /// 按来源选择（§5）算一个会话：auto 时日志优先、不可用退回快照；
    /// 日志来源会再做一次对账（§6），未记录的变化放进 Unrecorded。
    /// </summary>
    public static SessionRecord? AnalyzeWithSource(string gameDir, string world, string snapshotId, long startedAt,
        Action<string>? log, RollbackOptions? options = null, SourcePreference preference = SourcePreference.Auto,
        SessionStub? stub = null, string? headSnapshotId = null)
    {
        options ??= RollbackOptions.FromConfig();
        string worldDir = Path.Combine(gameDir, "saves", world);
        string worldId = WorldId.TryRead(worldDir) ?? "";
        stub ??= new SessionStub

        {
            WorldName = world,
            WorldPath = worldDir,
            WorldId = worldId,
            StartMs = startedAt,
            BaseSnapshot = snapshotId,
            HeadSnapshot = headSnapshotId ?? "",
        };
        if (string.IsNullOrEmpty(stub.WorldId)) stub.WorldId = worldId;
        if (string.IsNullOrEmpty(stub.WorldPath)) stub.WorldPath = worldDir;
        if (string.IsNullOrEmpty(stub.WorldName)) stub.WorldName = world;
        if (stub.StartMs <= 0) stub.StartMs = startedAt;

        WorldRef worldRef = new WorldRef
        {
            GameDir = gameDir,
            WorldName = world,
            WorldPath = stub.WorldPath,
            WorldId = stub.WorldId,
        };
        SnapshotStore store = StoreFor(gameDir, world);
        Anvil.BlockStateTable table = TableFor(store);

        SourceSelection selection = SourceSelector.Select(worldRef, stub, preference, table);
        log?.Invoke("时光机: " + world + " 来源=" + selection.Source + " 状态=" + selection.Health + "（" + selection.Reason + "）");

        SessionRecord? session = null;
        if (selection.UseCompanion)
            session = CompanionLogSource.BuildSession(worldRef, stub, table, null, null, default, log);
        SourceKind chosen = SourceKind.SnapshotDiff;
        SessionHealth health = SessionHealth.Unverified;
        bool external = selection.External;
        if (session != null)
        {
            chosen = SourceKind.CompanionLog;
            health = selection.Health;
        }
        else
        {
            SnapshotManifest? manifest = store.LoadManifest(snapshotId);
            if (manifest == null) return null;
            session = SnapshotDiffSource.BuildSession(store, world, manifest, startedAt, log, options);
            if (session == null) return null;
            if (selection.UseCompanion)
                log?.Invoke("时光机: 日志不可用，本次退回快照识别");
            external = false;
        }

        session.Source = chosen;
        session.Health = health;
        session.External = external;
        if (string.IsNullOrEmpty(session.WorldId)) session.WorldId = stub.WorldId;

        if (chosen == SourceKind.CompanionLog)
        {
            SnapshotManifest? baseManifest = store.LoadManifest(snapshotId);
            if (baseManifest != null)
            {
                // 日志只记方块；实体与玩家数据仍然从快照 diff 补进来，单独成操作。
                try
                {
                    EntityDiffResult entityDiff = EntityDiff.Diff(baseManifest, store, store.WorldPath);
                    PlayerDataDiffResult playerDiff = PlayerDataDiff.Diff(baseManifest, store, store.WorldPath);
                    List<WorldOperation> extras = SnapshotDiffSource.BuildExtraOps(entityDiff, playerDiff, table, options, 0);
                    int n = 1;
                    foreach (WorldOperation op in extras) op.Id = session.Id + "#x" + n++;
                    session.Operations.AddRange(extras);
                    session.NaturalEntityChanges = entityDiff.Changes.Where(c => c.Natural).ToList();
                }
                catch (Exception ex)
                {
                    log?.Invoke("时光机: 实体/玩家数据比对失败（不影响日志切分）: " + ex.Message); // i18n:ignore(日志,不面向用户)
                }
                try
                {
                    ReconcileResult reconciled = Reconciler.Reconcile(session, store, baseManifest, store.WorldPath, table, options, log);
                    session.Unrecorded = reconciled.Unrecorded;
                    // 完整日志对账后是 Reconciled；不完整日志保持 Incomplete（对账只是补差）。
                    if (session.Health == SessionHealth.Complete) session.Health = SessionHealth.Reconciled;
                    if (reconciled.Diagnostics.Count > 0)
                    {
                        string note = I18nCore.Tr("对账: {n} 处日志与快照不一致").Replace("{n}", reconciled.Diagnostics.Count.ToString());
                        session.Note = session.Note.Length == 0 ? note : session.Note + "; " + note;
                    }
                }
                catch (Exception ex)
                {
                    log?.Invoke("时光机: 对账失败（不影响日志切分）: " + ex.Message);
                }
            }
        }

        TimelineStore.SaveFull(store, session);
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
        List<EntityChange> entityChanges = new List<EntityChange>();
        List<PlayerDataChange> fileChanges = new List<PlayerDataChange>();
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
                entityChanges.AddRange(op.EntityChanges);
                fileChanges.AddRange(op.FileChanges);
                wanted.Remove(op.Id);
            }
        }
        if (changes.Count == 0 && entityChanges.Count == 0 && fileChanges.Count == 0) return plan;
        using HeadWorld head = new HeadWorld(store.WorldPath, table);
        plan = RollbackPlanner.Plan(changes, entityChanges, fileChanges, head, head, store, conflictMode);
        plan.OperationIds = new List<string>(operationIds ?? Array.Empty<string>());
        plan.ConflictMode = conflictMode;
        return plan;
    }

    /// <summary>执行回滚：整档备份 → 写回 → 把这次写回本身登记成一个会话（撤销回滚就是再回滚它）。</summary>
    public static RollbackApplyResult Apply(Instance instance, string world, RollbackPlan plan,
        Action<string, long, long>? progress = null, Action<string>? log = null)
    {
        RollbackApplyResult result = new RollbackApplyResult();
        if (!plan.HasWork)
        {
            result.Errors.Add(I18nCore.Tr("没有可写入的改动"));
            return result;
        }
        string worldDir = Path.Combine(instance.path, "saves", world);
        if (!Directory.Exists(worldDir))
        {
            result.Errors.Add(I18nCore.Tr("存档不存在: {world}").Replace("{world}", world));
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
            result.Errors.Add(I18nCore.Tr("回滚前备份失败: {error}").Replace("{error}", ex.Message));
            return result;
        }
        using FileStream? lockStream = TryAcquireWorldLock(worldDir);
        if (lockStream == null)
        {
            result.Errors.Add(I18nCore.Tr("存档正被游戏占用（session.lock 锁不住），请先退出游戏"));
            return result;
        }

        SnapshotStore store = StoreFor(instance.path, world);
        Anvil.BlockStateTable table = TableFor(store);
        // forceRehash：即使外部编辑保留了时间戳，也要按当前内容生成撤销基线。
        SnapshotManifest before = store.TakeSnapshot(worldDir, NewSnapshotId("base"), store.Latest(), null,
            forceRehash: true);
        long startedAt = (long)Py.Time();

        RollbackApplyResult applied = RollbackApplier.Apply(plan, worldDir, table, progress, store: store);
        result.BlocksWritten = applied.BlocksWritten;
        result.BlockEntitiesWritten = applied.BlockEntitiesWritten;
        result.RegionsTouched = applied.RegionsTouched;
        result.EntitiesWritten = applied.EntitiesWritten;
        result.EntityChunksWritten = applied.EntityChunksWritten;
        result.EntityRegionsTouched = applied.EntityRegionsTouched;
        result.FilesWritten = applied.FilesWritten;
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
                inverse.Note = I18nCore.Tr("这次回滚自身，可撤销");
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
        var pendingSnapshots = new HashSet<string>(StringComparer.Ordinal);
        string pending = PendingPath(gameDir);
        if (File.Exists(pending))
        {
            try
            {
                if (Utils.ReadJson(pending) is not PyDict record || record.Get("worlds") is not IEnumerable<object> worlds) return;
                foreach (var item in worlds)
                {
                    if (item is not PyDict row || row.Get("snapshot") is not string id || id.Length == 0) return;
                    pendingSnapshots.Add(id);
                }
            }
            catch (Exception) { return; } // Without the active baselines the GC cannot mark their objects.
        }
        foreach (string world in ListWorlds(gameDir))
        {
            try
            {
                SnapshotStore store = StoreFor(gameDir, world);
                List<SessionRecord> sessions = TimelineStore.LoadSessions(store);
                long cutoff = (long)Py.Time() - (long)options.KeepDays * 86400L;
                HashSet<string> keep = new HashSet<string>(pendingSnapshots, StringComparer.Ordinal);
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
                List<SnapshotManifest> manifests = store.ListManifests();
                if (manifests.Count > 0) keep.Add(manifests[0].Id);
                foreach (var manual in manifests.Where(m => m.Id.StartsWith("manual-", StringComparison.Ordinal))
                    .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id, StringComparer.Ordinal)
                    .Take(Math.Max(0, options.KeepManualSnapshots)))
                    keep.Add(manual.Id);
                store.CollectGarbage(keep);
            }
            catch (Exception)
            {
            }
        }
    }
}
