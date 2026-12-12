// 对账（混合方案 §6）：日志说「变了这些」，快照说「实际变了这些」，逐格比。
// 作用：发现模组漏记的写入路径、把日志里过时的 After 修正成存档里的真实值。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public sealed class ReconcileDiagnostic
{
    public string Code = "";
    public string Dimension = "";
    public int X;
    public int Y;
    public int Z;
    public long? Seq;
    public string Message = "";
}

public sealed class ReconcileResult
{
    /// <summary>按快照修正了 After 的格子数（§6.1 第 5 行）。</summary>
    public int FixedCount;

    /// <summary>只在快照里、又不是自然变化 → 一个「未记录的变化」操作（Low）。</summary>
    public List<WorldOperation> Unrecorded = new List<WorldOperation>();

    public List<ReconcileDiagnostic> Diagnostics = new List<ReconcileDiagnostic>();

    public int Matched;
    public int OnlySnapshot;
    public int OnlyLogIgnored;
    public int NaturalOnly;

    public DiffResult? SnapshotDiff;

    public bool Ok => Diagnostics.Count == 0;

    public int TotalCompared => Matched + OnlySnapshot + OnlyLogIgnored + FixedCount + NaturalOnly;
}

public static class Reconciler
{
    /// <summary>从 Base / Head 快照做一次路线 A 的 diff，再与日志对账。</summary>
    public static ReconcileResult Reconcile(SessionRecord session, SnapshotStore store, SnapshotManifest baseManifest,
        string headWorldDir, BlockStateTable table, RollbackOptions? options = null, Action<string>? log = null)
    {
        DiffResult diff = WorldDiff.Diff(baseManifest, store, headWorldDir, table, log);
        ReconcileResult result = Compare(session, diff.Changes, table, options);
        result.SnapshotDiff = diff;
        log?.Invoke($"对账: {result.Matched} 格一致，修正 {result.FixedCount} 格，"
            + $"{result.OnlySnapshot} 格只在快照（自然 {result.NaturalOnly}），{result.OnlyLogIgnored} 格来回改，"
            + $"{result.Diagnostics.Count} 条诊断");
        ApplyToSession(session, result, log);
        return result;
    }

