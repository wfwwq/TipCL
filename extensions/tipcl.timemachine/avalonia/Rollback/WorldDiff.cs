// 方块级 diff（§7）：Base 快照 vs 当前世界。
// 只比较「两边都存在、且两边都已生成完（full）的区块」：只在新世界一侧出现、或基线里还是半成品（proto）的区块
// 都算新生成，不参与回滚 —— 否则边缘区块补完生成（树 / 矿 / 村庄）会被当成「建造」，回滚时被挖掉。
// 基线与 Head 的区块存储格式不同（数字 ID ↔ 扁平化，游戏升级过）时方块名不可比，整块跳过并记录；
// 同格式但 DataVersion 不同的区块记进 UpgradedChunks，调用方据此把相关操作标成「版本不一致」。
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

    /// <summary>基线里还没生成完（非 full）、本次按新区块处理的区块数（已计入 <see cref="NewChunks"/>）。</summary>
    public int ProtoChunks;

    /// <summary>基线已生成完、Head 里却不是 full（被重置 / 降级）、没有比对的区块数。</summary>
    public int HeadProtoChunks;

    /// <summary>上面两类区块（「维度 x,z」，最多记 50 个），给用户看的汇总用。</summary>
    public List<string> ProtoChunkIds = new List<string>();

    /// <summary>整个区域文件打不开 / 读不出、被跳过的个数（这些地方的变化没有列出）。</summary>
    public int SkippedRegions;

    /// <summary>单个区块读不出 / 解不开、被跳过的个数。</summary>
    public int SkippedChunks;

    /// <summary>基线与 Head 存储格式不同（数字 ID ↔ 扁平化）、无法逐格比较而跳过的区块数。</summary>
    public int FormatChangedChunks;

    /// <summary>本次会话里被新版游戏升级过（区块 DataVersion 不同）的区块，键见 <see cref="WorldDiff.ChunkId"/>。</summary>
    public HashSet<string> UpgradedChunks = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>区块升级带来、已标成自然变化的条数（1.18 补的 y&lt;0 地层、版本改名）。</summary>
    public int UpgradeNaturalChanges;

    /// <summary>技术细节（路径 + 异常信息），写日志用；给用户看的汇总由调用方按上面的计数生成。</summary>
    public List<string> Warnings = new List<string>();

    /// <summary>被跳过的区块（「维度 x,z」）与区域文件（相对路径），给用户看的汇总用。</summary>
    public List<string> SkippedChunkIds = new List<string>();
    public List<string> SkippedRegionFiles = new List<string>();

    public bool Incomplete => SkippedRegions > 0 || SkippedChunks > 0;
}

