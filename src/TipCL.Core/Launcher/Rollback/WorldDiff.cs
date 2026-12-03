// 方块级 diff（§7）：Base 快照 vs 当前世界。
// 只比较「两边都存在的区块」；只在新世界一侧出现的区块算新生成，不参与回滚。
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

public sealed class DiffResult
{
    public List<BlockChange> Changes = new List<BlockChange>();
    public int NewChunks;
    public int DeletedChunks;
    public int ComparedChunks;
    public int ChangedChunks;

    /// <summary>存档里出现 LZ4 压缩区块：MVP 不支持（§5.1）。</summary>
    public bool HasLz4;

    public List<string> Warnings = new List<string>();
}

public static class WorldDiff
{
    public static DiffResult Diff(SnapshotManifest baseManifest, SnapshotStore store, string headWorldDir,
        BlockStateTable table, Action<string>? log = null, CancellationToken ct = default)
    {
        DiffResult result = new DiffResult();
        ConcurrentBag<BlockChange> changes = new ConcurrentBag<BlockChange>();
        int newChunks = 0, deletedChunks = 0, compared = 0, changedChunks = 0;
        bool lz4 = false;

        // region 相对路径：基线清单里的 + 当前世界里的（后者是新生成的文件）
        SortedSet<string> relPaths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string rel in baseManifest.Files.Keys)
        {
            if (rel.EndsWith(".mca", StringComparison.OrdinalIgnoreCase) && !EntityDiff.IsEntityRegion(rel, out _)) relPaths.Add(rel);
        }
        foreach (string rel in SnapshotStore.EnumerateWorldFiles(headWorldDir))
        {
            if (rel.EndsWith(".mca", StringComparison.OrdinalIgnoreCase) && !EntityDiff.IsEntityRegion(rel, out _)) relPaths.Add(rel);
        }

