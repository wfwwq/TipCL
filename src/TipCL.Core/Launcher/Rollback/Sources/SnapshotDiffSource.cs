// 路线 A 的来源：manifest → WorldDiff → NoiseFilter → ChangeClusterer → OperationNamer。
// 从 RollbackService.Analyze 原样搬过来，行为不变；混入混合方案后由 SourceSelector 选择。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public sealed class SnapshotDiffSource : IOperationSource
{
    public SourceKind Kind => SourceKind.SnapshotDiff;

    public SourceAvailability Probe(WorldRef world, SessionStub stub)
    {
        string worldDir = ResolveWorldDir(world);
        if (!Directory.Exists(worldDir)) return SourceAvailability.No("世界目录不存在");
        if (string.IsNullOrEmpty(stub.BaseSnapshot)) return SourceAvailability.No("没有会话开始前的快照");
        SnapshotStore store = StoreFor(world);
        return store.LoadManifest(stub.BaseSnapshot) == null
            ? SourceAvailability.No("快照清单不存在: " + stub.BaseSnapshot)
            : SourceAvailability.Yes("快照 diff");
    }

    public SessionRecord Build(WorldRef world, SessionStub stub, Action<double>? progress, CancellationToken ct)
    {
        SnapshotStore store = StoreFor(world);
        SnapshotManifest? manifest = store.LoadManifest(stub.BaseSnapshot);
        if (manifest == null)
        {
            return new SessionRecord
            {
                Id = stub.SessionId,
                WorldName = world.WorldName,
                WorldPath = ResolveWorldDir(world),
                WorldId = world.WorldId,
                SnapshotId = stub.BaseSnapshot,
                StartedAt = stub.StartMs,
                EndedAt = stub.EndMs,
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Analyzed = false,
                Note = "找不到会话开始前的快照清单: " + stub.BaseSnapshot,
            };
        }
        progress?.Invoke(0.1);
        SessionRecord session = BuildSession(store, world.WorldName, manifest, stub.StartMs, null, null, ct);
        progress?.Invoke(1.0);
        return session;
    }

    /// <summary>算一个世界的会话（diff → 噪声过滤 → 聚类 → 命名）。manifest 缺失返回 null。</summary>
    public static SessionRecord? BuildSession(SnapshotStore store, string world, SnapshotManifest manifest,
        long startedAt, Action<string>? log, RollbackOptions? options = null, CancellationToken ct = default)
    {
        options ??= RollbackOptions.FromConfig();
        Anvil.BlockStateTable table = BlockStateTable.Load(store.StatesPath);
        BlockStateTable.UseShared(table);

        string endedId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        // 会话 id 是时间线主键，只精确到秒：同一秒里再来一次（自动化 / 回滚自身）会覆盖上一条，撞了加后缀。
        HashSet<string> taken = new HashSet<string>(TimelineStore.LoadSessions(store).Select(x => x.Id), StringComparer.Ordinal);
        if (taken.Contains(endedId))
        {
            string baseId = endedId;
            for (int n = 2; ; n++)
            {
                endedId = baseId + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!taken.Contains(endedId)) break;
            }
        }
        DiffResult diff = WorldDiff.Diff(manifest, store, store.WorldPath, table, log, ct);
        int natural = NoiseFilter.MarkNatural(diff.Changes, table);

        List<BlockChange> real = diff.Changes.Where(c => !c.Natural).ToList();
        List<BlockChange> naturalChanges = diff.Changes.Where(c => c.Natural).ToList();

        List<WorldOperation> ops = ChangeClusterer.Cluster(real, table, options);
        foreach (WorldOperation op in ops)
        {
            op.Name = OperationNamer.Name(op, table);
            if (string.IsNullOrEmpty(op.Id)) op.Id = "op-" + (ops.IndexOf(op) + 1);
            op.Source = SourceKind.SnapshotDiff;
            op.Confidence = Confidence.Medium;
        }

        // 实体与玩家数据是独立类别：各自 diff、各自成操作，和方块共享 op 编号空间。
        EntityDiffResult entityDiff = EntityDiff.Diff(manifest, store, store.WorldPath, ct);
        PlayerDataDiffResult playerDiff = PlayerDataDiff.Diff(manifest, store, store.WorldPath);
        List<WorldOperation> extras = BuildExtraOps(entityDiff, playerDiff, table, options, ops.Count);
        ops.AddRange(extras);
        if (entityDiff.SkippedLegacy || playerDiff.SkippedLegacy)
            log?.Invoke("时光机: 基线快照是旧格式，本次不比对实体与玩家数据"); // i18n:ignore(日志,不面向用户)
        if (entityDiff.HasLz4) diff.HasLz4 = true;

        SessionRecord session = new SessionRecord
        {
            Id = endedId,
            WorldName = world,
            WorldPath = store.WorldPath,
            StartedAt = startedAt > 0 ? startedAt : manifest.CreatedAt,
            EndedAt = (long)Py.Time(),
            DataVersion = manifest.DataVersion,
            GameVersion = manifest.GameVersion,
            SnapshotId = manifest.Id,
            ChangeCount = diff.Changes.Count,
            NaturalCount = natural,
            NewChunkCount = diff.NewChunks,
            Analyzed = true,
            Operations = ops,
            NaturalChanges = naturalChanges,
            NaturalEntityChanges = entityDiff.Changes.Where(c => c.Natural).ToList(),
            Source = SourceKind.SnapshotDiff,
            Health = SessionHealth.Unverified,
        };
        if (diff.HasLz4) session.Note = "存档里有 LZ4 压缩区块，本版本暂不支持回滚";
        else if (diff.Warnings.Count > 0) session.Note = string.Join("; ", diff.Warnings.Take(3));
        if (ops.Count == 0 && session.Note.Length == 0) session.Note = "这次没有检测到变化";
        log?.Invoke($"时光机: {world} 检测到 {ops.Count} 个操作（{real.Count} 块、{extras.Sum(o => o.EntityCount)} 只实体、{extras.Sum(o => o.FileCount)} 个玩家数据文件）+ {naturalChanges.Count} 处自然变化");
        return session;
    }

    /// <summary>
    /// 实体与玩家数据的操作。编号从已有方块操作数接着排，保证同一会话里 op id 不重名。
    /// 旧快照的 diff 结果是空集，这里自然什么都不产出。
    /// </summary>
    internal static List<WorldOperation> BuildExtraOps(EntityDiffResult entityDiff, PlayerDataDiffResult playerDiff,
        BlockStateTable table, RollbackOptions options, int startIndex)
    {
        List<WorldOperation> ops = new List<WorldOperation>();
        int next = startIndex + 1;
        foreach (WorldOperation op in EntityClusterer.Cluster(entityDiff.Changes.Where(c => !c.Natural).ToList(), options))
        {
            op.Name = OperationNamer.Name(op, table);
            op.Id = "op-" + next++;
            op.Source = SourceKind.SnapshotDiff;
            op.Confidence = Confidence.Medium;
            ops.Add(op);
        }
        foreach (WorldOperation op in PlayerDataDiff.BuildOperations(playerDiff.Changes))
        {
            op.Id = "op-" + next++;
            op.Source = SourceKind.SnapshotDiff;
            op.Confidence = Confidence.Medium;
            ops.Add(op);
        }
        return ops;
    }

    internal static string ResolveWorldDir(WorldRef world)
        => world == null
            ? ""
            : !string.IsNullOrEmpty(world.WorldPath)
                ? world.WorldPath
                : Path.Combine(world.GameDir ?? "", "saves", world.WorldName ?? "");

    internal static SnapshotStore StoreFor(WorldRef world)
        => new SnapshotStore(world.GameDir ?? "", world.WorldName ?? "", ResolveWorldDir(world));
}
