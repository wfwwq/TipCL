// 实体 diff（26.3）：维度目录的 entities/*.mca 与 region 同格式，chunk NBT 里的 Entities 列表才是实体数据。
// 只比同一区块里 Entities 列表的增删改；方块与实体各写各自的 region 文件，互不干扰。
// 旧快照（format=0）没有实体文件，按空集处理：整个实体 diff 跳过，避免把旧世界里的实体全当成「本次新增」。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

public sealed class EntityDiffResult
{
    public List<EntityChange> Changes = new List<EntityChange>();
    public int ComparedChunks;
    public int ChangedChunks;
    public int NaturalChunks;

    /// <summary>基线清单格式太旧、没有实体文件：本次不比对。</summary>
    public bool SkippedLegacy;

    public bool HasLz4;
    public List<string> Warnings = new List<string>();
}

public static class EntityDiff
{
    /// <summary>实体频繁移动时只有这些根字段会变，不算「玩家操作」。</summary>
    private static readonly string[] VolatileKeys =
    {
        "Pos", "Motion", "Rotation", "FallDistance", "Air", "OnGround",
        "PortalCooldown", "fire", "TicksFrozen", "HurtTime", "HurtByTimestamp",
        "AbsorptionAmount", "Age", "Glowing",
    };

    public static EntityDiffResult Diff(SnapshotManifest baseManifest, SnapshotStore store, string headWorldDir,
        CancellationToken ct = default)
    {
        EntityDiffResult result = new EntityDiffResult();
        if (baseManifest == null || baseManifest.FormatVersion <= 0)
        {
            result.SkippedLegacy = true;
            return result;
        }

        SortedSet<string> relPaths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string rel in baseManifest.Files.Keys)
        {
            if (IsEntityRegion(rel, out _)) relPaths.Add(rel);
        }
        foreach (string rel in SnapshotStore.EnumerateWorldFiles(headWorldDir))
        {
            if (IsEntityRegion(rel, out _)) relPaths.Add(rel);
        }