public static class WorldDiff
{
    /// <summary>版本升级时游戏自己改的方块名（旧 → 新）。只在区块确实被升级过时才按自然变化处理。</summary>
    private static readonly Dictionary<string, string> UpgradeRenames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["minecraft:grass"] = "minecraft:short_grass",       // 1.20.3
        ["minecraft:grass_path"] = "minecraft:dirt_path",    // 1.17
        ["minecraft:chain"] = "minecraft:iron_chain",        // 1.21.9
        ["minecraft:cauldron"] = "minecraft:water_cauldron", // 1.17：有水的炼药锅拆成独立方块
        ["minecraft:sign"] = "minecraft:oak_sign",           // 1.14
        ["minecraft:wall_sign"] = "minecraft:oak_wall_sign", // 1.14
        ["minecraft:stone_slab"] = "minecraft:smooth_stone_slab", // 1.14
    };

    public static DiffResult Diff(SnapshotManifest baseManifest, SnapshotStore store, string headWorldDir,
        BlockStateTable table, Action<string>? log = null, CancellationToken ct = default)
    {
        DiffResult result = new DiffResult();
        ConcurrentBag<BlockChange> changes = new ConcurrentBag<BlockChange>();
        ConcurrentQueue<string> warnings = new ConcurrentQueue<string>();
        ConcurrentQueue<string> skippedIds = new ConcurrentQueue<string>();
        ConcurrentQueue<string> skippedFiles = new ConcurrentQueue<string>();
        ConcurrentDictionary<string, byte> upgraded = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        ConcurrentQueue<string> protoIds = new ConcurrentQueue<string>();
        int newChunks = 0, deletedChunks = 0, compared = 0, changedChunks = 0, headProto = 0;
        int protoChunks = 0, skippedRegions = 0, skippedChunks = 0, formatChanged = 0, upgradeNatural = 0;

        // region 相对路径：基线清单里的 + 当前世界里的（后者是新生成的文件）
        SortedSet<string> relPaths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string rel in baseManifest.Files.Keys)
        {
            if (rel.EndsWith(".mca", StringComparison.OrdinalIgnoreCase) && DimensionOfRegion(rel) != null) relPaths.Add(rel);
        }
        foreach (string rel in SnapshotStore.EnumerateWorldFiles(headWorldDir))
        {
            if (rel.EndsWith(".mca", StringComparison.OrdinalIgnoreCase) && DimensionOfRegion(rel) != null) relPaths.Add(rel);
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
                if (baseExists && headExists && SameContent(bf!, headPath) && ExternalChunksUnchanged(baseManifest, rel, headWorldDir)) return;

                string? dim = DimensionOfRegion(rel);
                if (dim == null) return;
                // codec：认不出坐标不再当 0,0（由下面的 catch 记成警告）；基线从快照打开，<sha>.mca 的坐标与 .mcc 按清单解析。
                if (!RegionFile.TryParseRegionName(Path.GetFileName(rel), out int rx, out int rz)) throw new InvalidDataException(I18nCore.Tr("区域文件名不是 r.X.Z.mca，认不出坐标：{path}").Replace("{path}", rel));

                using RegionFile? baseRegion = baseExists ? RegionFile.OpenSnapshot(store, baseManifest, rel) : null;
                using RegionFile? headRegion = headExists ? RegionFile.Open(headPath) : null;

                for (int lz = 0; lz < 32; lz++)
                {
                    for (int lx = 0; lx < 32; lx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        int chunkX = rx * 32 + lx;
                        int chunkZ = rz * 32 + lz;
                        // 一个坏区块（崩溃时半写、扇区越界……）只跳过它自己：以前异常会让整个 region 的比对作废。
                        try
                        {
                            bool hasBase = baseRegion != null && baseRegion.HasChunk(lx, lz);
                            bool hasHead = headRegion != null && headRegion.HasChunk(lx, lz);
                            if (!hasBase && !hasHead) continue;
                            if (!hasBase && hasHead) { Interlocked.Increment(ref newChunks); continue; }
                            if (hasBase && !hasHead) { Interlocked.Increment(ref deletedChunks); continue; }
                            byte[]? baseRaw = baseRegion!.ReadChunkRaw(lx, lz);
                            byte[]? headRaw = headRegion!.ReadChunkRaw(lx, lz);
                            if (baseRaw == null || headRaw == null)
                            {
                                Interlocked.Increment(ref skippedChunks);
                                skippedIds.Enqueue(SkippedId(dim, chunkX, chunkZ));
                                warnings.Enqueue(rel + " [" + chunkX + "," + chunkZ + "]: " + (baseRaw == null ? "base" : "head") + " chunk unreadable");
                                continue;
                            }
                            if (baseRaw.AsSpan().SequenceEqual(headRaw)) { Interlocked.Increment(ref compared); continue; }

                            DecodedChunk baseChunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(baseRaw), table);
                            DecodedChunk headChunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(headRaw), table);
                            // 基线里还是半成品：这次是游戏把它生成完了，按新区块处理（不产生方块变化）。
                            if (!IsFullStatus(baseChunk.Status))
                            {
                                Interlocked.Increment(ref newChunks);
                                Interlocked.Increment(ref protoChunks);
                                protoIds.Enqueue(SkippedId(dim, chunkX, chunkZ));
                                continue;
                            }
                            if (!IsFullStatus(headChunk.Status))
                            {
                                Interlocked.Increment(ref headProto);
                                protoIds.Enqueue(SkippedId(dim, chunkX, chunkZ));
                                continue;
                            }
                            Interlocked.Increment(ref compared);
                            if ((baseChunk.Format == ChunkFormat.Numeric) != (headChunk.Format == ChunkFormat.Numeric))
                            {
                                // 数字 ID 与扁平化名字不可比：硬比会把整块当成变化，回滚还会写回旧格式的名字。
                                Interlocked.Increment(ref formatChanged);
                                upgraded[ChunkId(dim, chunkX, chunkZ)] = 0;
                                continue;
                            }
                            bool chunkUpgraded = baseChunk.DataVersion > 0 && headChunk.DataVersion > 0 && baseChunk.DataVersion != headChunk.DataVersion;
                            if (chunkUpgraded) upgraded[ChunkId(dim, chunkX, chunkZ)] = 0;

                            List<BlockChange>? found = CompareChunk(baseChunk, headChunk, dim, chunkX, chunkZ, table, chunkUpgraded, out int naturalHere);
                            if (naturalHere > 0) Interlocked.Add(ref upgradeNatural, naturalHere);
                            if (found == null) continue;
                            Interlocked.Increment(ref changedChunks);
                            foreach (BlockChange c in found) changes.Add(c);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref skippedChunks);
                                skippedIds.Enqueue(SkippedId(dim, chunkX, chunkZ));
                            warnings.Enqueue(rel + " [" + chunkX + "," + chunkZ + "]: " + ex.Message);
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref skippedRegions);
                skippedFiles.Enqueue(rel);
                warnings.Enqueue(rel + ": " + ex.Message);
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
        result.ProtoChunks = protoChunks;
        result.HeadProtoChunks = headProto;
        result.ProtoChunkIds = protoIds.Distinct(StringComparer.Ordinal).OrderBy(w => w, StringComparer.Ordinal).Take(50).ToList();
        result.SkippedRegions = skippedRegions;
        result.SkippedChunks = skippedChunks;
        result.FormatChangedChunks = formatChanged;
        result.UpgradeNaturalChanges = upgradeNatural;
        foreach (string key in upgraded.Keys) result.UpgradedChunks.Add(key);
        result.Warnings = warnings.OrderBy(w => w, StringComparer.Ordinal).ToList();
        result.SkippedChunkIds = skippedIds.Distinct(StringComparer.Ordinal).OrderBy(w => w, StringComparer.Ordinal).ToList();
        result.SkippedRegionFiles = skippedFiles.OrderBy(w => w, StringComparer.Ordinal).ToList();
        log?.Invoke($"diff: {compared} 个区块比对，{changedChunks} 个有变化，{result.Changes.Count} 个方块变化，新生成 {newChunks} 个区块（其中基线未生成完 {protoChunks} 个），跳过 {skippedRegions} 个区域 / {skippedChunks} 个区块"); // i18n:ignore(日志)
        return result;
    }

    /// <summary>清单里已有 sha：大小不同直接判不同，大小相同只算 Head 一侧的哈希（基线对象是内容寻址的，不重算）。</summary>
    public static bool SameContent(SnapshotFile baseFile, string headPath)
    {
        try
        {
            if (baseFile == null || baseFile.Sha.Length == 0) return false;
            if (baseFile.Size > 0 && new FileInfo(headPath).Length != baseFile.Size) return false;
            return string.Equals(SnapshotStore.Sha256File(headPath), baseFile.Sha, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false; // 哈希失败就老老实实逐区块比
        }
    }

    /// <summary>
    /// 区域文件（.mca）之外，属于它的外置区块（同目录 c.&lt;x&gt;.&lt;z&gt;.mcc，x&gt;&gt;5 / z&gt;&gt;5 落在这个区域）是否也都没变。
    /// 只有外置区块变了时主文件可能逐字节相同，不看 .mcc 会把整个区域当成没变。
    /// </summary>
    public static bool ExternalChunksUnchanged(SnapshotManifest baseManifest, string regionRel, string headWorldDir)
    {
        try
        {
            string rel = (regionRel ?? "").Replace('\\', '/');
            int slash = rel.LastIndexOf('/');
            string dir = slash < 0 ? "" : rel.Substring(0, slash);
            // 认不出坐标就当「可能变了」（宁可多比一次，也不当成 0,0 去比别的区域的 .mcc）
            if (!RegionFile.TryParseRegionName(rel.Substring(slash + 1), out int rx, out int rz)) return false;
            string prefix = dir.Length == 0 ? "" : dir + "/";

            Dictionary<string, SnapshotFile> baseExt = new Dictionary<string, SnapshotFile>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, SnapshotFile> kv in baseManifest.Files)
            {
                string k = kv.Key.Replace('\\', '/');
                if (!k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string name = k.Substring(prefix.Length);
                if (name.IndexOf('/') >= 0 || !BelongsTo(name, rx, rz)) continue;
                baseExt[name] = kv.Value;
            }
            HashSet<string> headExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string headDir = Path.Combine(headWorldDir, dir.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(headDir))
            {
                foreach (string f in Directory.EnumerateFiles(headDir, "c.*.mcc"))
                {
                    string name = Path.GetFileName(f);
                    if (BelongsTo(name, rx, rz)) headExt.Add(name);
                }
            }
            if (baseExt.Count != headExt.Count) return false;
            foreach (KeyValuePair<string, SnapshotFile> kv in baseExt)
            {
                if (!headExt.Contains(kv.Key)) return false;
                if (!SameContent(kv.Value, Path.Combine(headDir, kv.Key))) return false;
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>c.&lt;x&gt;.&lt;z&gt;.mcc 是否属于区域 (rx, rz)。</summary>
    private static bool BelongsTo(string fileName, int rx, int rz)
    {
        if (!fileName.StartsWith("c.", StringComparison.OrdinalIgnoreCase) || !fileName.EndsWith(".mcc", StringComparison.OrdinalIgnoreCase)) return false;
        string[] parts = fileName.Split('.');
        if (parts.Length != 4) return false;
        if (!int.TryParse(parts[1], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int cx)) return false;
        if (!int.TryParse(parts[2], System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int cz)) return false;
        return (cx >> 5) == rx && (cz >> 5) == rz;
    }

    /// <summary>方块 region 相对路径→维度；region/、DIM-1/region/、DIM7/region/、dimensions/ns/a/b/region/ 都认。</summary>
    public static string? DimensionOfRegion(string rel)
    {
        string r = (rel ?? "").Replace('\\', '/');
        string dirPart = r.Contains('/') ? r.Substring(0, r.LastIndexOf('/')) : "";
        if (dirPart == "region") dirPart = "";
        else if (dirPart.EndsWith("/region", StringComparison.Ordinal)) dirPart = dirPart.Substring(0, dirPart.Length - "/region".Length);
        else return null; // 不在 region/ 里的 .mca（poi/ 等）不是方块区域
        return Dimensions.FromDir(dirPart);
    }

    /// <summary>区块生成状态是不是「已完整生成」。各版本写法：1.20.5+ minecraft:full、1.14–1.20.4 full、
    /// 1.13 postprocessed / fullchunk；1.12 及更早由 LegacyChunkCodec 按 TerrainPopulated 归一成 minecraft:full。</summary>
    public static bool IsFullStatus(string? status)
    {
        string s = status ?? "";
        if (s.StartsWith("minecraft:", StringComparison.Ordinal)) s = s.Substring("minecraft:".Length);
        return s == "full" || s == "postprocessed" || s == "fullchunk";
    }

    /// <summary>只看区块 NBT 根判断是否已完整生成（不解 section，给 EntityDiff 用）。</summary>
    public static bool IsFullChunkRoot(NbtCompound root)
    {
        if (root == null) return false;
        NbtCompound? level = LegacyChunkCodec.IsLegacy(root) ? root.GetCompound("Level") : null;
        if (level == null) return IsFullStatus(root.GetString("Status"));
        bool flattened = root.GetInt("DataVersion", 0) >= LegacyChunkCodec.FlatteningDataVersion || level.Get("Status") is NbtString;
        return IsFullStatus(LegacyChunkCodec.NormalizeStatus(level, flattened));
    }

    public static string ChunkId(string dim, int chunkX, int chunkZ) => dim + "|" + chunkX + "|" + chunkZ;

    /// <summary>给用户看的区块标识：「minecraft:overworld 区块 3,-2」。</summary>
    public static string SkippedId(string? dim, int chunkX, int chunkZ) => (dim ?? Dimensions.Overworld) + " " + chunkX + "," + chunkZ;


    /// <summary>两个区块的方块与方块实体差异；无差异返回 null。</summary>
    private static List<BlockChange>? CompareChunk(DecodedChunk baseChunk, DecodedChunk headChunk, string dim, int chunkX, int chunkZ,
        BlockStateTable table, bool chunkUpgraded, out int upgradeNatural)
    {
        upgradeNatural = 0;
        List<BlockChange> list = new List<BlockChange>();
        Dictionary<long, BlockChange> byPos = new Dictionary<long, BlockChange>();
        int air = table.Air;
        // 1.17 → 1.18 升级时游戏会给老区块补 y<0 的地层：基线没有这些 section，不是玩家放的。
        bool belowZeroRetrogen = chunkUpgraded && baseChunk.DataVersion < LegacyChunkCodec.ModernDataVersion
            && headChunk.DataVersion >= LegacyChunkCodec.ModernDataVersion;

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
            bool retrogen = belowZeroRetrogen && sy < 0;
            for (int i = 0; i < 4096; i++)
            {
                int before = bs != null ? StateAt(bs, i, air) : air;
                int after = hs != null ? StateAt(hs, i, air) : air;
                if (before == after) continue;
                BlockChange c = new BlockChange
                {
                    Dimension = dim,
                    X = chunkX * 16 + (i & 15),
                    Y = sy * 16 + ((i >> 8) & 15),
                    Z = chunkZ * 16 + ((i >> 4) & 15),
                    Before = before,
                    After = after,
                };
                if (retrogen || (chunkUpgraded && IsUpgradeRename(table, before, after)))
                {
                    c.Natural = true;
                    upgradeNatural++;
                }
                list.Add(c);
                byPos[PackKey(c.X, c.Y, c.Z)] = c;
            }
        }

        // 方块实体：位置对齐，先比规范化 NBT 字节，不同再做语义比较（键顺序 / keepPacked 不算变化）
        Dictionary<long, byte[]> beBase = ExtractBlockEntities(baseChunk.Root);
        Dictionary<long, byte[]> beHead = ExtractBlockEntities(headChunk.Root);
        HashSet<long> keys = new HashSet<long>(beBase.Keys);
        foreach (long k in beHead.Keys) keys.Add(k);
        foreach (long k in keys)
        {
            beBase.TryGetValue(k, out byte[]? bb);
            beHead.TryGetValue(k, out byte[]? bh);
            if (BlockChange.ByteEq(bb, bh)) continue;
            if (bb != null && bh != null && BlockEntityNoise.SemanticallyEqual(bb, bh)) continue;
            int bx = UnpackX(k), by = UnpackY(k), bz = UnpackZ(k);
            if (!byPos.TryGetValue(k, out BlockChange? hit))
            {
                int state = air;
                if (headChunk.Sections.TryGetValue(by >> 4, out SectionData? hs2))
                {
                    int idx = ((by & 15) << 8) | ((bz & 15) << 4) | (bx & 15);
                    state = StateAt(hs2, idx, air);
                }
                hit = new BlockChange { Dimension = dim, X = bx, Y = by, Z = bz, Before = state, After = state };
                list.Add(hit);
                byPos[k] = hit;
            }
            hit.BeBefore = bb;
            hit.BeAfter = bh;
        }

        return list.Count == 0 ? null : list;
    }

    private static bool IsUpgradeRename(BlockStateTable table, int before, int after)
    {
        string bn = table.NameOf(before);
        return UpgradeRenames.TryGetValue(bn, out string? renamed) && string.Equals(renamed, table.NameOf(after), StringComparison.Ordinal);
    }

    /// <summary>读区块根下的 block_entities，按绝对坐标打包成 long 键。</summary>
    public static Dictionary<long, byte[]> ExtractBlockEntities(NbtCompound root)
    {
        Dictionary<long, byte[]> map = new Dictionary<long, byte[]>();
        // 1.18+ 在根级 block_entities，1.17 及更早在 Level.TileEntities
        NbtList? list = LegacyChunkCodec.BlockEntityList(root);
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
