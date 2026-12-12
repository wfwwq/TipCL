// 实体 diff（26.3）：维度目录的 entities/*.mca 与 region 同格式，chunk NBT 里的 Entities 列表才是实体数据。
// 两步：① 并行读出每个有变化的区块的基线 / Head 实体表；② 按 UUID 全局配对。
//   同一只实体从 A 区块走到 B 区块（甚至穿过传送门）不再算「A 里消失 + B 里新增」：
//   只有位置类字段变化的移动是自然移动，直接计入两边的回滚目标（A 的 Before 去掉它、B 的 Before 留着它），
//   这样回滚 B 不会弄丢它、回滚 A 也不会复制出第二只；移动同时又有实质修改（被命名、换装备……）的，
//   A、B 两个区块通过 Links 绑在一起，聚类时必须落在同一个操作里。
// 基线里对应方块区块还没生成完（proto）或根本不存在的实体区块是新生成的（生成时刷的动物），不产生变化。
// 旧快照（format=0）没有实体文件，按空集处理：整个实体 diff 跳过，避免把旧世界里的实体全当成「本次新增」。
// 1.16 及更早实体存在方块区块的 Level.Entities 里：不比对、不回滚（写回端只写 entities/*.mca）；
// 方块回滚是在 Head 区块上改 section，Level.Entities 原样保留，所以不会被顺带改动。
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

    /// <summary>基线里对应方块区块不存在或未生成完、按新区块处理的实体区块数。</summary>
    public int NewChunks;

    /// <summary>跨区块（含跨维度）按 UUID 配上对的实体数。</summary>
    public int MovedEntities;

    /// <summary>必须放进同一个操作的区块对（实体走过去的同时又被实质修改）。</summary>
    public List<KeyValuePair<EntityChange, EntityChange>> Links = new List<KeyValuePair<EntityChange, EntityChange>>();

    /// <summary>涉及宠物（有主人）或命名生物的区块变化 → 这样的实体数。</summary>
    public Dictionary<EntityChange, int> PetCounts = new Dictionary<EntityChange, int>();

    /// <summary>基线清单格式太旧、没有实体文件：本次不比对。</summary>
    public bool SkippedLegacy;

    /// <summary>世界是 1.16 及更早的布局（实体存在方块区块里）：实体不比对、不回滚。</summary>
    public bool LegacyChunkEntities;

    /// <summary>整个实体区域文件读不出被跳过的个数 / 单个区块读不出的个数。</summary>
    public int SkippedRegions;
    public int SkippedChunks;

    public List<string> Warnings = new List<string>();

    /// <summary>被跳过的区块（「维度 x,z」）与区域文件（相对路径），给用户看的汇总用。</summary>
    public List<string> SkippedChunkIds = new List<string>();
    public List<string> SkippedRegionFiles = new List<string>();

    public bool Incomplete => SkippedRegions > 0 || SkippedChunks > 0;
}

public static class EntityDiff
{
    /// <summary>实体频繁移动时只有这些根字段会变，不算「玩家操作」。</summary>
    private static readonly string[] VolatileKeys =
    {
        "Pos", "Motion", "Rotation", "FallDistance", "fall_distance", "Air", "OnGround",
        "PortalCooldown", "fire", "Fire", "TicksFrozen", "HurtTime", "HurtByTimestamp",
        "AbsorptionAmount", "Age", "Glowing", "Brain", "WorldUUIDLeast", "WorldUUIDMost", "Dimension",
        "SleepingX", "SleepingY", "SleepingZ", "InLove", "LoveCause", "ForcedAge", "DeathTime",
    };

    /// <summary>一个有变化的实体区块（第一步的产物）。</summary>
    private sealed class ChunkDelta
    {
        public string Dim = Dimensions.Overworld;
        public int ChunkX;
        public int ChunkZ;
        public NbtList? BaseList;
        public NbtList? HeadList;
        public byte[]? BaseCanonical;
        public byte[]? HeadCanonical;
        public Dictionary<string, NbtCompound> Base = new Dictionary<string, NbtCompound>(StringComparer.Ordinal);
        public Dictionary<string, NbtCompound> Head = new Dictionary<string, NbtCompound>(StringComparer.Ordinal);