        ConcurrentBag<EntityChange> changes = new ConcurrentBag<EntityChange>();
        int compared = 0, changedChunks = 0, naturalChunks = 0;
        bool lz4 = false;
        Parallel.ForEach(relPaths, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) }, rel =>
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!IsEntityRegion(rel, out string? dim)) return;
                string? basePath = baseManifest.Files.TryGetValue(rel, out SnapshotFile? bf) ? store.ResolveObjectPath(bf.Sha) : null;
                string headPath = Path.Combine(headWorldDir, rel.Replace('/', Path.DirectorySeparatorChar));
                bool baseExists = basePath != null && File.Exists(basePath);
                bool headExists = File.Exists(headPath);
                if (!baseExists && !headExists) return;
                if (baseExists && headExists)
                {
                    try
                    {
                        if (SnapshotStore.Sha256File(basePath!) == SnapshotStore.Sha256File(headPath)) return;
                    }
                    catch (Exception)
                    {
                        // 哈希失败就逐区块比
                    }
                }

                (int rx, int rz) = ParseRegionName(Path.GetFileName(rel));
                using RegionFile? baseRegion = baseExists ? RegionFile.Open(basePath!) : null;
                using RegionFile? headRegion = headExists ? RegionFile.Open(headPath) : null;
                if (baseRegion?.HasLz4 == true || headRegion?.HasLz4 == true) lz4 = true;

                for (int lz = 0; lz < 32; lz++)
                {
                    for (int lx = 0; lx < 32; lx++)
                    {
                        bool hasBase = baseRegion != null && baseRegion.HasChunk(lx, lz);
                        bool hasHead = headRegion != null && headRegion.HasChunk(lx, lz);
                        if (!hasBase && !hasHead) continue;
                        NbtList? baseList = hasBase ? ReadEntities(baseRegion!, lx, lz) : null;
                        NbtList? headList = hasHead ? ReadEntities(headRegion!, lx, lz) : null;
                        byte[]? before = CanonicalEntities(baseList);
                        byte[]? after = CanonicalEntities(headList);
                        if (EntityChange.ByteEq(before, after)) continue;
                        Interlocked.Increment(ref compared);
                        EntityChange change = CompareChunk(baseList, headList, dim!, rx * 32 + lx, rz * 32 + lz);
                        change.Before = before;
                        change.After = after;
                        Interlocked.Increment(ref changedChunks);
                        if (change.Natural) Interlocked.Increment(ref naturalChunks);
                        changes.Add(change);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Warnings.Add(rel + ": " + ex.Message);
            }
        });

        result.Changes = changes
            .OrderBy(c => c.Dimension, StringComparer.Ordinal)
            .ThenBy(c => c.ChunkZ)
            .ThenBy(c => c.ChunkX)
            .ToList();
        result.ComparedChunks = compared;
        result.ChangedChunks = changedChunks;
        result.NaturalChunks = naturalChunks;
        result.HasLz4 = lz4;
        return result;
    }

    /// <summary>区块里的 Entities 列表；没有就 null。</summary>
    private static NbtList? ReadEntities(RegionFile region, int lx, int lz)
    {
        byte[]? raw = region.ReadChunkRaw(lx, lz);
        if (raw == null) return null;
        return ((NbtCompound)NbtIo.Read(raw)).GetList("Entities");
    }

    /// <summary>
    /// 规范化 Entities：按实体身份排序后包进一个只含 Entities 的 compound，再写 NBT。
    /// 列表顺序会随保存时机变，不排序会把整块误判成变化；空列表统一成 null，便于和「没有实体」比较。
    /// </summary>
    public static byte[]? CanonicalEntities(NbtList? list)
    {
        if (list == null || list.Count == 0) return null;
        List<KeyValuePair<string, NbtTag>> items = new List<KeyValuePair<string, NbtTag>>(list.Count);
        foreach (NbtTag tag in list.Items)
        {
            if (tag is not NbtCompound entity) continue;
            items.Add(new KeyValuePair<string, NbtTag>(IdentityOf(entity), tag));
        }
        if (items.Count == 0) return null;
        items.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        NbtList sorted = new NbtList(NbtTagType.Compound);
        foreach (KeyValuePair<string, NbtTag> item in items) sorted.Items.Add(item.Value);
        NbtCompound root = new NbtCompound();
        root.Set("Entities", sorted);
        return NbtIo.Write(root);
    }

    /// <summary>从规范化载荷里取回 Entities 列表；null 视为空列表。</summary>
    public static NbtList EntitiesOf(byte[]? payload)
    {
        if (payload == null) return new NbtList(NbtTagType.Compound);
        NbtCompound root = (NbtCompound)NbtIo.Read(payload);
        return root.GetList("Entities") ?? new NbtList(NbtTagType.Compound);
    }

    private static EntityChange CompareChunk(NbtList? baseList, NbtList? headList, string dim, int chunkX, int chunkZ)
    {
        EntityChange change = new EntityChange { Dimension = dim, ChunkX = chunkX, ChunkZ = chunkZ };
        Dictionary<string, NbtCompound> before = Index(baseList);
        Dictionary<string, NbtCompound> after = Index(headList);
        List<NbtCompound> touched = new List<NbtCompound>();
        bool anyRealModification = false;

        foreach (KeyValuePair<string, NbtCompound> kv in after)
        {
            if (!before.TryGetValue(kv.Key, out NbtCompound? old))
            {
                change.Added++;
                touched.Add(kv.Value);
                anyRealModification = true;
                continue;
            }
            if (RawEq(old, kv.Value)) continue;
            change.Modified++;
            touched.Add(kv.Value);
            if (!VolatileOnly(old, kv.Value)) anyRealModification = true;
        }
        foreach (KeyValuePair<string, NbtCompound> kv in before)
        {
            if (after.ContainsKey(kv.Key)) continue;
            change.Removed++;
            touched.Add(kv.Value);
            anyRealModification = true;
        }

        // 只有位置/运动变化的区块：与 NoiseFilter 同口径，标记为自然变化、不参与操作。
        change.Natural = change.Added == 0 && change.Removed == 0 && change.Modified > 0 && !anyRealModification;
        change.TopType = DominantType(touched);
        Bounds(touched, chunkX, chunkZ, change);
        return change;
    }

    private static Dictionary<string, NbtCompound> Index(NbtList? list)
    {
        Dictionary<string, NbtCompound> map = new Dictionary<string, NbtCompound>(StringComparer.Ordinal);
        if (list == null) return map;
        foreach (NbtTag tag in list.Items)
        {
            if (tag is not NbtCompound entity) continue;
            map[IdentityOf(entity)] = entity;
        }
        return map;
    }

    /// <summary>UUID 优先；没有 UUID 的实体退到「类型 + 坐标」，至少不会把不同实体互相配对。</summary>
    public static string IdentityOf(NbtCompound entity)
    {
        int[]? uuid = entity.GetIntArray("UUID");
        if (uuid != null && uuid.Length >= 4) return "u:" + string.Join(",", uuid);
        long[]? most = entity.GetLongArray("UUIDMost");
        long[]? least = entity.GetLongArray("UUIDLeast");
        if (most != null && least != null && most.Length > 0 && least.Length > 0)
            return "l:" + most[0].ToString("x16") + least[0].ToString("x16");
        string id = entity.GetString("id");
        double x = 0, y = 0, z = 0;
        if (entity.Get("Pos") is NbtList pos && pos.Count >= 3)
        {
            x = NumberAt(pos, 0);
            y = NumberAt(pos, 1);
            z = NumberAt(pos, 2);
        }
        return id + "@" + Math.Round(x, 1) + "," + Math.Round(y, 1) + "," + Math.Round(z, 1);
    }

    private static bool RawEq(NbtCompound a, NbtCompound b)
        => NbtIo.Write(a).AsSpan().SequenceEqual(NbtIo.Write(b));

    /// <summary>去掉易变字段后是否完全一致。</summary>
    private static bool VolatileOnly(NbtCompound a, NbtCompound b)
    {
        NbtCompound ca = (NbtCompound)a.Clone();
        NbtCompound cb = (NbtCompound)b.Clone();
        foreach (string key in VolatileKeys)
        {
            ca.Remove(key);
            cb.Remove(key);
        }
        return RawEq(ca, cb);
    }

    private static string DominantType(List<NbtCompound> entities)
    {
        if (entities.Count == 0) return "";
        return entities
            .Select(e => e.GetString("id"))
            .Where(id => id.Length > 0)
            .GroupBy(id => id, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key)
            .FirstOrDefault() ?? "";
    }

    private static void Bounds(List<NbtCompound> entities, int chunkX, int chunkZ, EntityChange change)
    {
        bool any = false;
        int minX = 0, minY = 0, minZ = 0, maxX = 0, maxY = 0, maxZ = 0;
        foreach (NbtCompound e in entities)
        {
            if (e.Get("Pos") is not NbtList pos || pos.Count < 3) continue;
            int x = (int)Math.Floor(NumberAt(pos, 0));
            int y = (int)Math.Floor(NumberAt(pos, 1));
            int z = (int)Math.Floor(NumberAt(pos, 2));
            if (!any)
            {
                minX = maxX = x;
                minY = maxY = y;
                minZ = maxZ = z;
                any = true;
                continue;
            }
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
            minZ = Math.Min(minZ, z);
            maxZ = Math.Max(maxZ, z);
        }
        if (!any)
        {
            // 没有位置（例如只改了数据组件）时退回区块范围，界面至少能定位到区块。
            minX = chunkX * 16;
            maxX = minX + 15;
            minZ = chunkZ * 16;
            maxZ = minZ + 15;
            minY = maxY = 0;
        }
        change.MinX = minX;
        change.MinY = minY;
        change.MinZ = minZ;
        change.MaxX = maxX;
        change.MaxY = maxY;
        change.MaxZ = maxZ;
    }

    private static double NumberAt(NbtList list, int index)
    {
        return list[index] switch
        {
            NbtDouble d => d.Value,
            NbtFloat f => f.Value,
            NbtInt i => i.Value,
            NbtShort s => s.Value,
            NbtLong l => l.Value,
            _ => 0,
        };
    }

    private static (int x, int z) ParseRegionName(string name)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        string[] parts = stem.Split('.');
        if (parts.Length >= 3 && int.TryParse(parts[1], out int x) && int.TryParse(parts[2], out int z)) return (x, z);
        return (0, 0);
    }

    /// <summary>entities/r.x.z.mca（含 DIM-1/ 与 dimensions/&lt;ns&gt;/&lt;name&gt;/ 布局）。</summary>
    public static bool IsEntityRegion(string rel, out string? dimension)
    {
        dimension = null;
        if (string.IsNullOrEmpty(rel)) return false;
        string normalized = rel.Replace('\\', '/');
        if (!normalized.EndsWith(".mca", StringComparison.OrdinalIgnoreCase)) return false;
        int slash = normalized.LastIndexOf('/');
        if (slash <= 0) return false;
        string dir = normalized.Substring(0, slash);
        int parentSlash = dir.LastIndexOf('/');
        string leaf = parentSlash < 0 ? dir : dir.Substring(parentSlash + 1);
        if (!leaf.Equals("entities", StringComparison.OrdinalIgnoreCase)) return false;
        string dimDir = parentSlash < 0 ? "" : dir.Substring(0, parentSlash);
        dimension = Dimensions.FromDir(dimDir);
        return dimension != null;
    }
}
