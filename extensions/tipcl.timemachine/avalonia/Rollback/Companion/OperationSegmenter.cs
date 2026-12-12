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

        // 玩家操作先切好，填名字放到最后：方块实体记录可能还要挪到改了这格方块的操作里（见 AttachBlockEntityEdits）。
        List<(WorldOperation Op, string Actor, string Uuid, string Dimension)> playerOps = new List<(WorldOperation, string, string, string)>();
        // 按玩家 UUID 分组（离线服可能有同名不同 UUID 的玩家；改名后仍是同一人），没有 UUID 的旧日志按名字。
        foreach (IGrouping<string, BlockChange> group in playerChanges.GroupBy(c => GroupKey(c, journal)).OrderBy(g => FirstSeq(g)))
        {
            string[] key = group.Key.Split('\u0001');
            string dimension = key.Length > 2 ? key[2] : Dimensions.Overworld;
            List<BlockChange> members = SortBySeq(group);
            string uuid = key.Length > 0 && key[0].StartsWith("u:", StringComparison.Ordinal) ? key[0].Substring(2) : "";
            // 显示名取这个人最后一次出现时的名字。
            string actor = members.Count > 0 ? members[members.Count - 1].Actor ?? "" : "";

            List<WorldOperation> groupOps = new List<WorldOperation>();
            foreach (List<BlockChange> slice in SegmentPlayerGroup(members, table, options))
            {
                groupOps.AddRange(ClusterSlice(slice, table, options));
            }
            groupOps = MergeFragmentsByTime(groupOps, options.MergeMinBlocks);
            foreach (WorldOperation op in groupOps) playerOps.Add((op, actor, uuid, dimension));
        }

        List<WorldOperation> eventOps = new List<WorldOperation>();
        foreach (List<BlockChange> group in GroupEvents(eventChanges, options))
        {
            eventOps.Add(BuildEventOperation(group, journal, table));
        }

        // 同一格的方块与方块实体记录落在同一个操作里（会话里新放的箱子之后放东西的记录跟着放置它的操作走）。
        HashSet<WorldOperation> touched = AttachBlockEntityEdits(playerOps.Select(p => p.Op).Concat(eventOps).ToList());

        List<WorldOperation> ops = new List<WorldOperation>();
        int playerCount = DistinctPlayers(journal);
        foreach ((WorldOperation op, string actor, string uuid, string dimension) in playerOps)
        {
            if (op.Changes.Count == 0) continue;
            FillPlayerOperation(op, actor, uuid, dimension, journal, table, options, playerCount);
            ops.Add(op);
        }
        foreach (WorldOperation op in eventOps)
        {
            if (op.Changes.Count == 0) continue;
            if (touched.Contains(op)) RefreshEventOperation(op, table);
            ops.Add(op);
        }

        ops.Sort((a, b) => (a.StartMs ?? long.MaxValue).CompareTo(b.StartMs ?? long.MaxValue));
        for (int i = 0; i < ops.Count; i++) ops[i].Id = journal.Id + "#" + (i + 1);
        return ops;
    }

    private static string GroupKey(BlockChange c, JournalSession journal)
    {
        string uuid = journal.ActorUuidOf(c);
        string who = uuid.Length > 0 ? "u:" + uuid : "n:" + (c.Actor ?? "");
        return who + "\u0001\u0001" + (c.Dimension ?? Dimensions.Overworld);
    }

    private static int DistinctPlayers(JournalSession journal)
    {
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JournalPlayer p in journal.Players) seen.Add(p.Uuid.Length > 0 ? p.Uuid : p.Name);
        return seen.Count;
    }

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

    /// <summary>
    /// 小于阈值的碎片按时间并入最近的操作（同玩家、同维度）。
    /// 列表按开始时间排序后，时间上最近的一定是前一个或后一个；从前往后扫一遍即可
    /// （以前每并一次都从头扫、内层再扫全表，最坏 O(n³)）。语义与旧实现一致：总是先处理最靠前的碎片，
    /// 距离相同时并入前一个。
    /// 「容器内容」操作（ClusterSlice 专门拆出来、默认不勾选）既不当碎片并出去，也不当并入目标：
    /// 否则容器记录又回到了建造操作里（回滚房子顺带回滚箱子），或者小建造被并进默认不勾选的容器操作。
    /// </summary>
    private static List<WorldOperation> MergeFragmentsByTime(List<WorldOperation> ops, int minBlocks)
    {
        if (ops.Count <= 1 || minBlocks <= 0) return ops;
        List<WorldOperation> containers = ops.Where(o => OperationTags.Has(o, OperationTags.Container)).ToList();
        List<WorldOperation> list = ops.Where(o => !OperationTags.Has(o, OperationTags.Container)).OrderBy(o => o.StartMs ?? 0).ToList();
        int i = 0;
        while (i < list.Count && list.Count > 1)
        {
            if (list[i].BlockCount >= minBlocks)
            {
                i++;
                continue;
            }
            long start = list[i].StartMs ?? 0;
            int best;
            if (i == 0) best = 1;
            else if (i == list.Count - 1) best = i - 1;
            else
            {
                long before = Math.Abs(start - (list[i - 1].StartMs ?? 0));
                long after = Math.Abs(start - (list[i + 1].StartMs ?? 0));
                best = after < before ? i + 1 : i - 1;
            }
            list[best].Changes.AddRange(list[i].Changes);
            list.RemoveAt(i);
            // 并入前一个：前面的都已达标（并入只会让块数变多），从当前位置继续；
            // 并入后一个：它挪到了 i，下一轮继续检查它。
        }
        list.AddRange(containers);
        return list;
    }

    /// <summary>
    /// 同一格的方块记录与方块实体记录必须落在同一个操作里：
    /// 会话里放下 / 拆掉 / 换掉方块（箱子、熔炉、告示牌……）的格子，它的「只改方块实体」记录（往箱子里放东西、改告示牌字）
    /// 并到改了这格方块状态的那个操作里（取之前最近的一次；都在之后就取第一次），不单独成容器操作、也不散到别的时间片的操作里。
    /// 按位置净变化看，这些格子在会话前根本没有这个容器——回滚房子时箱子连同里面的东西一起撤掉才对；
    /// 拆开的话只回滚房子会撞上「箱子内容和记录对不上」的冲突，规划合并净变化时也看不到另一半。
    /// 于是容器操作只剩「方块状态本会话没变、只有内容变」的格子。返回改动过的操作。
    /// </summary>
    private static HashSet<WorldOperation> AttachBlockEntityEdits(List<WorldOperation> ops)
    {
        HashSet<WorldOperation> touched = new HashSet<WorldOperation>();

        // 每格的「改了方块状态」的记录（按 q 升序）与所在操作。容器操作里只有联动属性变化（木桶开合等），不算。
        Dictionary<(string, int, int, int), List<(long Seq, WorldOperation Op)>> stateChanges = new Dictionary<(string, int, int, int), List<(long, WorldOperation)>>();
        foreach (WorldOperation op in ops)
        {
            if (OperationTags.Has(op, OperationTags.Container)) continue;
            foreach (BlockChange c in op.Changes)
            {
                if (c.Before == c.After) continue;
                (string, int, int, int) key = (c.Dimension ?? Dimensions.Overworld, c.X, c.Y, c.Z);
                if (!stateChanges.TryGetValue(key, out List<(long, WorldOperation)>? list)) stateChanges[key] = list = new List<(long, WorldOperation)>();
                list.Add((c.Seq ?? long.MinValue, op));
            }
        }
        if (stateChanges.Count == 0) return touched;
        foreach (List<(long Seq, WorldOperation Op)> list in stateChanges.Values) list.Sort((a, b) => a.Seq.CompareTo(b.Seq));

        foreach (WorldOperation source in ops)
        {
            bool isContainer = OperationTags.Has(source, OperationTags.Container);
            List<BlockChange> keep = new List<BlockChange>(source.Changes.Count);
            foreach (BlockChange c in source.Changes)
            {
                // 只挪「只改方块实体」的记录；容器操作里的联动属性变化（Before != After）也一起挪。
                bool beOnly = c.HasBeInfo && (c.Before == c.After || isContainer);
                WorldOperation? owner = null;
                if (beOnly && stateChanges.TryGetValue((c.Dimension ?? Dimensions.Overworld, c.X, c.Y, c.Z), out List<(long Seq, WorldOperation Op)>? list))
                {
                    long seq = c.Seq ?? long.MaxValue;
                    owner = list[0].Op;
                    foreach ((long Seq, WorldOperation Op) p in list)
                    {
                        if (p.Seq < seq) owner = p.Op;
                        else break;
                    }
                }
                if (owner == null || ReferenceEquals(owner, source))
                {
                    keep.Add(c);
                    continue;
                }
                owner.Changes.Add(c);
                touched.Add(owner);
                touched.Add(source);
            }
            source.Changes = keep;
        }
        foreach (WorldOperation op in touched)
            op.Changes.Sort((a, b) => (a.Seq ?? long.MaxValue).CompareTo(b.Seq ?? long.MaxValue));
        return touched;
    }

    private static void FillPlayerOperation(WorldOperation op, string actor, string uuid, string dimension,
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
        op.PlayerUuid = uuid.Length > 0 ? uuid : actor.Length == 0 ? null : NullIfEmpty(journal.PlayerUuid(actor));
        // 零散桶靠标签认（以前比较显示名，英文界面下对不上，零散桶的名字原样留着）。
        if (OperationTags.Has(op, OperationTags.Scatter)) op.Name = "";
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
        if (IsFunctionCause(cause))
        {
            // #tick / #load 函数每刻都在跑（地图机制、计分板小游戏……）：回滚它们多半不是玩家想要的。
            op.DefaultSelected = false;
            OperationTags.Add(op, OperationTags.Function);
            OperationTags.AddNote(op, I18nCore.Tr("这些改动是数据包函数（#tick / #load 或 /function）写的，通常是地图或数据包自己的机制在运行，所以默认不勾选。"));
        }
        return op;
    }

    /// <summary>模组给数据包函数写的来源（command.function）。</summary>
    public const string FunctionCause = "command.function";

    private static bool IsFunctionCause(string cause)
        => cause == FunctionCause || cause.StartsWith(FunctionCause + ".", StringComparison.Ordinal);

    /// <summary>事件操作里并进了容器记录：重算统计、时间与名字（名字里有块数）。</summary>
    private static void RefreshEventOperation(WorldOperation op, BlockStateTable table)
    {
        op.StartMs = MinTime(op.Changes);
        op.EndMs = MaxTime(op.Changes);
        OperationStats.Apply(op, table);
        op.Name = EventName(op.Changes[0].Cause ?? "", op.Changes.Count);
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
        if (IsFunctionCause(cause)) name = I18nCore.Tr("数据包函数改动");
        else if (cause == "command" || cause.StartsWith("command.", StringComparison.Ordinal)) name = I18nCore.Tr("命令改动");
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