        /// <summary>基线里对应的方块区块不存在或未生成完：新区块，只参与 UUID 配对，不出变化。</summary>
        public bool IsNew;
    }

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
        if (relPaths.Count == 0 && baseManifest.DataVersion < LegacyChunkCodec.EntitiesSplitDataVersion)
        {
            // 20w45a 之前实体在区块里，这里没什么可比的（见文件头说明）。
            result.LegacyChunkEntities = true;
            return result;
        }

        ConcurrentBag<ChunkDelta> deltas = new ConcurrentBag<ChunkDelta>();
        ConcurrentQueue<string> warnings = new ConcurrentQueue<string>();
        ConcurrentQueue<string> skippedIds = new ConcurrentQueue<string>();
        ConcurrentQueue<string> skippedFiles = new ConcurrentQueue<string>();
        int compared = 0, skippedRegions = 0, skippedChunks = 0;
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
                if (baseExists && headExists && WorldDiff.SameContent(bf!, headPath) && WorldDiff.ExternalChunksUnchanged(baseManifest, rel, headWorldDir)) return;

                // codec：认不出坐标不再当 0,0（由下面的 catch 记成警告）；基线从快照打开，<sha>.mca 的坐标与 .mcc 按清单解析。
                if (!RegionFile.TryParseRegionName(Path.GetFileName(rel), out int rx, out int rz)) throw new InvalidDataException(I18nCore.Tr("区域文件名不是 r.X.Z.mca，认不出坐标：{path}").Replace("{path}", rel));
                using RegionFile? baseRegion = baseExists ? RegionFile.OpenSnapshot(store, baseManifest, rel) : null;
                using RegionFile? headRegion = headExists ? RegionFile.Open(headPath) : null;
                BaseBlockStatus? blocks = null;
                try
                {
                    for (int lz = 0; lz < 32; lz++)
                    {
                        for (int lx = 0; lx < 32; lx++)
                        {
                            int cx = rx * 32 + lx, cz = rz * 32 + lz;
                            try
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
                                ChunkDelta d = new ChunkDelta
                                {
                                    Dim = dim!, ChunkX = cx, ChunkZ = cz,
                                    BaseList = baseList, HeadList = headList,
                                    BaseCanonical = before, HeadCanonical = after,
                                    Base = Index(baseList, warnings, rel + " [" + cx + "," + cz + "] base"),
                                    Head = Index(headList, warnings, rel + " [" + cx + "," + cz + "] head"),
                                };
                                // 基线没有这个实体区块：可能只是当时没有实体，也可能区块当时还没生成完（proto 区块的实体存在
                                // 方块区块里，升成 full 时才搬到 entities/）。后者是生成时刷的生物，不是玩家做的。
                                if (!hasBase)
                                {
                                    blocks ??= new BaseBlockStatus(baseManifest, store, rel);
                                    d.IsNew = !blocks.IsFull(lx, lz);
                                }
                                deltas.Add(d);
                            }
                            catch (Exception ex)
                            {
                                Interlocked.Increment(ref skippedChunks);
                                skippedIds.Enqueue(WorldDiff.SkippedId(dim, cx, cz));
                                warnings.Enqueue(rel + " [" + cx + "," + cz + "]: " + ex.Message);
                            }
                        }
                    }
                }
                finally
                {
                    blocks?.Dispose();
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

        Pair(deltas.OrderBy(d => d.Dim, StringComparer.Ordinal).ThenBy(d => d.ChunkZ).ThenBy(d => d.ChunkX).ToList(), result);
        result.Changes = result.Changes
            .OrderBy(c => c.Dimension, StringComparer.Ordinal)
            .ThenBy(c => c.ChunkZ)
            .ThenBy(c => c.ChunkX)
            .ToList();
        result.ComparedChunks = compared;
        result.ChangedChunks = result.Changes.Count;
        result.NaturalChunks = result.Changes.Count(c => c.Natural);
        result.SkippedRegions = skippedRegions;
        result.SkippedChunks = skippedChunks;
        result.Warnings = warnings.OrderBy(w => w, StringComparer.Ordinal).ToList();
        result.SkippedChunkIds = skippedIds.Distinct(StringComparer.Ordinal).OrderBy(w => w, StringComparer.Ordinal).ToList();
        result.SkippedRegionFiles = skippedFiles.OrderBy(w => w, StringComparer.Ordinal).ToList();
        return result;
    }

    /// <summary>第二步：按 UUID 全局配对，算每个区块的增删改与回滚目标。</summary>
    private static void Pair(List<ChunkDelta> deltas, EntityDiffResult result)
    {
        // 只用真正的 UUID 配对：退化身份（类型+坐标）跨区块没有意义。
        Dictionary<string, (ChunkDelta D, NbtCompound E)> leftFrom = new Dictionary<string, (ChunkDelta, NbtCompound)>(StringComparer.Ordinal);
        Dictionary<string, (ChunkDelta D, NbtCompound E)> arrivedAt = new Dictionary<string, (ChunkDelta, NbtCompound)>(StringComparer.Ordinal);
        foreach (ChunkDelta d in deltas)
        {
            foreach (KeyValuePair<string, NbtCompound> kv in d.Base)
            {
                if (IsUuidIdentity(kv.Key) && !d.Head.ContainsKey(kv.Key)) leftFrom[kv.Key] = (d, kv.Value);
            }
            foreach (KeyValuePair<string, NbtCompound> kv in d.Head)
            {
                if (IsUuidIdentity(kv.Key) && !d.Base.ContainsKey(kv.Key)) arrivedAt[kv.Key] = (d, kv.Value);
            }
        }
        int moved = 0;
        foreach (string id in leftFrom.Keys)
        {
            if (arrivedAt.ContainsKey(id)) moved++;
        }
        result.MovedEntities = moved;

        Dictionary<ChunkDelta, EntityChange> made = new Dictionary<ChunkDelta, EntityChange>();
        List<KeyValuePair<ChunkDelta, ChunkDelta>> links = new List<KeyValuePair<ChunkDelta, ChunkDelta>>();
        foreach (ChunkDelta d in deltas)
        {
            if (d.IsNew)
            {
                result.NewChunks++;
                continue;
            }
            EntityChange change = new EntityChange { Dimension = d.Dim, ChunkX = d.ChunkX, ChunkZ = d.ChunkZ };
            NbtList target = new NbtList(NbtTagType.Compound);
            List<NbtCompound> touched = new List<NbtCompound>();
            List<NbtCompound> naturalTouched = new List<NbtCompound>();
            bool real = false;
            int natural = 0;
            int pets = 0;

            foreach (KeyValuePair<string, NbtCompound> kv in d.Base)
            {
                if (d.Head.TryGetValue(kv.Key, out NbtCompound? now))
                {
                    if (RawEq(kv.Value, now)) { target.Items.Add(kv.Value); continue; }
                    if (VolatileOnly(kv.Value, now) || IsLooseDrop(kv.Value))
                    {
                        // 自然走动：回滚目标用现在的样子，回滚这个区块时不把它拽回原位。
                        // 掉落物 / 经验球的数量变化（合并、被捡走一部分）同样按现在的样子：放回原数量就是复制。
                        target.Items.Add(now);
                        natural++;
                        naturalTouched.Add(now);
                        continue;
                    }
                    target.Items.Add(kv.Value);
                    change.Modified++;
                    touched.Add(now);
                    real = true;
                    if (IsPetOrNamed(kv.Value) || IsPetOrNamed(now)) pets++;
                    continue;
                }
                if (arrivedAt.TryGetValue(kv.Key, out (ChunkDelta D, NbtCompound E) dest))
                {
                    if (dest.D.IsNew || VolatileOnly(kv.Value, dest.E))
                    {
                        natural++; // 自然走出去了，它在别的区块的回滚目标里
                        naturalTouched.Add(kv.Value);
                        continue;
                    }
                    // 走过去又被改了：回滚要把原样放回这里、并从目的区块拿掉，两边必须一起回滚
                    target.Items.Add(kv.Value);
                    touched.Add(kv.Value);
                    real = true;
                    links.Add(new KeyValuePair<ChunkDelta, ChunkDelta>(d, dest.D));
                    if (IsPetOrNamed(kv.Value)) pets++;
                    continue;
                }
                if (IsTransientLoss(kv.Value))
                {
                    // 掉落物被捡起 / 消失、经验球被吸收、普通敌对生物自然消失或被打死：恢复它们就是复制物品 / 刷怪
                    // （背包、经验并不跟着回滚），按自然变化处理，回滚这个区块时不放回来。
                    natural++;
                    naturalTouched.Add(kv.Value);
                    continue;
                }
                target.Items.Add(kv.Value); // 真的没了（被杀 / 捡起）：回滚时恢复
                change.Removed++;
                touched.Add(kv.Value);
                real = true;
                if (IsPetOrNamed(kv.Value)) pets++;
            }
            foreach (KeyValuePair<string, NbtCompound> kv in d.Head)
            {
                if (d.Base.ContainsKey(kv.Key)) continue;
                if (leftFrom.TryGetValue(kv.Key, out (ChunkDelta D, NbtCompound E) src))
                {
                    if (src.D.IsNew || VolatileOnly(src.E, kv.Value))
                    {
                        target.Items.Add(kv.Value); // 自然走进来的：回滚这个区块时保留
                        natural++;
                        naturalTouched.Add(kv.Value);
                        continue;
                    }
                    change.Modified++; // 走进来又被改：算一次修改，回滚时从这里拿掉（来源区块会放回原样）
                    touched.Add(kv.Value);
                    real = true;
                    if (IsPetOrNamed(kv.Value) || IsPetOrNamed(src.E)) pets++;
                    continue;
                }
                if (d.IsNew) continue;
                if (IsNaturalHostile(kv.Value))
                {
                    // 自然刷出来的怪：回滚这个区块时保留（不当成玩家做的）
                    target.Items.Add(kv.Value);
                    natural++;
                    naturalTouched.Add(kv.Value);
                    continue;
                }
                change.Added++;
                touched.Add(kv.Value);
                real = true;
                if (IsPetOrNamed(kv.Value)) pets++;
            }

            if (real)
            {
                change.Before = CanonicalEntities(target);
                change.After = d.HeadCanonical;
                change.Natural = false;
                if (EntityChange.ByteEq(change.Before, change.After) && change.EntityCount == 0) continue;
            }
            else
            {
                // 只有自然走动：留档备查（原始前后），不参与操作
                change.Before = d.BaseCanonical;
                change.After = d.HeadCanonical;
                change.Modified = Math.Max(1, natural);
                change.Natural = true;
                touched = naturalTouched;
            }
            change.TopType = DominantType(touched);
            Bounds(touched, d.ChunkX, d.ChunkZ, change);
            made[d] = change;
            if (pets > 0) result.PetCounts[change] = pets;
            result.Changes.Add(change);
        }

        HashSet<(EntityChange, EntityChange)> seen = new HashSet<(EntityChange, EntityChange)>();
        foreach (KeyValuePair<ChunkDelta, ChunkDelta> link in links)
        {
            if (!made.TryGetValue(link.Key, out EntityChange? a) || !made.TryGetValue(link.Value, out EntityChange? b)) continue;
            if (ReferenceEquals(a, b) || !seen.Add((a, b))) continue;
            result.Links.Add(new KeyValuePair<EntityChange, EntityChange>(a, b));
        }
    }

    private static bool IsUuidIdentity(string identity) => identity.StartsWith("u:", StringComparison.Ordinal) || identity.StartsWith("l:", StringComparison.Ordinal);

    /// <summary>宠物（有主人）或被命名的生物。</summary>
    public static bool IsPetOrNamed(NbtCompound entity)
    {
        if (entity == null) return false;
        if (entity.Get("Owner") != null || entity.Get("OwnerUUID") is NbtString { Value.Length: > 0 }) return true;
        if (entity.Get("OwnerUUIDMost") != null) return true;
        return entity.Get("CustomName") is NbtString { Value.Length: > 0 };
    }

    /// <summary>
    /// 地上的掉落物、经验球与飞行中的弹射物 / 临时实体：会自己消失、被捡起、合并，恢复它们就是复制。
    /// </summary>
    public static bool IsLooseDrop(NbtCompound entity)
        => entity != null && IsLooseDropId(entity.GetString("id"));

    public static bool IsLooseDropId(string? id)
    {
        switch (Bare(id ?? ""))
        {
            case "item":
            case "experience_orb":
            case "xp_orb":
            case "arrow":
            case "spectral_arrow":
            case "snowball":
            case "egg":
            case "ender_pearl":
            case "potion":
            case "experience_bottle":
            case "fireball":
            case "small_fireball":
            case "dragon_fireball":
            case "wither_skull":
            case "firework_rocket":
            case "tnt":
            case "falling_block":
            case "area_effect_cloud":
            case "lightning_bolt":
            case "shulker_bullet":
            case "llama_spit":
            case "wind_charge":
            case "breeze_wind_charge":
                return true;
            default:
                return false;
        }
    }

    private static readonly HashSet<string> HostileTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "zombie", "husk", "drowned", "zombie_villager", "skeleton", "stray", "bogged", "wither_skeleton",
        "creeper", "spider", "cave_spider", "enderman", "endermite", "silverfish", "witch", "slime", "magma_cube",
        "phantom", "blaze", "ghast", "guardian", "pillager", "vindicator", "evoker", "vex", "ravager",
        "hoglin", "zoglin", "piglin_brute", "breeze", "zombified_piglin",
    };

    /// <summary>不是宠物 / 命名、也没被标成常驻（PersistenceRequired）的普通敌对生物：会自然刷出与消失。</summary>
    public static bool IsNaturalHostile(NbtCompound entity)
    {
        if (entity == null || IsPetOrNamed(entity)) return false;
        if (!HostileTypes.Contains(Bare(entity.GetString("id")))) return false;
        return !(entity.Get("PersistenceRequired") is NbtByte { Value: not 0 });
    }

    /// <summary>「消失」按自然变化处理的实体：掉落物 / 经验球 / 弹射物、普通敌对生物。</summary>
    public static bool IsTransientLoss(NbtCompound entity)
        => entity != null && !IsPetOrNamed(entity) && (IsLooseDrop(entity) || IsNaturalHostile(entity));

    private static string Bare(string id)
    {
        string s = id ?? "";
        return s.StartsWith("minecraft:", StringComparison.Ordinal) ? s.Substring("minecraft:".Length) : s;
    }

    /// <summary>基线里与实体区域同名的方块区域：只用来问「这个区块当时生成完了没有」。</summary>
    private sealed class BaseBlockStatus : IDisposable
    {
        private readonly RegionFile? _region;
        private readonly bool _missing;

        public BaseBlockStatus(SnapshotManifest manifest, SnapshotStore store, string entityRel)
        {
            string rel = entityRel.Replace('\\', '/');
            int slash = rel.LastIndexOf('/');
            string dir = rel.Substring(0, slash);
            string blockRel = dir.Substring(0, dir.Length - "entities".Length) + "region/" + rel.Substring(slash + 1);
            if (!manifest.Files.TryGetValue(blockRel, out SnapshotFile? f) || f.Sha.Length == 0)
            {
                _missing = true; // 基线里连方块区域都没有：整片都是新生成的
                return;
            }
            string path = store.ResolveObjectPath(f.Sha);
            try
            {
                // 对象文件名是 <sha>.mca：按清单路径解出坐标，外置区块 .mcc 也按清单找对象（直接 Open 会认不出坐标、读不到外置区块）
                _region = File.Exists(path) ? RegionFile.OpenSnapshot(store, manifest, blockRel) : null;
            }
            catch (Exception)
            {
                _region = null; // 读不出来就当作完整区块：宁可多报变化，也不自作主当作新生成
            }
        }

        public bool IsFull(int lx, int lz)
        {
            if (_missing) return false;
            if (_region == null) return true;
            try
            {
                if (!_region.HasChunk(lx, lz)) return false;
                byte[]? raw = _region.ReadChunkRaw(lx, lz);
                if (raw == null) return true;
                return WorldDiff.IsFullChunkRoot((NbtCompound)NbtIo.Read(raw));
            }
            catch (Exception)
            {
                return true;
            }
        }

        public void Dispose() => _region?.Dispose();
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

    /// <summary>
    /// 实体身份 → 实体。同一个 UUID 出现两次（损坏 / 复制实体的模组）时不再让后者覆盖前者：
    /// 后来的加后缀单独保留（回滚目标里两只都在），并记一条警告。
    /// </summary>
    private static Dictionary<string, NbtCompound> Index(NbtList? list, ConcurrentQueue<string>? warnings = null, string where = "")
    {
        Dictionary<string, NbtCompound> map = new Dictionary<string, NbtCompound>(StringComparer.Ordinal);
        if (list == null) return map;
        foreach (NbtTag tag in list.Items)
        {
            if (tag is not NbtCompound entity) continue;
            string key = IdentityOf(entity);
            if (map.ContainsKey(key))
            {
                warnings?.Enqueue(where + ": duplicate entity identity " + key); // i18n:ignore(日志)
                int n = 2;
                while (map.ContainsKey(key + "#" + n)) n++;
                key = key + "#" + n;
            }
            map[key] = entity;
        }
        return map;
    }

    /// <summary>UUID 优先；没有 UUID 的实体退到「类型 + 坐标」，至少不会把不同实体互相配对。</summary>
    public static string IdentityOf(NbtCompound entity)
    {
        int[]? uuid = entity.GetIntArray("UUID");
        if (uuid != null && uuid.Length >= 4) return "u:" + string.Join(",", uuid);
        // 1.15 及更早：UUIDMost / UUIDLeast 是两个 TAG_Long（以前这里按 long 数组读，永远读不到）
        if (entity.Get("UUIDMost") is NbtLong most && entity.Get("UUIDLeast") is NbtLong least)
            return "l:" + most.Value.ToString("x16") + least.Value.ToString("x16");
        long[]? mostArr = entity.GetLongArray("UUIDMost");
        long[]? leastArr = entity.GetLongArray("UUIDLeast");
        if (mostArr != null && leastArr != null && mostArr.Length > 0 && leastArr.Length > 0)
            return "l:" + mostArr[0].ToString("x16") + leastArr[0].ToString("x16");
        string id = entity.GetString("id");
        double x = 0, y = 0, z = 0;
        if (entity.Get("Pos") is NbtList pos && pos.Count >= 3)
        {
            x = NumberAt(pos, 0);
            y = NumberAt(pos, 1);
            z = NumberAt(pos, 2);
        }
        return id + "@" + Math.Round(x, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "," + Math.Round(y, 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "," + Math.Round(z, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool RawEq(NbtCompound a, NbtCompound b)
        => NbtIo.Write(a).AsSpan().SequenceEqual(NbtIo.Write(b));

    /// <summary>去掉易变字段后是否完全一致（语义比较，不看键顺序）。</summary>
    private static bool VolatileOnly(NbtCompound a, NbtCompound b)
    {
        NbtCompound ca = (NbtCompound)a.Clone();
        NbtCompound cb = (NbtCompound)b.Clone();
        foreach (string key in VolatileKeys)
        {
            ca.Remove(key);
            cb.Remove(key);
        }
        return BlockEntityNoise.SemanticEqual(ca, cb);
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

    /// <summary>entities/r.x.z.mca（含 DIM-1/、DIM&lt;n&gt;/ 与 dimensions/&lt;ns&gt;/&lt;path…&gt;/ 布局）。</summary>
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
