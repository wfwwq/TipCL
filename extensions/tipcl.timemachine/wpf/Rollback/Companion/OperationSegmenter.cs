// 伴生模组日志 → 操作（路线 B §5）。
// 只对 player.* 切分：玩家 + 维度分组 → 停手 / 空间跳跃 / 主类别换代断开
// → 时间片内再跑一次空间连通与伙伴修复 → 小碎片按时间并入邻近操作。
// explosion / command / mob / rollback 各自成操作；natural 只计数。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback.Companion;

/// <summary>切分阈值（路线 B §5.1 / §5.4，全部可调）。</summary>
public sealed class SegmenterOptions
{
    /// <summary>两次变化之间停手超过这个时间就开新操作。</summary>
    public int IdleBreakMs = 90_000;

    /// <summary>新变化离当前操作包围盒超过这个距离（格）就开新操作。</summary>
    public int JumpDistance = 24;

    /// <summary>主类别变了，且新类别已连续出现这么多方块，才真正断开。</summary>
    public int CategoryRunBlocks = 20;

    /// <summary>时间片内空间连通的邻距（格）。</summary>
    public int ClusterGap = 2;

    /// <summary>小于这个方块数的碎片按时间并入邻近操作。</summary>
    public int MergeMinBlocks = 8;

    /// <summary>碎片并入空间邻近操作的最大距离（格），与路线 A 一致。</summary>
    public int MergeRadius = 6;

    /// <summary>同一来源的连续事件（爆炸链 / 一次 fill）的最大间隔。</summary>
    public int EventGapMs = 10_000;

    /// <summary>时间片内不做类别再拆（类别已经在时间轴上切过）；int.MaxValue 表示只按空间连通拆。</summary>
    public int ClusterSplitMinBlocks = int.MaxValue;

    public bool PrefixTime = true;
    public bool PrefixPlayer = true;
}

public static class OperationSegmenter
{
    public static List<WorldOperation> Segment(JournalSession journal, BlockStateTable? table = null, SegmenterOptions? options = null)
    {
        if (journal == null) return new List<WorldOperation>();
        options ??= new SegmenterOptions();
        table ??= BlockStateTable.Shared;

        List<BlockChange> playerChanges = new List<BlockChange>();
        List<BlockChange> eventChanges = new List<BlockChange>();
        foreach (BlockChange c in journal.Changes)
        {
            if (c == null) continue;
            string cause = c.Cause ?? "";
            if (cause == "natural")
            {
                // natural 默认只计数（nat 记录），即使配置开了明细也不成操作。
                c.Natural = true;
                continue;
            }
            if (cause.StartsWith("player.", StringComparison.Ordinal)) playerChanges.Add(c);
            else eventChanges.Add(c);
        }

        List<WorldOperation> ops = new List<WorldOperation>();
        foreach (IGrouping<string, BlockChange> group in playerChanges.GroupBy(GroupKey).OrderBy(g => FirstSeq(g)))
        {
            string[] key = group.Key.Split('\u0001');
            string actor = key.Length > 0 ? key[0] : "";
            string dimension = key.Length > 1 ? key[1] : Dimensions.Overworld;

            List<WorldOperation> groupOps = new List<WorldOperation>();
            foreach (List<BlockChange> slice in SegmentPlayerGroup(group.ToList(), table, options))
            {
                groupOps.AddRange(ClusterSlice(slice, table, options));
            }
            groupOps = MergeFragmentsByTime(groupOps, options.MergeMinBlocks);
            foreach (WorldOperation op in groupOps)
            {
                FillPlayerOperation(op, actor, dimension, journal, table, options, playerCount: journal.Players.Count);
                ops.Add(op);
            }
        }

        foreach (List<BlockChange> group in GroupEvents(eventChanges, options))
        {
            ops.Add(BuildEventOperation(group, journal, table));
        }

        ops.Sort((a, b) => (a.StartMs ?? long.MaxValue).CompareTo(b.StartMs ?? long.MaxValue));
        for (int i = 0; i < ops.Count; i++) ops[i].Id = journal.Id + "#" + (i + 1);
        return ops;
    }

    private static string GroupKey(BlockChange c)
        => (c.Actor ?? "") + "\u0001" + (c.Dimension ?? Dimensions.Overworld);

    private static long FirstSeq(IEnumerable<BlockChange> changes)
    {
        long best = long.MaxValue;
        foreach (BlockChange c in changes)
        {
            long seq = c.Seq ?? long.MaxValue;
            if (seq < best) best = seq;
        }
        return best;
    }