        List<string> jobs = relPaths.ToList();
        Parallel.ForEach(jobs, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount) }, rel =>
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // entities/*.mca 也是 .mca，但不是方块 region：交给 EntityDiff，别在这里当区块解析。
                if (EntityDiff.IsEntityRegion(rel, out _)) return;
                string? basePath = baseManifest.Files.TryGetValue(rel, out SnapshotFile? bf) ? store.ResolveObjectPath(bf.Sha) : null;
                string headPath = Path.Combine(headWorldDir, rel.Replace('/', Path.DirectorySeparatorChar));
                bool baseExists = basePath != null && File.Exists(basePath);
                bool headExists = File.Exists(headPath);
                if (baseExists && headExists)
                {
                    try
                    {
                        if (SnapshotStore.Sha256File(basePath!) == SnapshotStore.Sha256File(headPath)) return;
                    }
                    catch (Exception)
                    {
                        // 哈希失败就老老实实逐区块比
                    }
                }

                string dirPart = rel.Contains('/') ? rel.Substring(0, rel.LastIndexOf('/')) : "";
                if (dirPart == "region") dirPart = "";
                else if (dirPart.EndsWith("/region", StringComparison.Ordinal)) dirPart = dirPart.Substring(0, dirPart.Length - "/region".Length);
                string? dim = Dimensions.FromDir(dirPart);
                if (dim == null) return;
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
                        if (!hasBase && hasHead) { Interlocked.Increment(ref newChunks); continue; }
                        if (hasBase && !hasHead) { Interlocked.Increment(ref deletedChunks); continue; }
                        Interlocked.Increment(ref compared);

                        byte[]? baseRaw = baseRegion!.ReadChunkRaw(lx, lz);
                        byte[]? headRaw = headRegion!.ReadChunkRaw(lx, lz);
                        if (baseRaw == null || headRaw == null) continue;
                        if (baseRaw.AsSpan().SequenceEqual(headRaw)) continue;

                        DecodedChunk baseChunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(baseRaw), table);
                        DecodedChunk headChunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(headRaw), table);
                        if (!string.Equals(headChunk.Status, "minecraft:full", StringComparison.Ordinal)) continue;

                        int chunkX = rx * 32 + lx;
                        int chunkZ = rz * 32 + lz;
                        List<BlockChange>? found = CompareChunk(baseChunk, headChunk, dim, chunkX, chunkZ, table);
                        if (found == null) continue;
                        Interlocked.Increment(ref changedChunks);
                        foreach (BlockChange c in found) changes.Add(c);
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
            .ThenBy(c => c.Y)
            .ThenBy(c => c.Z)
            .ThenBy(c => c.X)
            .ToList();
        result.NewChunks = newChunks;
        result.DeletedChunks = deletedChunks;
        result.ComparedChunks = compared;
        result.ChangedChunks = changedChunks;
        result.HasLz4 = lz4;
        log?.Invoke($"diff: {compared} 个区块比对，{changedChunks} 个有变化，{result.Changes.Count} 个方块变化，新生成 {newChunks} 个区块");
        return result;
    }

    private static (int x, int z) ParseRegionName(string name)
    {
        // r.<x>.<z>.mca
        string stem = Path.GetFileNameWithoutExtension(name);
        string[] parts = stem.Split('.');
        if (parts.Length >= 3 && int.TryParse(parts[1], out int x) && int.TryParse(parts[2], out int z)) return (x, z);
        return (0, 0);
    }

    /// <summary>两个区块的方块与方块实体差异；无差异返回 null。</summary>
    private static List<BlockChange>? CompareChunk(DecodedChunk baseChunk, DecodedChunk headChunk, string dim, int chunkX, int chunkZ, BlockStateTable table)
    {
        List<BlockChange> list = new List<BlockChange>();
        int air = table.Air;

        SortedSet<int> ys = new SortedSet<int>(baseChunk.Sections.Keys);
        foreach (int y in headChunk.Sections.Keys) ys.Add(y);

        foreach (int sy in ys)
        {
            baseChunk.Sections.TryGetValue(sy, out SectionData? bs);
            headChunk.Sections.TryGetValue(sy, out SectionData? hs);
            if (bs != null && hs != null)
            {
                if (bs.PaletteIds.AsSpan().SequenceEqual(hs.PaletteIds) && bs.Blocks.AsSpan().SequenceEqual(hs.Blocks)) continue;
            }
            for (int i = 0; i < 4096; i++)
            {
                int before = bs != null ? StateAt(bs, i, air) : air;
                int after = hs != null ? StateAt(hs, i, air) : air;
                if (before == after) continue;
                list.Add(new BlockChange
                {
                    Dimension = dim,
                    X = chunkX * 16 + (i & 15),
                    Y = sy * 16 + ((i >> 8) & 15),
                    Z = chunkZ * 16 + ((i >> 4) & 15),
                    Before = before,
                    After = after,
                });
            }
        }

        // 方块实体：位置对齐比较规范化 NBT 字节
        Dictionary<long, byte[]> beBase = ExtractBlockEntities(baseChunk.Root);
        Dictionary<long, byte[]> beHead = ExtractBlockEntities(headChunk.Root);
        HashSet<long> keys = new HashSet<long>(beBase.Keys);
        foreach (long k in beHead.Keys) keys.Add(k);
        foreach (long k in keys)
        {
            beBase.TryGetValue(k, out byte[]? bb);
            beHead.TryGetValue(k, out byte[]? bh);
            if (BlockChange.ByteEq(bb, bh)) continue;
            int bx = UnpackX(k), by = UnpackY(k), bz = UnpackZ(k);
            BlockChange? hit = list.FirstOrDefault(c => c.X == bx && c.Y == by && c.Z == bz);
            if (hit == null)
            {
                int state = air;
                if (headChunk.Sections.TryGetValue(by >> 4, out SectionData? hs2))
                {
                    int idx = ((by & 15) << 8) | ((bz & 15) << 4) | (bx & 15);
                    state = StateAt(hs2, idx, air);
                }
                hit = new BlockChange { Dimension = dim, X = bx, Y = by, Z = bz, Before = state, After = state };
                list.Add(hit);
            }
            hit.BeBefore = bb;
            hit.BeAfter = bh;
        }

        return list.Count == 0 ? null : list;
    }

    /// <summary>读区块根下的 block_entities，按绝对坐标打包成 long 键。</summary>
    public static Dictionary<long, byte[]> ExtractBlockEntities(NbtCompound root)
    {
        Dictionary<long, byte[]> map = new Dictionary<long, byte[]>();
        NbtList? list = root.GetList("block_entities");
        if (list == null) return map;
        foreach (NbtTag t in list.Items)
        {
            if (t is not NbtCompound be) continue;
            int x = be.GetInt("x", int.MinValue);
            int y = be.GetInt("y", int.MinValue);
            int z = be.GetInt("z", int.MinValue);
            if (x == int.MinValue || y == int.MinValue || z == int.MinValue) continue;
            map[PackKey(x, y, z)] = NbtIo.Write(be);
        }
        return map;
    }

    /// <summary>section 里存的是 palette 下标，换成全局状态 id。</summary>
    private static int StateAt(SectionData s, int index, int air)
    {
        int pi = s.Blocks[index];
        return pi < s.PaletteIds.Length ? s.PaletteIds[pi] : air;
    }

    public static long PackKey(int x, int y, int z)
        => ((long)(x & 0x3FFFFFF) << 38) | ((long)(z & 0x3FFFFFF) << 12) | (long)(y & 0xFFF);

    public static int UnpackX(long k) => SignExtend((int)((k >> 38) & 0x3FFFFFF), 26);
    public static int UnpackZ(long k) => SignExtend((int)((k >> 12) & 0x3FFFFFF), 26);
    public static int UnpackY(long k) => SignExtend((int)(k & 0xFFF), 12);

    private static int SignExtend(int v, int bits) => (v & (1 << (bits - 1))) != 0 ? v - (1 << bits) : v;
}
