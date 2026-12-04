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
                bool beEqual = (!snap.BeChanged && !logCell.HasBe)
                    || (BlockChange.ByteEq(logCell.BeBefore, snap.BeBefore) && BlockChange.ByteEq(logCell.BeAfter, snap.BeAfter));
                if (stateEqual && beEqual)
                {
                    result.Matched++;
                    continue;
                }
                // 只在「值不同」时修正；Before 不同说明更早的记录也对不上，按快照 After 兜底。
                logCell.Last.After = snap.After;
                if (snap.BeChanged || logCell.HasBe) logCell.Last.BeAfter = snap.BeAfter;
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
                if (NoiseFilter.IsNatural(snap!, table))
                {
                    snap!.Natural = true;
                    result.NaturalOnly++;
                    if (!session.NaturalChanges.Contains(snap)) session.NaturalChanges.Add(snap);
                    continue;
                }
                result.OnlySnapshot++;
                unrecorded.Add(snap!);
                continue;
            }

            // 只在日志里
            bool netChange = logCell!.Before != logCell.After || !BlockChange.ByteEq(logCell.BeBefore, logCell.BeAfter);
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
                StartMs = session.StartedAt > 0 ? session.StartedAt * 1000 : null,
                EndMs = session.EndedAt > 0 ? session.EndedAt * 1000 : null,
                Changes = unrecorded,
            };
            OperationStats.Apply(op, table);
            result.Unrecorded.Add(op);
        }
        return result;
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
                cell = new LogCell { Before = c.Before, BeBefore = c.BeBefore };
                map[key] = cell;
            }
            cell.After = c.After;
            if (c.BeBefore != null || c.BeAfter != null)
            {
                cell.HasBe = true;
                cell.BeAfter = c.BeAfter;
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
        public BlockChange Last = null!;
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

        public override int GetHashCode() => Hash.Combine(Dimension, X, Y, Z);
    }
}