    private static List<BlockChange> SortBySeq(IEnumerable<BlockChange> changes)
    {
        List<BlockChange> list = changes.ToList();
        list.Sort((a, b) =>
        {
            int bySeq = (a.Seq ?? long.MaxValue).CompareTo(b.Seq ?? long.MaxValue);
            if (bySeq != 0) return bySeq;
            return (a.TimeMs ?? 0).CompareTo(b.TimeMs ?? 0);
        });
        return list;
    }

    // —— 玩家流：时间 + 空间 + 类别 ——

    private static List<List<BlockChange>> SegmentPlayerGroup(List<BlockChange> changes, BlockStateTable table, SegmenterOptions options)
    {
        List<BlockChange> ordered = SortBySeq(changes);
        List<List<BlockChange>> slices = new List<List<BlockChange>>();
        List<BlockChange> slice = new List<BlockChange>();
        Dictionary<BlockCategory, int> counts = new Dictionary<BlockCategory, int>();
        List<BlockChange> run = new List<BlockChange>();
        BlockCategory runCategory = BlockCategory.Other;
        int minX = 0, minY = 0, minZ = 0, maxX = 0, maxY = 0, maxZ = 0;
        long previousMs = 0;

        void UpdateBox(BlockChange c)
        {
            if (slice.Count == 1)
            {
                minX = maxX = c.X;
                minY = maxY = c.Y;
                minZ = maxZ = c.Z;
                return;
            }
            if (c.X < minX) minX = c.X;
            if (c.X > maxX) maxX = c.X;
            if (c.Y < minY) minY = c.Y;
            if (c.Y > maxY) maxY = c.Y;
            if (c.Z < minZ) minZ = c.Z;
            if (c.Z > maxZ) maxZ = c.Z;
        }

        void RecomputeBox()
        {
            if (slice.Count == 0) return;
            minX = minY = minZ = int.MaxValue;
            maxX = maxY = maxZ = int.MinValue;
            foreach (BlockChange c in slice)
            {
                if (c.X < minX) minX = c.X;
                if (c.X > maxX) maxX = c.X;
                if (c.Y < minY) minY = c.Y;
                if (c.Y > maxY) maxY = c.Y;
                if (c.Z < minZ) minZ = c.Z;
                if (c.Z > maxZ) maxZ = c.Z;
            }
        }

        void Commit(BlockChange c, BlockCategory category)
        {
            slice.Add(c);
            counts[category] = counts.TryGetValue(category, out int n) ? n + 1 : 1;
            UpdateBox(c);
        }

        void FlushRun()
        {
            foreach (BlockChange r in run) Commit(r, Classify(r, table));
            run.Clear();
        }

        void Start(BlockChange c, BlockCategory category)
        {
            slice = new List<BlockChange>();
            counts.Clear();
            run.Clear();
            Commit(c, category);
        }

        void Close()
        {
            FlushRun();
            if (slice.Count > 0) slices.Add(new List<BlockChange>(slice));
            slice = new List<BlockChange>();
            counts.Clear();
            run.Clear();
        }

        BlockCategory Dominant()
        {
            BlockCategory best = BlockCategory.Other;
            int bestCount = -1;
            int bestRank = int.MaxValue;
            foreach (KeyValuePair<BlockCategory, int> kv in counts)
            {
                int rank = Rank(kv.Key);
                if (kv.Value > bestCount || (kv.Value == bestCount && rank < bestRank))
                {
                    best = kv.Key;
                    bestCount = kv.Value;
                    bestRank = rank;
                }
            }
            return best;
        }

        bool OutOfBox(BlockChange c)
        {
            if (slice.Count == 0) return false;
            int dx = Math.Max(0, Math.Max(minX - c.X, c.X - maxX));
            int dy = Math.Max(0, Math.Max(minY - c.Y, c.Y - maxY));
            int dz = Math.Max(0, Math.Max(minZ - c.Z, c.Z - maxZ));
            return Math.Max(dx, Math.Max(dy, dz)) > options.JumpDistance;
        }

        foreach (BlockChange c in ordered)
        {
            BlockCategory category = Classify(c, table);
            long ts = c.TimeMs ?? previousMs;
            if (slice.Count == 0)
            {
                Start(c, category);
                previousMs = ts;
                continue;
            }

            bool idle = options.IdleBreakMs > 0 && ts - previousMs > options.IdleBreakMs;
            bool jump = OutOfBox(c);
            if (idle || jump)
            {
                Close();
                Start(c, category);
                previousMs = ts;
                continue;
            }

            BlockCategory dominant = Dominant();
            if (category == dominant)
            {
                FlushRun();
                Commit(c, category);
            }
            else
            {
                if (run.Count > 0 && runCategory != category)
                {
                    FlushRun();
                }
                runCategory = category;
                run.Add(c);
                if (options.CategoryRunBlocks > 0 && run.Count >= options.CategoryRunBlocks)
                {
                    // 新类别已经连续出现 N 个方块：从这一串开始算下一件事。
                    List<BlockChange> next = new List<BlockChange>(run);
                    run.Clear();
                    if (slice.Count > 0) slices.Add(new List<BlockChange>(slice));
                    slice = next;
                    counts.Clear();
                    counts[category] = next.Count;
                    RecomputeBox();
                }
            }
            previousMs = ts;
        }
        Close();
        return slices;
    }

