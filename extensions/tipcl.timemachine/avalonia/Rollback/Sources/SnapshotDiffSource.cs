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
                Note = I18nCore.Tr("找不到会话开始前的快照清单: {id}").Replace("{id}", stub.BaseSnapshot),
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
        // 与规划 / 写回共用同一张状态表（RollbackService.TableFor），别自己另开一份
        Anvil.BlockStateTable table = RollbackService.TableFor(store);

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
        NoiseFilter.MarkNatural(diff.Changes, table);

        List<BlockChange> real = diff.Changes.Where(c => !c.Natural).ToList();
        List<BlockChange> naturalChanges = diff.Changes.Where(c => c.Natural).ToList();

        List<WorldOperation> ops = ChangeClusterer.Cluster(real, table, options);
        foreach (WorldOperation op in ops)
        {
            op.Name = OperationNamer.Name(op, table);
            if (string.IsNullOrEmpty(op.Id)) op.Id = "op-" + (ops.IndexOf(op) + 1);
            op.Source = SourceKind.SnapshotDiff;
            if (!OperationTags.Has(op, OperationTags.Container)) op.Confidence = Confidence.Medium;
        }
        MarkUpgradedChunks(ops, diff);

        // 实体与玩家数据是独立类别：各自 diff、各自成操作，和方块共享 op 编号空间。
        EntityDiffResult entityDiff = EntityDiff.Diff(manifest, store, store.WorldPath, ct);
        PlayerDataDiffResult playerDiff = PlayerDataDiff.Diff(manifest, store, store.WorldPath);
        List<WorldOperation> extras = BuildExtraOps(entityDiff, playerDiff, table, options, ops.Count);
        ops.AddRange(extras);
        if (entityDiff.SkippedLegacy || playerDiff.SkippedLegacy)
            log?.Invoke("时光机: 基线快照是旧格式，本次不比对实体与玩家数据"); // i18n:ignore(日志,不面向用户)

        SnapshotSync.ReadLevelDat(store.WorldPath, out int headDataVersion, out string headGameVersion);
        SessionRecord session = new SessionRecord
        {
            Id = endedId,
            WorldName = world,
            WorldPath = store.WorldPath,
            StartedAt = startedAt > 0 ? startedAt : manifest.CreatedAt,
            EndedAt = (long)Py.Time(),
            DataVersion = manifest.DataVersion,
            GameVersion = manifest.GameVersion,
            HeadDataVersion = headDataVersion,
            HeadGameVersion = headGameVersion,
            SnapshotId = manifest.Id,
            ChangeCount = diff.Changes.Count,
            NaturalCount = naturalChanges.Count,
            NewChunkCount = diff.NewChunks,
            Analyzed = true,
            Operations = ops,
            NaturalChanges = naturalChanges,
            NaturalEntityChanges = entityDiff.Changes.Where(c => c.Natural).ToList(),
            Source = SourceKind.SnapshotDiff,
            Health = SessionHealth.Unverified,
        };
        ApplyVersionGuard(session);
        AddDiagnostics(session, diff, entityDiff, playerDiff, log);
        if (ops.Count == 0 && session.Note.Length == 0) session.Note = I18nCore.Tr("这次没有检测到变化");
        log?.Invoke($"时光机: {world} 检测到 {ops.Count} 个操作（{real.Count} 块、{extras.Sum(o => o.EntityCount)} 只实体、{extras.Sum(o => o.FileCount)} 个玩家数据文件）+ {naturalChanges.Count} 处自然变化");
        return session;
    }

    /// <summary>方块操作里有区块在本次会话中被新版游戏升级过（区块 DataVersion 变了）：回滚会把旧版本的方块写回新格式区块。</summary>
    public static void MarkUpgradedChunks(List<WorldOperation> ops, DiffResult diff)
    {
        if (diff == null || diff.UpgradedChunks.Count == 0) return;
        foreach (WorldOperation op in ops)
        {
            if (!op.Changes.Any(c => diff.UpgradedChunks.Contains(WorldDiff.ChunkId(c.Dimension, c.ChunkX, c.ChunkZ)))) continue;
            op.DefaultSelected = false;
            OperationTags.Add(op, OperationTags.VersionMismatch);
            OperationTags.AddNote(op, I18nCore.Tr("这里的区块在本次会话中被新版本游戏升级过：回滚会写回旧版本的方块名和数据，新版本可能认不出（变成空气或别的方块），所以默认不勾选。"));
        }
    }

    /// <summary>基线与会话结束时的游戏版本不同：变化默认都不勾选，写回旧版本数据的风险写到每个操作上。</summary>
    public static void ApplyVersionGuard(SessionRecord session)
    {
        if (!session.VersionChanged) return;
        string from = session.GameVersion.Length > 0 ? session.GameVersion : session.DataVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string to = session.HeadGameVersion.Length > 0 ? session.HeadGameVersion : session.HeadDataVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string warning = I18nCore.Tr("这次会话里游戏版本变了（{from} → {to}，DataVersion {a} → {b}）：方块改名、新版地形补全等都会显示成变化，回滚会把旧版本的方块名 / 数据写回新版本的存档。所有变化默认不勾选，请逐项确认。")
            .Replace("{from}", from).Replace("{to}", to)
            .Replace("{a}", session.DataVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("{b}", session.HeadDataVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        session.Warnings.Add(warning);
        session.Note = session.Note.Length == 0 ? warning : warning + "; " + session.Note;
        string opNote = I18nCore.Tr("游戏版本在本次会话中变过：回滚写回的是旧版本的数据。");
        foreach (WorldOperation op in session.Operations)
        {
            op.DefaultSelected = false;
            // 玩家数据是整文件回滚，文件里带着自己的 DataVersion，游戏进存档时会自己升级；方块 / 实体是写进新版本区块的
            if (op.Category == BlockCategory.PlayerData) continue;
            OperationTags.Add(op, OperationTags.VersionMismatch);
            OperationTags.AddNote(op, opNote);
        }
    }

    /// <summary>把跳过的区域 / 区块、版本格式变化、旧版实体布局等写进会话（Warnings + DiffIncomplete + Note），界面与 AI 都能看到。</summary>
    public static void AddDiagnostics(SessionRecord session, DiffResult diff, EntityDiffResult? entityDiff, PlayerDataDiffResult? playerDiff,
        Action<string>? log)
    {
        List<string> warnings = new List<string>();
        int skippedRegions = diff.SkippedRegions + (entityDiff?.SkippedRegions ?? 0);
        List<string> chunkIds = diff.SkippedChunkIds.Concat(entityDiff?.SkippedChunkIds ?? new List<string>()).Distinct(StringComparer.Ordinal).ToList();
        if (skippedRegions > 0)
        {
            List<string> files = diff.SkippedRegionFiles.Concat(entityDiff?.SkippedRegionFiles ?? new List<string>()).ToList();
            warnings.Add(I18nCore.Tr("有 {n} 个区域文件读不出来，整片被跳过（{files}）：这些地方的改动没有列出，也无法回滚。")
                .Replace("{n}", skippedRegions.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{files}", string.Join(", ", files.Take(5)) + (files.Count > 5 ? " …" : "")));
        }
        int skippedChunks = diff.SkippedChunks + (entityDiff?.SkippedChunks ?? 0);
        if (skippedChunks > 0)
        {
            warnings.Add(I18nCore.Tr("有 {n} 个区块读不出来被跳过（{chunks}），可能是游戏崩溃时只写了一半：这些区块的改动没有列出，也无法回滚；其它区块照常比对。")
                .Replace("{n}", skippedChunks.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{chunks}", string.Join(", ", chunkIds.Take(5)) + (chunkIds.Count > 5 ? " …" : "")));
        }
        if (diff.FormatChangedChunks > 0)
        {
            warnings.Add(I18nCore.Tr("有 {n} 个区块在本次会话中从数字 ID 格式升级成了新格式，方块名无法逐格对比，已跳过。")
                .Replace("{n}", diff.FormatChangedChunks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        if (diff.ProtoChunks > 0)
        {
            // 通常是已探索区域边缘、会话前只生成了一半的区块：游戏这次把它生成完，整块按新区块处理。
            warnings.Add(I18nCore.Tr("有 {n} 个区块在会话开始前还没生成完（多在已探索区域的边缘），这次由游戏生成完，按新区块处理、没有逐格比对：如果你在这些区块里改过东西，这些改动没有列出，也无法回滚（{chunks}）。")
                .Replace("{n}", diff.ProtoChunks.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{chunks}", string.Join(", ", diff.ProtoChunkIds.Take(5)) + (diff.ProtoChunks + diff.HeadProtoChunks > 5 ? " …" : "")));
        }
        if (diff.HeadProtoChunks > 0)
        {
            warnings.Add(I18nCore.Tr("有 {n} 个区块会话前已生成完、现在却不是完整状态（可能被模组或工具重置过），没有比对：这些区块的改动没有列出，也无法回滚。")
                .Replace("{n}", diff.HeadProtoChunks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        if (entityDiff != null && entityDiff.LegacyChunkEntities)
        {
            warnings.Add(I18nCore.Tr("这个世界的版本（1.16 及更早）把实体存在区块里，时光机不比对、也不回滚实体；回滚方块不会改动区块里的实体。"));
        }
        if (playerDiff != null && playerDiff.Warnings.Count > 0)
        {
            warnings.Add(I18nCore.Tr("有 {n} 个玩家数据文件读不出来，没有参与比对。")
                .Replace("{n}", playerDiff.Warnings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        foreach (string w in diff.Warnings.Concat(entityDiff?.Warnings ?? new List<string>()).Concat(playerDiff?.Warnings ?? new List<string>()).Take(50))
            log?.Invoke("时光机: diff 警告 " + w); // i18n:ignore(日志)

        session.DiffIncomplete |= skippedRegions > 0 || skippedChunks > 0 || diff.FormatChangedChunks > 0 || diff.HeadProtoChunks > 0;
        foreach (string w in warnings)
        {
            if (!session.Warnings.Contains(w)) session.Warnings.Add(w);
        }
        if (warnings.Count > 0)
        {
            string joined = string.Join("; ", warnings);
            session.Note = session.Note.Length == 0 ? joined : session.Note + "; " + joined;
        }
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
        foreach (WorldOperation op in EntityClusterer.Cluster(entityDiff.Changes.Where(c => !c.Natural).ToList(), options, EntityClusterHints.From(entityDiff)))
        {
            op.Name = OperationNamer.Name(op, table);
            op.Id = "op-" + next++;
            op.Source = SourceKind.SnapshotDiff;
            op.Confidence = Confidence.Medium;
            ops.Add(op);
        }
        foreach (WorldOperation op in PlayerDataDiff.BuildOperations(playerDiff))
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
