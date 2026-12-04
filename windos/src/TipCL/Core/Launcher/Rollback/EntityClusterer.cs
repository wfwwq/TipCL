// 实体操作聚类：实体没有方块那种空间连通性，但同一片区域里被杀的怪通常是一件事。
// 按区块坐标做连通分量（相邻 gap 块内算一片），再按实体数上限切分、按操作数上限合并，
// 避免刷怪塔/牧场一次产生上千个操作。只有位置/运动变化的区块（Natural）不参与。
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public static class EntityClusterer
{
    /// <summary>实体操作聚类入口；返回的操作 Id 由调用方统一编号。</summary>
    public static List<WorldOperation> Cluster(IReadOnlyList<EntityChange> changes, RollbackOptions? options = null)
    {
        options ??= new RollbackOptions();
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

        int gap = Math.Max(1, options.ClusterGap);
        int maxPerOp = Math.Max(1, options.EntityMaxPerOp);
        int maxOps = Math.Max(1, options.EntityMaxOps);

        List<WorldOperation> ops = new List<WorldOperation>();
        foreach (IGrouping<string, EntityChange> byDim in list.GroupBy(c => c.Dimension ?? Dimensions.Overworld, StringComparer.Ordinal))
        {
            foreach (List<EntityChange> cluster in Components(byDim.ToList(), gap))
            {
                AddSplitOps(ops, cluster, byDim.Key, maxPerOp);
            }
        }

        // 操作数上限：留 maxOps-1 个，其余并成一个「其他」，保证界面不会被刷屏。
        if (ops.Count > maxOps)
        {
            WorldOperation overflow = NewOp(Dimensions.Overworld);
            overflow.Dimension = "";
            for (int i = maxOps - 1; i < ops.Count; i++)
            {
                overflow.EntityChanges.AddRange(ops[i].EntityChanges);
                MergeBounds(overflow, ops[i]);
            }
            ops.RemoveRange(maxOps - 1, ops.Count - (maxOps - 1));
            FillStats(overflow);
            if (overflow.Dimension.Length == 0) overflow.Dimension = overflow.EntityChanges[0].Dimension;
            ops.Add(overflow);
        }
        return ops;
    }

    private static void AddSplitOps(List<WorldOperation> ops, List<EntityChange> cluster, string dim, int maxPerOp)
    {
        WorldOperation? current = null;
        int count = 0;
        foreach (EntityChange change in cluster.OrderBy(c => c.ChunkZ).ThenBy(c => c.ChunkX))
        {
            int n = Math.Max(1, change.EntityCount);
            if (current != null && count + n > maxPerOp)
            {
                FillStats(current);
                ops.Add(current);
                current = null;
                count = 0;
            }
            current ??= NewOp(dim);
            current.EntityChanges.Add(change);
            count += n;
        }
        if (current != null)
        {
            FillStats(current);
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

    /// <summary>同一维度内按区块坐标的连通分量（Chebyshev 距离 ≤ gap）。</summary>
    private static List<List<EntityChange>> Components(List<EntityChange> changes, int gap)
    {
        Dictionary<(int, int), int> index = new Dictionary<(int, int), int>();
        for (int i = 0; i < changes.Count; i++) index[(changes[i].ChunkX, changes[i].ChunkZ)] = i;

        bool[] seen = new bool[changes.Count];
        List<List<EntityChange>> result = new List<List<EntityChange>>();
        for (int i = 0; i < changes.Count; i++)
        {
            if (seen[i]) continue;
            List<EntityChange> group = new List<EntityChange>();
            Queue<int> queue = new Queue<int>();
            queue.Enqueue(i);
            seen[i] = true;
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                EntityChange c = changes[cur];
                group.Add(c);
                for (int dx = -gap; dx <= gap; dx++)
                {
                    for (int dz = -gap; dz <= gap; dz++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        if (!index.TryGetValue((c.ChunkX + dx, c.ChunkZ + dz), out int next) || seen[next]) continue;
                        seen[next] = true;
                        queue.Enqueue(next);
                    }
                }
            }
            result.Add(group);
        }
        return result;
    }

    /// <summary>把区块变化汇总成操作统计：实体数、包围盒、主导类型。</summary>
    private static void FillStats(WorldOperation op)
    {
        Dictionary<string, int> types = new Dictionary<string, int>(StringComparer.Ordinal);
        int total = 0;
        bool first = true;
        foreach (EntityChange c in op.EntityChanges)
        {
            total += c.EntityCount;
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
        foreach (KeyValuePair<string, int> kv in types.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(5))
            op.TopBlocks.Add(kv);
        if (op.EntityChanges.Count > 0) op.Dimension = op.EntityChanges[0].Dimension;
    }

    private static void MergeBounds(WorldOperation target, WorldOperation other)
    {
        if (other.EntityChanges.Count == 0) return;
        if (target.EntityChanges.Count == other.EntityChanges.Count)
        {
            // 刚创建、还没有任何变化：直接接住对方的包围盒。
            target.MinX = other.MinX;
            target.MinY = other.MinY;
            target.MinZ = other.MinZ;
            target.MaxX = other.MaxX;
            target.MaxY = other.MaxY;
            target.MaxZ = other.MaxZ;
            return;
        }
        target.MinX = Math.Min(target.MinX, other.MinX);
        target.MinY = Math.Min(target.MinY, other.MinY);
        target.MinZ = Math.Min(target.MinZ, other.MinZ);
        target.MaxX = Math.Max(target.MaxX, other.MaxX);
        target.MaxY = Math.Max(target.MaxY, other.MaxY);
        target.MaxZ = Math.Max(target.MaxZ, other.MaxZ);
    }
}