    private static BlockCategory Classify(BlockChange c, BlockStateTable table)
        => BlockCategories.Classify(table, OperationStats.Representative(c, table.Air));

    private static int Rank(BlockCategory category)
    {
        switch (category)
        {
            case BlockCategory.Building: return 0;
            case BlockCategory.Farming: return 1;
            case BlockCategory.Redstone: return 2;
            case BlockCategory.Terrain: return 3;
            case BlockCategory.Decor: return 4;
            default: return 5;
        }
    }

    private static List<WorldOperation> ClusterSlice(List<BlockChange> slice, BlockStateTable table, SegmenterOptions options)
    {
        RollbackOptions cluster = new RollbackOptions
        {
            ClusterGap = options.ClusterGap,
            SplitMinBlocks = options.ClusterSplitMinBlocks,
            SplitMinRatio = 1.0,
            MergeMinBlocks = options.MergeMinBlocks,
            MergeRadius = options.MergeRadius,
        };
        return ChangeClusterer.Cluster(slice, table, cluster);
    }

    /// <summary>小于阈值的碎片按时间并入最近的操作（同玩家、同维度）。</summary>
    private static List<WorldOperation> MergeFragmentsByTime(List<WorldOperation> ops, int minBlocks)
    {
        if (ops.Count <= 1 || minBlocks <= 0) return ops;
        List<WorldOperation> list = ops.OrderBy(o => o.StartMs ?? 0).ToList();
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].BlockCount >= minBlocks) continue;
                int best = -1;
                long bestDelta = long.MaxValue;
                for (int j = 0; j < list.Count; j++)
                {
                    if (j == i) continue;
                    long delta = Math.Abs((list[i].StartMs ?? 0) - (list[j].StartMs ?? 0));
                    if (delta < bestDelta)
                    {
                        bestDelta = delta;
                        best = j;
                    }
                }
                if (best < 0) break;
                list[best].Changes.AddRange(list[i].Changes);
                list.RemoveAt(i);
                changed = true;
                break;
            }
        }
        return list;
    }

    private static void FillPlayerOperation(WorldOperation op, string actor, string dimension,
        JournalSession journal, BlockStateTable table, SegmenterOptions options, int playerCount)
    {
        op.SessionId = journal.Id;
        op.Source = SourceKind.CompanionLog;
        op.Confidence = Confidence.High;
        op.Dimension = dimension;
        op.Changes.Sort((a, b) => (a.Seq ?? long.MaxValue).CompareTo(b.Seq ?? long.MaxValue));
        op.StartMs = MinTime(op.Changes);
        op.EndMs = MaxTime(op.Changes);
        op.PlayerName = actor.Length == 0 ? null : actor;
        op.PlayerUuid = actor.Length == 0 ? null : NullIfEmpty(journal.PlayerUuid(actor));
        if (op.Name == I18nCore.Tr("零散改动")) op.Name = "";
        OperationStats.Apply(op, table);
        op.Kind = KindFor(op.Category);
        op.Name = string.IsNullOrEmpty(op.Name) ? OperationNamer.Name(op, table) : op.Name;
        op.Name = Decorate(op, options, playerCount);
    }

    private static WorldOperation BuildEventOperation(List<BlockChange> changes, JournalSession journal, BlockStateTable table)
    {
        changes.Sort((a, b) => (a.Seq ?? long.MaxValue).CompareTo(b.Seq ?? long.MaxValue));
        string cause = changes[0].Cause ?? "";
        string dimension = changes[0].Dimension ?? Dimensions.Overworld;
        WorldOperation op = new WorldOperation
        {
            SessionId = journal.Id,
            Source = SourceKind.CompanionLog,
            Confidence = Confidence.High,
            Dimension = dimension,
            Kind = KindForCause(cause),
            StartMs = MinTime(changes),
            EndMs = MaxTime(changes),
            PlayerName = NullIfEmpty(changes[0].Actor ?? ""),
        };
        op.PlayerUuid = op.PlayerName == null ? null : NullIfEmpty(journal.PlayerUuid(op.PlayerName));
        op.Changes = changes;
        OperationStats.Apply(op, table);
        op.Name = EventName(cause, changes.Count);
        return op;
    }

    private static List<List<BlockChange>> GroupEvents(List<BlockChange> changes, SegmenterOptions options)
    {
        List<List<BlockChange>> groups = new List<List<BlockChange>>();
        List<BlockChange>? current = null;
        string currentKey = "";
        long lastMs = 0;
        foreach (BlockChange c in SortBySeq(changes))
        {
            string key = (c.Cause ?? "") + "\u0001" + (c.Dimension ?? Dimensions.Overworld);
            long ts = c.TimeMs ?? 0;
            bool split = current == null
                || !string.Equals(key, currentKey, StringComparison.Ordinal)
                || (options.EventGapMs > 0 && ts - lastMs > options.EventGapMs);
            if (split)
            {
                current = new List<BlockChange>();
                groups.Add(current);
                currentKey = key;
            }
            current!.Add(c);
            lastMs = ts;
        }
        return groups;
    }

    // —— 命名与分类 ——

    private static string Decorate(WorldOperation op, SegmenterOptions options, int playerCount)
    {
        string name = op.Name;
        if (options.PrefixTime && op.StartMs.HasValue)
        {
            string time = DateTimeOffset.FromUnixTimeMilliseconds(op.StartMs.Value).ToLocalTime()
                .ToString("HH:mm", CultureInfo.InvariantCulture);
            name = time + " " + name;
        }
        if (options.PrefixPlayer && playerCount > 1 && !string.IsNullOrEmpty(op.PlayerName))
        {
            name = op.PlayerName + " · " + name;
        }
        return name;
    }

    private static OperationKind KindFor(BlockCategory category)
    {
        switch (category)
        {
            case BlockCategory.Building: return OperationKind.Build;
            case BlockCategory.Farming: return OperationKind.Farm;
            case BlockCategory.Redstone: return OperationKind.Redstone;
            case BlockCategory.Terrain: return OperationKind.Dig;
            case BlockCategory.Decor: return OperationKind.Mixed;
            default: return OperationKind.Mixed;
        }
    }

    private static OperationKind KindForCause(string cause)
    {
        if (cause.StartsWith("explosion", StringComparison.Ordinal)) return OperationKind.Explosion;
        if (cause.StartsWith("command", StringComparison.Ordinal)) return OperationKind.Command;
        if (cause == "rollback") return OperationKind.Rollback;
        return OperationKind.Mixed;
    }

    private static string EventName(string cause, int count)
    {
        string number = count.ToString("N0", CultureInfo.InvariantCulture);
        string name;
        if (cause == "command" || cause.StartsWith("command.", StringComparison.Ordinal)) name = I18nCore.Tr("命令改动");
        else if (cause == "mob" || cause.StartsWith("mob.", StringComparison.Ordinal)) name = I18nCore.Tr("生物改动");
        else if (cause == "rollback") name = I18nCore.Tr("回滚");
        else if (cause == "explosion" || cause.StartsWith("explosion.", StringComparison.Ordinal))
        {
            string detail = cause.Length > "explosion".Length ? cause.Substring("explosion.".Length) : "";
            if (detail.IndexOf("creeper", StringComparison.OrdinalIgnoreCase) >= 0) name = I18nCore.Tr("苦力怕爆炸");
            else if (detail.IndexOf("tnt", StringComparison.OrdinalIgnoreCase) >= 0) name = I18nCore.Tr("TNT 爆炸");
            else if (detail.IndexOf("bed", StringComparison.OrdinalIgnoreCase) >= 0) name = I18nCore.Tr("床爆炸");
            else name = I18nCore.Tr("爆炸");
        }
        else name = cause.Length == 0 ? I18nCore.Tr("其他改动") : cause;
        return I18nCore.Tr("{name} · {n} 块").Replace("{name}", name).Replace("{n}", number);
    }

    private static long? MinTime(IReadOnlyList<BlockChange> changes)
    {
        long? best = null;
        foreach (BlockChange c in changes)
        {
            if (!c.TimeMs.HasValue) continue;
            if (!best.HasValue || c.TimeMs.Value < best.Value) best = c.TimeMs;
        }
        return best;
    }

    private static long? MaxTime(IReadOnlyList<BlockChange> changes)
    {
        long? best = null;
        foreach (BlockChange c in changes)
        {
            if (!c.TimeMs.HasValue) continue;
            if (!best.HasValue || c.TimeMs.Value > best.Value) best = c.TimeMs;
        }
        return best;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;
}