    /// <summary>纯比对：<paramref name="snapshotChanges"/> 是 D_snap，日志重放得到 D_log。</summary>
    public static ReconcileResult Compare(SessionRecord session, IReadOnlyList<BlockChange> snapshotChanges,
        BlockStateTable table, RollbackOptions? options = null)
    {
        ReconcileResult result = new ReconcileResult();
        if (session == null) return result;
        table ??= BlockStateTable.Shared;

        Dictionary<CellKey, LogCell> logCells = BuildLogCells(session);
        Dictionary<CellKey, BlockChange> snapCells = new Dictionary<CellKey, BlockChange>();
        foreach (BlockChange c in snapshotChanges ?? Array.Empty<BlockChange>())
        {
            if (c == null) continue;
            CellKey key = new CellKey(c.Dimension ?? Dimensions.Overworld, c.X, c.Y, c.Z);
            snapCells[key] = c;
        }

        HashSet<CellKey> keys = new HashSet<CellKey>(logCells.Keys);
        foreach (CellKey key in snapCells.Keys) keys.Add(key);

        List<BlockChange> unrecorded = new List<BlockChange>();
        foreach (CellKey key in keys)
        {
            bool inLog = logCells.TryGetValue(key, out LogCell? logCell);
            bool inSnap = snapCells.TryGetValue(key, out BlockChange? snap);
            if (inLog && inSnap)
            {
                bool stateEqual = logCell!.Before == snap!.Before && logCell.After == snap.After;
                bool beEqual;
                if (snap.BeChanged)
                {
                    // 快照说 BE 变了：两端字节格式不同（模组 saveWithFullMetadata vs 区块里的原样 compound），按语义比。
                    beEqual = BlockEntityNbt.SemanticEquals(logCell.BeBefore, snap.BeBefore)
                        && BlockEntityNbt.SemanticEquals(logCell.BeAfter, snap.BeAfter);
                }
                else
                {
                    // 快照说 BE 没变（WorldDiff 此时不带 BE 字节）：日志里要么没有 BE，要么来回改过、净变化为零。
                    beEqual = !logCell.HasBe || BlockEntityNbt.SemanticEquals(logCell.BeBefore, logCell.BeAfter);
                }
                if (stateEqual && beEqual)
                {
                    // 语义一致：两端换成快照的字节（与区块里的格式一致），规划时与 Head 的字节比较才对得上。
                    // 改的是第一条 / 最后一条带 BE 信息的记录（blk 记录不带 BE，写到它上面会被当成另一种净变化）。
                    if (snap.BeChanged && logCell.BeFirst != null && logCell.BeLast != null)
                    {
                        logCell.BeFirst.BeBefore = snap.BeBefore;
                        logCell.BeFirst.BeRecorded = true;
                        logCell.BeLast.BeAfter = snap.BeAfter;
                        logCell.BeLast.BeRecorded = true;
                    }
                    result.Matched++;
                    continue;
                }
                // 只在「值不同」时修正；Before 不同说明更早的记录也对不上，按快照 After 兜底。
                logCell.Last.After = snap.After;
                if (snap.BeChanged)
                {
                    if (logCell.BeLast != null)
                    {
                        logCell.BeLast.BeAfter = snap.BeAfter;
                        logCell.BeLast.BeRecorded = true;
                    }
                    else
                    {
                        // 日志里这格没有任何 BE 信息：两端都按快照补上（只补 After 会让 Before 被当成「没有方块实体」）。
                        logCell.First.BeBefore = snap.BeBefore;
                        logCell.First.BeRecorded = true;
                        logCell.Last.BeAfter = snap.BeAfter;
                        logCell.Last.BeRecorded = true;
                    }
                }
                else if (logCell.BeLast != null)
                {
                    // 快照：BE 净不变（可能是「两端都没有」，改成 null 时也要标明记录过）
                    logCell.BeLast.BeAfter = logCell.BeBefore;
                    logCell.BeLast.BeRecorded = true;
                }
                logCell.After = snap.After;
                result.FixedCount++;
                result.Diagnostics.Add(new ReconcileDiagnostic
                {
                    Code = "corrected",
                    Dimension = key.Dimension,
                    X = key.X,
                    Y = key.Y,
                    Z = key.Z,
                    Seq = logCell.Last.Seq,
                    Message = "日志与快照不一致，已按快照修正 After",
                });
                continue;
            }

            if (inSnap)
            {
                // WorldDiff 已经标好的自然变化（版本升级改名、1.18 补的 y<0 地层）也算自然，不进「未记录」。
                if (snap!.Natural || NoiseFilter.IsNatural(snap, table))
                {
                    snap.Natural = true;
                    result.NaturalOnly++;
                    if (!session.NaturalChanges.Contains(snap)) session.NaturalChanges.Add(snap);
                    continue;
                }
                result.OnlySnapshot++;
                unrecorded.Add(snap!);
                continue;
            }

            // 只在日志里
            bool netChange = logCell!.Before != logCell.After || !BlockEntityNbt.SemanticEquals(logCell.BeBefore, logCell.BeAfter);
            if (!netChange)
            {
                // 放下又拆掉：最终没变，忽略。
                result.OnlyLogIgnored++;
                continue;
            }
            result.Diagnostics.Add(new ReconcileDiagnostic
            {
                Code = "log-only",
                Dimension = key.Dimension,
                X = key.X,
                Y = key.Y,
                Z = key.Z,
                Seq = logCell.Last.Seq,
                Message = "日志有变化但快照没看到（不该发生）；以快照为准，回滚仍按 Head 三方比对",
            });
        }

        if (unrecorded.Count > 0)
        {
            WorldOperation op = new WorldOperation
            {
                Id = session.Id + "#unrecorded",
                Name = I18nCore.Tr("未记录的变化 · {n} 块").Replace("{n}", unrecorded.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)),
                Kind = OperationKind.Mixed,
                Source = SourceKind.SnapshotDiff,
                Confidence = Confidence.Low,
                SessionId = session.Id,
                StartMs = session.StartedAt > 0 ? TimeUnits.ToMs(session.StartedAt) : null,
                EndMs = session.EndedAt > 0 ? TimeUnits.ToMs(session.EndedAt) : null,
                Changes = unrecorded,
                // 来源不明、没拆容器：只读展示，默认不勾选（回滚侧按 OperationTags.Unrecorded 拒绝）。
                DefaultSelected = false,
            };
            OperationTags.Add(op, OperationTags.Unrecorded);
            OperationTags.AddNote(op, I18nCore.Tr("这些改动只在存档快照里看到，伴生模组没有记录（来源不明，可能是别的模组或外部工具改的），只供查看，不能回档。"));
            OperationStats.Apply(op, table);
            result.Unrecorded.Add(op);
        }
        return result;
    }

    /// <summary>「未记录」至少这么多格才考虑「记录本身出了问题」（零星几格是别的模组直接写区块之类）。</summary>
    public const int GapMinUnrecorded = 16;

    /// <summary>
    /// 对账结果像不像「记录漏了一大块」：未记录的（非自然）格子不少，且不比日志对上的少多少（≥ 对上的一半）。
    /// 典型是来源注入点失效：玩家的改动都被当成 natural 只计数，日志看起来完整，建造却全在「未记录」里。
    /// </summary>
    public static bool LooksLikeRecordingGap(ReconcileResult result)
        => result != null && result.OnlySnapshot >= GapMinUnrecorded && result.OnlySnapshot * 2 >= result.Matched + result.FixedCount;

    /// <summary>
    /// 对账后的会话收尾（伴生来源）：区块升级 / 跳过区域等诊断同快照来源一样告诉用户；
    /// 日志自称完整但对账发现大量未记录改动时降级为不完整（不允许强制覆盖）。
    /// </summary>
    public static void ApplyToSession(SessionRecord session, ReconcileResult result, Action<string>? log = null)
    {
        if (session == null || result == null) return;
        if (result.SnapshotDiff != null)
        {
            List<WorldOperation> all = session.Operations.Concat(result.Unrecorded).ToList();
            SnapshotDiffSource.MarkUpgradedChunks(all, result.SnapshotDiff);
            SnapshotDiffSource.AddDiagnostics(session, result.SnapshotDiff, null, null, log);
        }
        if (LooksLikeRecordingGap(result) && session.Health != SessionHealth.Incomplete)
        {
            session.Health = SessionHealth.Incomplete;
            string note = I18nCore.Tr("对账发现 {n} 处改动日志里没有（日志对上的只有 {m} 处）：伴生模组可能没能记下这些改动，本次按不完整的记录处理，不允许强制覆盖。")
                .Replace("{n}", result.OnlySnapshot.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Replace("{m}", (result.Matched + result.FixedCount).ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (!session.Warnings.Contains(note)) session.Warnings.Add(note);
            session.Note = session.Note.Length == 0 ? note : session.Note + "; " + note;
            log?.Invoke("对账: 未记录 " + result.OnlySnapshot + " 格 / 对上 " + result.Matched + " 格，日志降级为不完整"); // i18n:ignore(日志)
        }
    }

    private static Dictionary<CellKey, LogCell> BuildLogCells(SessionRecord session)
    {
        Dictionary<CellKey, LogCell> map = new Dictionary<CellKey, LogCell>();
        List<BlockChange> changes = new List<BlockChange>();
        foreach (WorldOperation op in session.Operations)
        {
            foreach (BlockChange c in op.Changes)
            {
                if (c == null || c.Natural) continue;
                // 不跳过 before==after：§6.1 第 3 行要靠它判断「来回改过、最终没变」。
                changes.Add(c);
            }
        }
        changes.Sort((a, b) =>
        {
            int bySeq = (a.Seq ?? long.MaxValue).CompareTo(b.Seq ?? long.MaxValue);
            if (bySeq != 0) return bySeq;
            return (a.TimeMs ?? 0).CompareTo(b.TimeMs ?? 0);
        });

        foreach (BlockChange c in changes)
        {
            CellKey key = new CellKey(c.Dimension ?? Dimensions.Overworld, c.X, c.Y, c.Z);
            if (!map.TryGetValue(key, out LogCell? cell))
            {
                cell = new LogCell { Before = c.Before, First = c };
                map[key] = cell;
            }
            cell.After = c.After;
            // 只有带 BE 信息的记录（be 记录 / 显式记了「没有」）才知道 BE：blk 记录不带 BE，不能当成「BE 是空」。
            if (c.HasBeInfo)
            {
                if (!cell.HasBe)
                {
                    cell.BeBefore = c.BeBefore;
                    cell.BeFirst = c;
                }
                cell.HasBe = true;
                cell.BeAfter = c.BeAfter;
                cell.BeLast = c;
            }
            cell.Last = c;
        }
        return map;
    }

    private sealed class LogCell
    {
        public int Before;
        public int After;
        public byte[]? BeBefore;
        public byte[]? BeAfter;
        public bool HasBe;
        public BlockChange First = null!;
        public BlockChange Last = null!;
        /// <summary>第一条 / 最后一条带 BE 信息的记录（HasBe 为 false 时为 null）。</summary>
        public BlockChange? BeFirst;
        public BlockChange? BeLast;
    }

    private readonly struct CellKey : IEquatable<CellKey>
    {
        public readonly string Dimension;
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public CellKey(string dimension, int x, int y, int z)
        {
            Dimension = dimension ?? Dimensions.Overworld;
            X = x;
            Y = y;
            Z = z;
        }

        public bool Equals(CellKey other)
            => X == other.X && Y == other.Y && Z == other.Z
               && string.Equals(Dimension, other.Dimension, StringComparison.Ordinal);

        public override bool Equals(object? obj) => obj is CellKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Dimension, X, Y, Z);
    }
}
