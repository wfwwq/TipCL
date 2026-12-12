// 时光机（§9.1–9.4）：把一次会话的方块变化聚成「操作」。
// 流程：同维度 3D 连通分量（4×4×4 空间哈希 + 并查集）→ 分量内按类别再拆 → 小碎片并进邻近操作
// → 伙伴方块（门/床/高花/大箱子/活塞/下界门）拉回同一操作 → 填类别、主方块与放置/移除统计。
using System;
using System.Collections.Generic;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public static class ChangeClusterer
{
    // 空间哈希格 4×4×4：ClusterGap 默认 2，查 27 个邻格即可；gap 变大时按 range 扩邻格。
    private const int CellShift = 2;
    private const int CellSize = 1 << CellShift;

    /// <summary>timemachine.cluster_gap 的上限：邻格扫描是 (2·range+1)³，配置成几百会让聚类卡死。</summary>
    public const int MaxClusterGap = 16;

    /// <summary>timemachine 合并半径的上限（同理）。</summary>
    public const int MaxMergeRadius = 32;

    /// <summary>
    /// 聚类入口。返回的操作 Id 形如 op-1…op-N，全局唯一化留给调用方。
    /// 「只有容器内容变了」的方块实体变化先拆出去，单独成「容器内容」操作（默认不勾选），
    /// 不并进附近的建造操作、也不进零散桶：回滚房子不该顺带把箱子里的东西也回滚（物品会丢失或复制）。
    /// </summary>
    public static List<WorldOperation> Cluster(IReadOnlyList<BlockChange> changes, BlockStateTable table, RollbackOptions options)
    {
        if (table == null) table = BlockStateTable.Shared;
        if (options == null) options = new RollbackOptions();

        List<BlockChange> list = new List<BlockChange>();
        List<BlockChange> containers = new List<BlockChange>();
        if (changes != null)
        {
            foreach (BlockChange c in changes)
            {
                if (c == null) continue;
                // 方块和方块实体都没变的记录不算变化。
                if (c.Before == c.After && !c.BeChanged) continue;
                if (BlockEntityNoise.IsContainerOnly(c, table)) containers.Add(c);
                else list.Add(c);
            }
        }
        List<WorldOperation> containerOps = ClusterContainers(containers, table);
        if (list.Count == 0) return Number(containerOps, table, new List<WorldOperation>());

        int air = table.Air;
        int n = list.Count;
        int[] dim = new int[n];
        BlockCategory[] cat = new BlockCategory[n];
        Dictionary<string, int> dimIds = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            BlockChange c = list[i];
            dim[i] = DimId(dimIds, c.Dimension);
            cat[i] = BlockCategories.Classify(table, OperationStats.Representative(c, air));
        }

        // 第一步 + 第二步共用一次空间哈希扫描：父分量总是连通，类别子分量只在同类边上有边，
        // 所以同类子分量一定落在同一个父分量里。
        Dictionary<CellKey, List<int>> buckets = BuildBuckets(list, dim, n);
        UnionFind parent = new UnionFind(n);
        UnionFind sub = new UnionFind(n);
        int gap = Math.Min(MaxClusterGap, Math.Max(0, options.ClusterGap));
        int range = Math.Max(1, (gap + CellSize - 1) / CellSize);
        for (int i = 0; i < n; i++)
        {
            BlockChange a = list[i];
            int cx = a.X >> CellShift;
            int cy = a.Y >> CellShift;
            int cz = a.Z >> CellShift;
            for (int ox = -range; ox <= range; ox++)
            {
                for (int oy = -range; oy <= range; oy++)
                {
                    for (int oz = -range; oz <= range; oz++)
                    {
                        if (!buckets.TryGetValue(new CellKey(dim[i], cx + ox, cy + oy, cz + oz), out List<int>? bucket)) continue;
                        for (int k = 0; k < bucket.Count; k++)
                        {
                            int j = bucket[k];
                            if (j <= i) continue; // 每对只处理一次（i 的邻格与 j 的邻格互为镜像）
                            if (!Near(a, list[j], gap)) continue;
                            parent.Union(i, j);
                            if (cat[i] == cat[j]) sub.Union(i, j);
                        }
                    }
                }
            }
        }

        // 第二步：父分量内按类别子分量拆；够大且占比够高的子分量独立成操作，剩下的留在原分量。
        Dictionary<int, List<int>> parentGroups = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            int root = parent.Find(i);
            if (!parentGroups.TryGetValue(root, out List<int>? group))
            {
                group = new List<int>();
                parentGroups[root] = group;
            }
            group.Add(i);
        }

        int splitMin = Math.Max(0, options.SplitMinBlocks);
        double splitRatio = Math.Clamp(options.SplitMinRatio, 0.0, 1.0);
        List<WorldOperation> ops = new List<WorldOperation>();
        foreach (List<int> group in parentGroups.Values)
        {
            if (group.Count < splitMin || group.Count == 1)
            {
                ops.Add(MakeOp(list, group));
                continue;
            }
            Dictionary<int, List<int>> subGroups = new Dictionary<int, List<int>>();
            foreach (int i in group)
            {
                int root = sub.Find(i);
                if (!subGroups.TryGetValue(root, out List<int>? sg))
                {
                    sg = new List<int>();
                    subGroups[root] = sg;
                }
                sg.Add(i);
            }
            List<int> rest = new List<int>();
            List<List<int>> kept = new List<List<int>>();
            foreach (List<int> sg in subGroups.Values)
            {
                if (sg.Count >= splitMin && sg.Count >= splitRatio * group.Count) kept.Add(sg);
                else rest.AddRange(sg);
            }
            foreach (List<int> sg in kept) ops.Add(MakeOp(list, sg));
            if (rest.Count > 0) ops.Add(MakeOp(list, rest));
        }

        // 第三步：小于 MergeMinBlocks 的碎片并进 MergeRadius 内最近的「大」操作；附近没有就归零散桶。
        int mergeMin = Math.Max(0, options.MergeMinBlocks);
        int radius = Math.Min(MaxMergeRadius, Math.Max(0, options.MergeRadius));
        List<WorldOperation> bigOps = new List<WorldOperation>();
        List<WorldOperation> smallOps = new List<WorldOperation>();
        foreach (WorldOperation op in ops)
        {
            if (op.BlockCount >= mergeMin) bigOps.Add(op);
            else smallOps.Add(op);
        }

        List<WorldOperation> merged = new List<WorldOperation>(bigOps);
        if (smallOps.Count > 0)
        {
            Dictionary<CellKey, List<BlockRef>> index = BuildBlockIndex(bigOps, dimIds, radius);
            Dictionary<string, WorldOperation> scatter = new Dictionary<string, WorldOperation>(StringComparer.Ordinal);
            List<string> scatterOrder = new List<string>();
            HashSet<WorldOperation> scatterSet = new HashSet<WorldOperation>();
            foreach (WorldOperation op in smallOps)
            {
                WorldOperation? target = FindNearest(op, bigOps, index, radius, dimIds);
                if (target != null)
                {
                    target.Changes.AddRange(op.Changes);
                    continue;
                }
                string d = op.Dimension ?? Dimensions.Overworld;
                if (!scatter.TryGetValue(d, out WorldOperation? bucket))
                {
                    bucket = new WorldOperation { Dimension = d, Name = I18nCore.Tr("零散改动") };
                    OperationTags.Add(bucket, OperationTags.Scatter);
                    scatter[d] = bucket;
                    scatterOrder.Add(d);
                    scatterSet.Add(bucket);
                }
                bucket.Changes.AddRange(op.Changes);
            }
            foreach (string d in scatterOrder) merged.Add(scatter[d]);

            // 第四步：伙伴方块拉回。零散桶不能整体并走，只把配对的那几条搬过去。
            RepairPartnerOperations(merged, table, scatterSet);
        }
        else
        {
            RepairPartnerOperations(merged, table, null);
        }

        List<WorldOperation> result = new List<WorldOperation>(merged.Count);
        foreach (WorldOperation op in merged)
        {
            if (op.Changes.Count == 0) continue;
            OperationStats.Apply(op, table);
            result.Add(op);
        }
        return Number(containerOps, table, result);
    }

    /// <summary>容器内容操作排在后面，然后统一编号 op-1…op-N。</summary>
    private static List<WorldOperation> Number(List<WorldOperation> containerOps, BlockStateTable table, List<WorldOperation> result)
    {
        foreach (WorldOperation op in containerOps)
        {
            OperationStats.Apply(op, table);
            result.Add(op);
        }
        for (int i = 0; i < result.Count; i++) result[i].Id = "op-" + (i + 1);
        return result;
    }

    /// <summary>容器之间的连通距离（格）：同一个仓库房间里的箱子算一次「整理仓库」。</summary>
    private const int ContainerGap = 8;

    private static List<WorldOperation> ClusterContainers(List<BlockChange> containers, BlockStateTable table)
    {
        List<WorldOperation> ops = new List<WorldOperation>();
        if (containers.Count == 0) return ops;
        UnionFind uf = new UnionFind(containers.Count);
        for (int i = 0; i < containers.Count; i++)
        {
            for (int j = i + 1; j < containers.Count; j++)
            {
                if (!string.Equals(containers[i].Dimension, containers[j].Dimension, StringComparison.Ordinal)) continue;
                if (Chebyshev(containers[i], containers[j]) <= ContainerGap) uf.Union(i, j);
            }
        }
        Dictionary<int, WorldOperation> byRoot = new Dictionary<int, WorldOperation>();
        for (int i = 0; i < containers.Count; i++)
        {
            int root = uf.Find(i);
            if (!byRoot.TryGetValue(root, out WorldOperation? op))
            {
                op = new WorldOperation
                {
                    Dimension = containers[i].Dimension,
                    DefaultSelected = false,
                    Confidence = Confidence.Low,
                };
                OperationTags.Add(op, OperationTags.Container);
                OperationTags.AddNote(op, I18nCore.Tr("只有容器里的物品变了，方块本身没动。回滚会把容器内容恢复到会话前：期间放进去的东西会消失、拿走的东西会回来（可能造成物品丢失或复制），所以默认不勾选。"));
                byRoot[root] = op;
                ops.Add(op);
            }
            op.Changes.Add(containers[i]);
        }
        return ops;
    }

    private static Dictionary<CellKey, List<int>> BuildBuckets(List<BlockChange> list, int[] dim, int n)
    {
        Dictionary<CellKey, List<int>> buckets = new Dictionary<CellKey, List<int>>();
        for (int i = 0; i < n; i++)
        {
            BlockChange c = list[i];
            CellKey key = new CellKey(dim[i], c.X >> CellShift, c.Y >> CellShift, c.Z >> CellShift);
            if (!buckets.TryGetValue(key, out List<int>? bucket))
            {
                bucket = new List<int>(4);
                buckets[key] = bucket;
            }
            bucket.Add(i);
        }
        return buckets;
    }

    private static Dictionary<CellKey, List<BlockRef>> BuildBlockIndex(List<WorldOperation> bigOps, Dictionary<string, int> dimIds, int radius)
    {
        int cell = Math.Max(1, radius);
        Dictionary<CellKey, List<BlockRef>> index = new Dictionary<CellKey, List<BlockRef>>();
        for (int oi = 0; oi < bigOps.Count; oi++)
        {
            WorldOperation op = bigOps[oi];
            int dim = DimId(dimIds, op.Dimension);
            List<BlockChange> changes = op.Changes;
            for (int ci = 0; ci < changes.Count; ci++)
            {
                BlockChange c = changes[ci];
                CellKey key = new CellKey(dim, FloorDiv(c.X, cell), FloorDiv(c.Y, cell), FloorDiv(c.Z, cell));
                if (!index.TryGetValue(key, out List<BlockRef>? refs))
                {
                    refs = new List<BlockRef>(4);
                    index[key] = refs;
                }
                refs.Add(new BlockRef(oi, ci));
            }
        }
        return index;
    }

    private static WorldOperation? FindNearest(WorldOperation small, List<WorldOperation> bigOps,
        Dictionary<CellKey, List<BlockRef>> index, int radius, Dictionary<string, int> dimIds)
    {
        if (bigOps.Count == 0 || index.Count == 0) return null;
        int cell = Math.Max(1, radius);
        Dictionary<int, int> best = new Dictionary<int, int>();
        foreach (BlockChange s in small.Changes)
        {
            int dim = DimId(dimIds, s.Dimension);
            int cx = FloorDiv(s.X, cell);
            int cy = FloorDiv(s.Y, cell);
            int cz = FloorDiv(s.Z, cell);
            for (int ox = -1; ox <= 1; ox++)
            {
                for (int oy = -1; oy <= 1; oy++)
                {
                    for (int oz = -1; oz <= 1; oz++)
                    {
                        if (!index.TryGetValue(new CellKey(dim, cx + ox, cy + oy, cz + oz), out List<BlockRef>? refs)) continue;
                        foreach (BlockRef r in refs)
                        {
                            BlockChange b = bigOps[r.Op].Changes[r.Change];
                            int d = Chebyshev(s, b);
                            if (d > radius) continue;
                            if (!best.TryGetValue(r.Op, out int cur) || d < cur) best[r.Op] = d;
                        }
                    }
                }
            }
        }

        int bestOp = -1;
        int bestDist = int.MaxValue;
        foreach (KeyValuePair<int, int> kv in best)
        {
            if (bestOp < 0 || kv.Value < bestDist)
            {
                bestOp = kv.Key;
                bestDist = kv.Value;
                continue;
            }
            if (kv.Value == bestDist)
            {
                // 距离相同取块数多的；再相同取先出现的，保证结果稳定。
                int cur = bigOps[bestOp].BlockCount;
                int cand = bigOps[kv.Key].BlockCount;
                if (cand > cur || (cand == cur && kv.Key < bestOp)) bestOp = kv.Key;
            }
        }
        return bestOp >= 0 ? bigOps[bestOp] : null;
    }

    /// <summary>
    /// 伙伴修复：门上下半、床两头、高花上下半、大箱子左右半、活塞与活塞头、整片下界门，
    /// 必须落在同一个操作里。按坐标配对，跨操作合并；零散桶里的成员只搬单条，不整体合并。
    /// </summary>
    /// <summary>public 是刻意的：net8 测试宿主是另一个程序集，仓库没有 InternalsVisibleTo。</summary>
    public static void RepairPartnerOperations(List<WorldOperation> ops, BlockStateTable table, ISet<WorldOperation>? scatter)
    {
        if (ops == null || table == null || ops.Count == 0) return;
        int air = table.Air;

        Dictionary<string, int> dimIds = new Dictionary<string, int>(StringComparer.Ordinal);
        List<BlockChange> all = new List<BlockChange>();
        List<int> owner = new List<int>();
        List<int> changeDim = new List<int>();
        Dictionary<Pos, int> pos = new Dictionary<Pos, int>();
        for (int oi = 0; oi < ops.Count; oi++)
        {
            foreach (BlockChange c in ops[oi].Changes)
            {
                int dim = DimId(dimIds, c.Dimension);
                pos[new Pos(dim, c.X, c.Y, c.Z)] = all.Count;
                all.Add(c);
                owner.Add(oi);
                changeDim.Add(dim);
            }
        }
        if (all.Count < 2) return;

        // 先在「变化」层面把伙伴关系连成组：一组伙伴无论散在几个操作里，最终都要落在一起。
        UnionFind partners = new UnionFind(all.Count);
        List<int> buffer = new List<int>(4);
        for (int i = 0; i < all.Count; i++)
        {
            buffer.Clear();
            AddPartnerIndices(i, all, changeDim[i], pos, table, air, buffer);
            foreach (int j in buffer)
            {
                if (j != i) partners.Union(i, j);
            }
        }

        Dictionary<int, List<int>> groups = new Dictionary<int, List<int>>();
        for (int i = 0; i < all.Count; i++)
        {
            int root = partners.Find(i);
            if (!groups.TryGetValue(root, out List<int>? group))
            {
                group = new List<int>();
                groups[root] = group;
            }
            group.Add(i);
        }

        UnionFind opUnion = new UnionFind(ops.Count);
        Dictionary<int, int> movedToOp = new Dictionary<int, int>();
        foreach (List<int> group in groups.Values)
        {
            if (group.Count < 2) continue;
            HashSet<int> groupOps = new HashSet<int>();
            foreach (int ci in group) groupOps.Add(owner[ci]);
            if (groupOps.Count < 2) continue;

            int target = -1;
            foreach (int oi in groupOps)
            {
                if (scatter != null && scatter.Contains(ops[oi])) continue;
                if (target < 0) target = oi;
                else opUnion.Union(target, oi);
            }
            if (target < 0) continue; // 全在零散桶里：本来就在同一个操作
            foreach (int ci in group)
            {
                if (scatter != null && scatter.Contains(ops[owner[ci]])) movedToOp[ci] = target;
            }
        }

        Dictionary<int, WorldOperation> byRoot = new Dictionary<int, WorldOperation>();
        List<WorldOperation> result = new List<WorldOperation>(ops.Count);
        for (int oi = 0; oi < ops.Count; oi++)
        {
            int root = opUnion.Find(oi);
            if (!byRoot.TryGetValue(root, out WorldOperation? merged))
            {
                merged = new WorldOperation { Dimension = ops[oi].Dimension, Name = ops[oi].Name };
                byRoot[root] = merged;
                result.Add(merged);
            }
            else if (string.IsNullOrEmpty(merged.Name))
            {
                merged.Name = ops[oi].Name;
            }
            // 标签（零散桶等）跟着走：零散桶不会被合并，这里只是不让重建丢掉它们。
            foreach (string tag in ops[oi].Tags) OperationTags.Add(merged, tag);
        }

        int cursor = 0;
        for (int oi = 0; oi < ops.Count; oi++)
        {
            int root = opUnion.Find(oi);
            foreach (BlockChange c in ops[oi].Changes)
            {
                if (movedToOp.TryGetValue(cursor, out int targetOp))
                {
                    byRoot[opUnion.Find(targetOp)].Changes.Add(c);
                }
                else
                {
                    byRoot[root].Changes.Add(c);
                }
                cursor++;
            }
        }

        result.RemoveAll(op => op.Changes.Count == 0);
        ops.Clear();
        ops.AddRange(result);
    }

    private static void AddPartnerIndices(int index, List<BlockChange> all, int dim, Dictionary<Pos, int> pos,
        BlockStateTable table, int air, List<int> buffer)
    {
        BlockChange c = all[index];
        int rep = OperationStats.Representative(c, air);
        string name = table.NameOf(rep);
        string props = table.PropertiesOf(rep);

        if (name.EndsWith("_door", StringComparison.Ordinal))
        {
            string? half = Prop(props, "half");
            if (half != "lower" && half != "upper") return;
            int ny = half == "lower" ? c.Y + 1 : c.Y - 1;
            int j = Lookup(pos, dim, c.X, ny, c.Z);
            if (j >= 0 && SameName(table, all[j], air, name) && Prop(table.PropertiesOf(OperationStats.Representative(all[j], air)), "half") == (half == "lower" ? "upper" : "lower"))
                buffer.Add(j);
            return;
        }

        if (name.EndsWith("_bed", StringComparison.Ordinal))
        {
            string? part = Prop(props, "part");
            if (part != "head" && part != "foot") return;
            string want = part == "head" ? "foot" : "head";
            AddHorizontal(pos, dim, c, j => SameName(table, all[j], air, name) && Prop(table.PropertiesOf(OperationStats.Representative(all[j], air)), "part") == want, buffer);
            return;
        }

        if (IsTallPlant(name))
        {
            string? half = Prop(props, "half");
            if (half != "lower" && half != "upper") return;
            int ny = half == "lower" ? c.Y + 1 : c.Y - 1;
            int j = Lookup(pos, dim, c.X, ny, c.Z);
            if (j >= 0 && SameName(table, all[j], air, name) && Prop(table.PropertiesOf(OperationStats.Representative(all[j], air)), "half") == (half == "lower" ? "upper" : "lower"))
                buffer.Add(j);
            return;
        }

        if (name == "minecraft:chest" || name == "minecraft:trapped_chest")
        {
            string? type = Prop(props, "type");
            if (type != "left" && type != "right") return;
            string want = type == "left" ? "right" : "left";
            AddHorizontal(pos, dim, c, j => SameName(table, all[j], air, name) && Prop(table.PropertiesOf(OperationStats.Representative(all[j], air)), "type") == want, buffer);
            return;
        }

        if (name == "minecraft:piston_head")
        {
            string? facing = Prop(props, "facing");
            if (facing == null) return;
            (int dx, int dy, int dz) = FacingVector(facing);
            int j = Lookup(pos, dim, c.X - dx, c.Y - dy, c.Z - dz);
            if (j < 0) return;
            string baseName = table.NameOf(OperationStats.Representative(all[j], air));
            if (baseName == "minecraft:piston" || baseName == "minecraft:sticky_piston") buffer.Add(j);
            return;
        }

        if (name == "minecraft:piston" || name == "minecraft:sticky_piston")
        {
            foreach (var (dir, dx, dy, dz) in Directions.All)
            {
                int j = Lookup(pos, dim, c.X + dx, c.Y + dy, c.Z + dz);
                if (j < 0) continue;
                if (table.NameOf(OperationStats.Representative(all[j], air)) != "minecraft:piston_head") continue;
                string headProps = table.PropertiesOf(OperationStats.Representative(all[j], air));
                if (Prop(headProps, "facing") == dir) buffer.Add(j);
            }
            return;
        }

        if (name == "minecraft:nether_portal")
        {
            // 整片下界门：26 邻域内相邻的门方块都算伙伴，跨越两个操作时合并。
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        int j = Lookup(pos, dim, c.X + dx, c.Y + dy, c.Z + dz);
                        if (j >= 0 && table.NameOf(OperationStats.Representative(all[j], air)) == "minecraft:nether_portal") buffer.Add(j);
                    }
                }
            }
        }
    }

    private static void AddHorizontal(Dictionary<Pos, int> pos, int dim, BlockChange c, Func<int, bool> match, List<int> buffer)
    {
        foreach (var (_, dx, _, dz) in Directions.Horizontal)
        {
            int j = Lookup(pos, dim, c.X + dx, c.Y, c.Z + dz);
            if (j >= 0 && match(j)) buffer.Add(j);
        }
    }

    private static bool SameName(BlockStateTable table, BlockChange c, int air, string name)
        => table.NameOf(OperationStats.Representative(c, air)) == name;

    private static int Lookup(Dictionary<Pos, int> pos, int dim, int x, int y, int z)
        => pos.TryGetValue(new Pos(dim, x, y, z), out int i) ? i : -1;

    private static bool IsTallPlant(string name)
    {
        if (name.IndexOf("_tall_", StringComparison.Ordinal) >= 0) return true;
        switch (name)
        {
            case "minecraft:large_fern":
            case "minecraft:sunflower":
            case "minecraft:lilac":
            case "minecraft:rose_bush":
            case "minecraft:peony":
            case "minecraft:tall_seagrass":
            case "minecraft:tall_dry_grass":
                return true;
            default:
                return false;
        }
    }

    private static (int, int, int) FacingVector(string facing)
    {
        switch (facing)
        {
            case "north": return (0, 0, -1);
            case "south": return (0, 0, 1);
            case "east": return (1, 0, 0);
            case "west": return (-1, 0, 0);
            case "up": return (0, 1, 0);
            case "down": return (0, -1, 0);
            default: return (0, 0, 0);
        }
    }

    /// <summary>属性串（"facing=east,half=upper"）里取一个键；没有返回 null。</summary>
    private static string? Prop(string props, string key)
    {
        if (string.IsNullOrEmpty(props)) return null;
        int i = 0;
        while (i < props.Length)
        {
            int eq = props.IndexOf('=', i);
            if (eq < 0) return null;
            int comma = props.IndexOf(',', eq + 1);
            int end = comma < 0 ? props.Length : comma;
            if (eq - i == key.Length && string.CompareOrdinal(props, i, key, 0, key.Length) == 0)
                return props.Substring(eq + 1, end - eq - 1);
            if (comma < 0) return null;
            i = comma + 1;
        }
        return null;
    }

    private static WorldOperation MakeOp(List<BlockChange> list, List<int> indices)
    {
        WorldOperation op = new WorldOperation { Dimension = list[indices[0]].Dimension };
        foreach (int i in indices) op.Changes.Add(list[i]);
        return op;
    }

    private static bool Near(BlockChange a, BlockChange b, int gap)
        => Math.Abs(a.X - b.X) <= gap && Math.Abs(a.Y - b.Y) <= gap && Math.Abs(a.Z - b.Z) <= gap;

    private static int Chebyshev(BlockChange a, BlockChange b)
        => Math.Max(Math.Abs(a.X - b.X), Math.Max(Math.Abs(a.Y - b.Y), Math.Abs(a.Z - b.Z)));

    private static int FloorDiv(int v, int d)
    {
        int q = v / d;
        if (v < 0 && v % d != 0) q--;
        return q;
    }

    private static int DimId(Dictionary<string, int> ids, string? dimension)
    {
        string d = dimension ?? Dimensions.Overworld;
        if (ids.TryGetValue(d, out int id)) return id;
        id = ids.Count;
        ids[d] = id;
        return id;
    }

    private static class Directions
    {
        public static readonly (string Name, int Dx, int Dy, int Dz)[] All =
        {
            ("north", 0, 0, -1), ("south", 0, 0, 1), ("east", 1, 0, 0), ("west", -1, 0, 0),
            ("up", 0, 1, 0), ("down", 0, -1, 0),
        };

        public static readonly (string Name, int Dx, int Dy, int Dz)[] Horizontal =
        {
            ("east", 1, 0, 0), ("west", -1, 0, 0), ("south", 0, 0, 1), ("north", 0, 0, -1),
        };
    }

    private readonly struct CellKey : IEquatable<CellKey>
    {
        public readonly int Dim;
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public CellKey(int dim, int x, int y, int z)
        {
            Dim = dim;
            X = x;
            Y = y;
            Z = z;
        }

        public bool Equals(CellKey other) => Dim == other.Dim && X == other.X && Y == other.Y && Z == other.Z;

        public override bool Equals(object? obj) => obj is CellKey other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Dim, X, Y, Z);
    }

    private readonly struct BlockRef
    {
        public readonly int Op;
        public readonly int Change;

        public BlockRef(int op, int change)
        {
            Op = op;
            Change = change;
        }
    }

    private readonly struct Pos : IEquatable<Pos>
    {
        public readonly int Dim;
        public readonly int X;
        public readonly int Y;
        public readonly int Z;

        public Pos(int dim, int x, int y, int z)
        {
            Dim = dim;
            X = x;
            Y = y;
            Z = z;
        }

        public bool Equals(Pos other) => Dim == other.Dim && X == other.X && Y == other.Y && Z == other.Z;

        public override bool Equals(object? obj) => obj is Pos other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Dim, X, Y, Z);
    }

    private sealed class UnionFind
    {
        private readonly int[] _parent;
        private readonly int[] _size;

        public UnionFind(int n)
        {
            _parent = new int[n];
            _size = new int[n];
            for (int i = 0; i < n; i++)
            {
                _parent[i] = i;
                _size[i] = 1;
            }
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
            int ra = Find(a);
            int rb = Find(b);
            if (ra == rb) return;
            if (_size[ra] < _size[rb])
            {
                int t = ra;
                ra = rb;
                rb = t;
            }
            _parent[rb] = ra;
            _size[ra] += _size[rb];
        }
    }
}

