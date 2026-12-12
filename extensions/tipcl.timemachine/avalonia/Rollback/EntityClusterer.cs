// 实体操作聚类：实体没有方块那种空间连通性，但同一片区域里被杀的怪通常是一件事。
// 按区块坐标做连通分量（相邻 gap 块内算一片），再按实体数上限切分、按操作数上限合并，
// 避免刷怪塔/牧场一次产生上千个操作。只有位置/运动变化的区块（Natural）不参与。
// EntityDiff 给出的 Links（同一只实体走过去又被修改，两个区块必须一起回滚）在连通、切分、合并时都不会被拆开。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>聚类提示：哪些区块变化必须在一起、哪些含宠物 / 命名生物。</summary>
public sealed class EntityClusterHints
{
    public List<KeyValuePair<EntityChange, EntityChange>> Links = new List<KeyValuePair<EntityChange, EntityChange>>();
    public Dictionary<EntityChange, int> PetCounts = new Dictionary<EntityChange, int>();

    public static EntityClusterHints From(EntityDiffResult diff)
        => diff == null ? new EntityClusterHints() : new EntityClusterHints { Links = diff.Links, PetCounts = diff.PetCounts };
}

public static class EntityClusterer
{
    /// <summary>区块间距上限：cluster_gap 配得很大时邻域扫描是 (2g+1)²，不加上限会卡死。</summary>
    public const int MaxChunkGap = 8;

    /// <summary>实体操作聚类入口；返回的操作 Id 由调用方统一编号。</summary>
    public static List<WorldOperation> Cluster(IReadOnlyList<EntityChange> changes, RollbackOptions? options = null)
        => Cluster(changes, options, null);

    public static List<WorldOperation> Cluster(IReadOnlyList<EntityChange> changes, RollbackOptions? options, EntityClusterHints? hints)
    {
        options ??= new RollbackOptions();
        hints ??= new EntityClusterHints();
        List<EntityChange> list = new List<EntityChange>();
        if (changes != null)
        {
            foreach (EntityChange c in changes)
            {
                if (c == null || c.Natural || !c.Changed) continue;
                list.Add(c);
            }
        }
        if (list.Count == 0) return new List<WorldOperation>();

        int gap = Math.Min(MaxChunkGap, Math.Max(1, options.ClusterGap));
        int maxPerOp = Math.Max(1, options.EntityMaxPerOp);
        int maxOps = Math.Max(1, options.EntityMaxOps);

        Dictionary<EntityChange, int> indexOf = new Dictionary<EntityChange, int>();
        for (int i = 0; i < list.Count; i++) indexOf[list[i]] = i;

        // 连通：同维度距离 ≤ gap，或被 Link 绑定（可以跨维度）
        UnionFind comp = new UnionFind(list.Count);
        UnionFind units = new UnionFind(list.Count);
        Dictionary<(string, int, int), int> pos = new Dictionary<(string, int, int), int>();
        for (int i = 0; i < list.Count; i++) pos[(DimOf(list[i]), list[i].ChunkX, list[i].ChunkZ)] = i;
        for (int i = 0; i < list.Count; i++)
        {
            EntityChange c = list[i];
            string dim = DimOf(c);
            for (int dx = -gap; dx <= gap; dx++)
            {
                for (int dz = -gap; dz <= gap; dz++)
                {
                    if (dx == 0 && dz == 0) continue;
                    if (pos.TryGetValue((dim, c.ChunkX + dx, c.ChunkZ + dz), out int j)) comp.Union(i, j);
                }
            }
        }
        foreach (KeyValuePair<EntityChange, EntityChange> link in hints.Links)
        {
            if (!indexOf.TryGetValue(link.Key, out int a) || !indexOf.TryGetValue(link.Value, out int b)) continue;
            comp.Union(a, b);
            units.Union(a, b);
        }

        // 分量按「维度 + 首个区块」排序，保证结果稳定
        Dictionary<int, List<int>> groups = new Dictionary<int, List<int>>();
        List<int> order = new List<int>();
        foreach (int i in Enumerable.Range(0, list.Count)
            .OrderBy(i => DimOf(list[i]), StringComparer.Ordinal).ThenBy(i => list[i].ChunkZ).ThenBy(i => list[i].ChunkX))
        {
            int root = comp.Find(i);
            if (!groups.TryGetValue(root, out List<int>? g))
            {
                g = new List<int>();
                groups[root] = g;
                order.Add(root);
            }
            g.Add(i);
        }

        List<WorldOperation> ops = new List<WorldOperation>();
        foreach (int root in order)
        {
            AddSplitOps(ops, list, groups[root], units, maxPerOp, hints);
        }

        // 操作数上限：留 maxOps-1 个，其余并成一个「其他」，保证界面不会被刷屏。整操作合并，不拆 Link。
        if (ops.Count > maxOps)
        {
            WorldOperation overflow = NewOp(Dimensions.Overworld);
            for (int i = maxOps - 1; i < ops.Count; i++) overflow.EntityChanges.AddRange(ops[i].EntityChanges);
            ops.RemoveRange(maxOps - 1, ops.Count - (maxOps - 1));
            FillStats(overflow, hints);
            ops.Add(overflow);
        }
        return ops;
    }

    private static string DimOf(EntityChange c) => c.Dimension ?? Dimensions.Overworld;

    /// <summary>按实体数上限切分；被 Link 绑在一起的区块是一个单元，永远落在同一个操作里。</summary>
    private static void AddSplitOps(List<WorldOperation> ops, List<EntityChange> list, List<int> members, UnionFind units,
        int maxPerOp, EntityClusterHints hints)
    {
        Dictionary<int, List<int>> byUnit = new Dictionary<int, List<int>>();
        List<int> unitOrder = new List<int>();
        foreach (int i in members)
        {
            int u = units.Find(i);
            if (!byUnit.TryGetValue(u, out List<int>? l))
            {
                l = new List<int>();
                byUnit[u] = l;
                unitOrder.Add(u);
            }
            l.Add(i);
        }

        WorldOperation? current = null;
        int count = 0;
        foreach (int u in unitOrder)
        {
            List<int> unit = byUnit[u];
            int n = unit.Sum(i => Math.Max(1, list[i].EntityCount));
            if (current != null && count + n > maxPerOp)
            {
                FillStats(current, hints);
                ops.Add(current);
                current = null;
                count = 0;
            }
            current ??= NewOp(DimOf(list[unit[0]]));
            foreach (int i in unit) current.EntityChanges.Add(list[i]);
            count += n;
        }
        if (current != null)
        {
            FillStats(current, hints);
            ops.Add(current);
        }
    }

    private static WorldOperation NewOp(string dim)
    {
        return new WorldOperation
        {
            Dimension = dim,
            Category = BlockCategory.Entity,
            Source = SourceKind.SnapshotDiff,
            Confidence = Confidence.Medium,
            DefaultSelected = true,
        };
    }

    /// <summary>把区块变化汇总成操作统计：实体数、包围盒、主导类型、宠物标记。</summary>
    private static void FillStats(WorldOperation op, EntityClusterHints hints)
    {
        Dictionary<string, int> types = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = 0;
        int pets = 0;
        bool first = true;
        foreach (EntityChange c in op.EntityChanges)
        {
            total += c.EntityCount;
            if (hints.PetCounts.TryGetValue(c, out int p)) pets += p;
            if (c.TopType.Length > 0)
            {
                types.TryGetValue(c.TopType, out int n);
                types[c.TopType] = n + Math.Max(1, c.EntityCount);
            }
            if (first)
            {
                op.MinX = c.MinX;
                op.MinY = c.MinY;
                op.MinZ = c.MinZ;
                op.MaxX = c.MaxX;
                op.MaxY = c.MaxY;
                op.MaxZ = c.MaxZ;
                first = false;
            }
            else
            {
                op.MinX = Math.Min(op.MinX, c.MinX);
                op.MinY = Math.Min(op.MinY, c.MinY);
                op.MinZ = Math.Min(op.MinZ, c.MinZ);
                op.MaxX = Math.Max(op.MaxX, c.MaxX);
                op.MaxY = Math.Max(op.MaxY, c.MaxY);
                op.MaxZ = Math.Max(op.MaxZ, c.MaxZ);
            }
        }
        op.EntityCountHint = total;
        op.TopBlocks.Clear();
        foreach (KeyValuePair<string, int> kv in types.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(5))
            op.TopBlocks.Add(kv);
        if (op.EntityChanges.Count > 0) op.Dimension = op.EntityChanges[0].Dimension;
        if (op.EntityChanges.Count > 0 && op.EntityChanges.All(c => EntityDiff.IsLooseDropId(c.TopType)))
        {
            // 主要是地上的掉落物 / 经验球：回滚会让它们消失或重现，背包并不跟着回滚，默认不勾选。
            op.DefaultSelected = false;
            OperationTags.AddNote(op, I18nCore.Tr("这里主要是地上的掉落物或经验球：回滚会让它们消失或重新出现，而背包不会跟着回滚，可能造成物品丢失或复制，所以默认不勾选。"));
        }
        if (pets > 0)
        {
            OperationTags.Add(op, OperationTags.Pet);
            OperationTags.AddNote(op, I18nCore.Tr("涉及 {n} 只宠物或命名生物。")
                .Replace("{n}", pets.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private sealed class UnionFind
    {
        private readonly int[] _parent;

        public UnionFind(int n)
        {
            _parent = new int[n];
            for (int i = 0; i < n; i++) _parent[i] = i;
        }

        public int Find(int x)
        {
            while (_parent[x] != x)
            {
                _parent[x] = _parent[_parent[x]];
                x = _parent[x];
            }
            return x;
        }

        public void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra == rb) return;
            if (ra < rb) _parent[rb] = ra;
            else _parent[ra] = rb;
        }
    }
}