/// <summary>操作统计：类别、类别计数、主方块、放置/移除。</summary>
internal static class OperationStats
{
    internal sealed class Stats
    {
        public int Placed;
        public int Removed;
        public BlockCategory Category = BlockCategory.Other;
        public Dictionary<BlockCategory, int> Counts = new Dictionary<BlockCategory, int>();
        public List<KeyValuePair<string, int>> Top = new List<KeyValuePair<string, int>>();
    }

    /// <summary>代表方块：放置看 After，移除看 Before，替换看 After（也就是「现在是什么」）。</summary>
    public static int Representative(BlockChange c, int air) => c.After != air ? c.After : c.Before;

    /// <summary>Recompute 会清空 Placed/Removed/CategoryCounts，所以统计必须在它之后填。</summary>
    public static void Apply(WorldOperation op, BlockStateTable table)
    {
        op.Recompute();
        Stats s = Compute(op, table);
        op.Placed = s.Placed;
        op.Removed = s.Removed;
        op.CategoryCounts = s.Counts;
        op.Category = s.Category;
        op.TopBlocks = s.Top;
    }

    public static Stats Compute(WorldOperation op, BlockStateTable table)
    {
        Stats s = new Stats();
        int air = table.Air;
        Dictionary<string, int> names = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (BlockChange c in op.Changes)
        {
            int rep = Representative(c, air);
            BlockCategory cat = BlockCategories.Classify(table, rep);
            s.Counts[cat] = s.Counts.TryGetValue(cat, out int n) ? n + 1 : 1;
            string name = table.NameOf(rep);
            names[name] = names.TryGetValue(name, out int m) ? m + 1 : 1;
            if (c.After != air && c.Before == air) s.Placed++;
            else if (c.Before != air && c.After == air) s.Removed++;
        }

        BlockCategory best = BlockCategory.Other;
        int bestCount = -1;
        int bestRank = int.MaxValue;
        foreach (KeyValuePair<BlockCategory, int> kv in s.Counts)
        {
            int rank = Rank(kv.Key);
            if (kv.Value > bestCount || (kv.Value == bestCount && rank < bestRank))
            {
                best = kv.Key;
                bestCount = kv.Value;
                bestRank = rank;
            }
        }
        s.Category = best;

        s.Top = new List<KeyValuePair<string, int>>(names);
        s.Top.Sort((a, b) =>
        {
            if (a.Value != b.Value) return b.Value.CompareTo(a.Value);
            return string.CompareOrdinal(a.Key, b.Key);
        });
        if (s.Top.Count > 5) s.Top.RemoveRange(5, s.Top.Count - 5);
        return s;
    }

    /// <summary>平票优先级：Building &gt; Farming &gt; Redstone &gt; Terrain &gt; Decor &gt; Other。</summary>
    private static int Rank(BlockCategory c)
    {
        switch (c)
        {
            case BlockCategory.Building: return 0;
            case BlockCategory.Farming: return 1;
            case BlockCategory.Redstone: return 2;
            case BlockCategory.Terrain: return 3;
            case BlockCategory.Decor: return 4;
            default: return 5;
        }
    }
}
