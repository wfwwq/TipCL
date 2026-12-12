// 时光机（§11.1）：回滚计划 —— 三方比对 Head / Before / After。
// 只读 Head，不写盘；Applier 拿 PlannedWrite 列表去写，UI 读 Conflicts 提示「哪些地方后来又被改过」。
//
// 规划前先把所选的全部变化按位置合并成「净变化」（FINDINGS A1）：
//   同一格（维度,x,y,z）/ 同一实体区块（维度,cx,cz）/ 同一玩家文件（相对路径）被多条记录改过时，
//   Before 取最早一条、After 取最晚一条，再拿合并结果和 Head 做三方比对。
//   否则「石头→空气、空气→火把」两条逐条比对：第 1 条 Head=火把 判冲突，第 2 条写回空气 → 回滚停在中间状态。
// 顺序：会话按开始时间从早到晚；同一会话内按 Seq、再 TimeMs、再原始顺序。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>按位置合并后的净变化（见 <see cref="RollbackPlanner.MergeNet"/>）。</summary>
public sealed class NetChangeSet
{
    public List<BlockChange> Blocks = new List<BlockChange>();
    public List<EntityChange> Entities = new List<EntityChange>();
    public List<PlayerDataChange> Files = new List<PlayerDataChange>();

    /// <summary>被不止一条记录改过、合并成一条的位置数（方块格 + 实体区块 + 文件）。</summary>
    public int Overlaps;

    /// <summary>合并后首尾相同（改了又改回去）、直接丢弃的位置数。</summary>
    public int Cancelled;

    /// <summary>相对路径不合法（不在 level.dat / playerdata / advancements / stats 下或想跳出世界目录）、被拒绝的玩家文件数。</summary>
    public int RejectedFiles;

    /// <summary>
    /// 来自不允许 force 的批次（<see cref="RollbackPlanner.ChangeBatch.ForceAllowed"/> = false，即日志不完整的会话，
    /// 见 SourceSelector.ForceAllowed）的位置：force 模式下这些位置仍按 skip 处理。
    /// </summary>
    public HashSet<(string, int, int, int)> NoForceBlocks = new HashSet<(string, int, int, int)>();
    public HashSet<(string, int, int)> NoForceEntities = new HashSet<(string, int, int)>();
    public HashSet<string> NoForceFiles = new HashSet<string>(StringComparer.Ordinal);
}

public static class RollbackPlanner
{
    /// <summary>
    /// 生成回滚计划。
    /// <paramref name="conflictMode"/> 为 "force" 时冲突也写（覆盖玩家后来的改动）；
    /// 其余值一律按 "skip" 处理。<paramref name="maxConflicts"/> 是收集上限，到了就停，
    /// 已收集的写入与冲突照样返回，不抛异常。
    /// 输入视为同一个会话：同一格的多条记录先按 Seq / TimeMs / 原始顺序合并成净变化再比对。
    /// </summary>
    public static RollbackPlan Plan(IEnumerable<BlockChange> changes, IBlockReader head,
        string conflictMode = "skip", int maxConflicts = 5000)
        => Plan(changes, null, null, head, null, null, conflictMode, maxConflicts);

    /// <summary>
    /// 方块 + 实体 + 玩家数据一起做三方比对。实体只比 Entities 列表，玩家数据只比文件 sha：
    /// 后两者都按「Head 是 after → 写；Head 是 before → 已是目标；否则冲突」处理。
    /// 输入视为同一个会话（会先合并成净变化）；跨会话请用 <see cref="MergeNet"/> 或 RollbackService.PreviewSelection。
    /// </summary>
    public static RollbackPlan Plan(IEnumerable<BlockChange>? changes, IEnumerable<EntityChange>? entityChanges,
        IEnumerable<PlayerDataChange>? fileChanges, IBlockReader? head, IEntityReader? entityHead, SnapshotStore? store,
        string conflictMode = "skip", int maxConflicts = 5000)
    {
        NetChangeSet net = MergeNet(new[]
        {
            new ChangeBatch
            {
                Blocks = changes,
                Entities = entityChanges,
                Files = fileChanges,
            },
        });
        return PlanNet(net, head, entityHead, store, conflictMode, maxConflicts);
    }

    /// <summary>对已经合并好的净变化做三方比对（RollbackService.PreviewSelection 走这里）。</summary>
    public static RollbackPlan PlanNet(NetChangeSet net, IBlockReader? head, IEntityReader? entityHead, SnapshotStore? store,
        string conflictMode = "skip", int maxConflicts = 5000)
    {
        RollbackPlan plan = new RollbackPlan { ConflictMode = NormalizeMode(conflictMode) };
        bool force = plan.ConflictMode == "force";
        int limit = Math.Max(0, maxConflicts);
        HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks = new HashSet<(string, int, int)>();

        PlanBlocks(plan, net?.Blocks, head, force, limit, chunks, net?.NoForceBlocks);
        PlanEntities(plan, net?.Entities, entityHead, force, limit, chunks, net?.NoForceEntities);
        PlanFiles(plan, net?.Files, store, force, limit, net?.NoForceFiles);
        plan.AffectedChunks = chunks.Count;
        if (plan.ForceRefused > 0)
        {
            plan.Notes.Add(I18nCore.Tr("{n} 处改动来自日志不完整的会话，不允许强制覆盖，已按跳过处理（仍列在冲突里）")
                .Replace("{n}", plan.ForceRefused.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        return plan;
    }

    // ───────────────────────────── 净变化合并 ─────────────────────────────

    /// <summary>一个会话（或一批同源记录）的变化；会话之间的先后由调用方按开始时间排好。</summary>
    public sealed class ChangeBatch
    {
        public IEnumerable<BlockChange>? Blocks;
        public IEnumerable<EntityChange>? Entities;
        public IEnumerable<PlayerDataChange>? Files;

        /// <summary>这批变化能不能被 force 覆盖冲突（日志不完整的会话不行，见 SourceSelector.ForceAllowed）。</summary>
        public bool ForceAllowed = true;
    }

    /// <summary>
    /// 按位置合并成净变化。<paramref name="batchesOldestFirst"/> 必须按会话开始时间从早到晚；
    /// 同一批内方块按 Seq、再 TimeMs、再原始顺序排（实体 / 文件没有序号，按原始顺序）。
    /// 同一位置：Before 取最早一条、After 取最晚一条；BeBefore 取最早一条「带 BE 信息」的、BeAfter 取最晚一条带 BE 信息的
    /// （<see cref="BlockChange.HasBeInfo"/>，都没有就是「没记录 BE」）；合并后首尾相同就丢弃。
    /// 只出现一次的记录原样返回（同一个对象），合并出来的是新对象，不改输入。
    /// </summary>
    public static NetChangeSet MergeNet(IEnumerable<ChangeBatch> batchesOldestFirst)
    {
        NetChangeSet result = new NetChangeSet();
        Dictionary<(string, int, int, int), List<BlockChange>> blocks = new Dictionary<(string, int, int, int), List<BlockChange>>();
        List<(string, int, int, int)> blockOrder = new List<(string, int, int, int)>();
        Dictionary<(string, int, int), List<EntityChange>> entities = new Dictionary<(string, int, int), List<EntityChange>>();
        List<(string, int, int)> entityOrder = new List<(string, int, int)>();
        Dictionary<string, List<PlayerDataChange>> files = new Dictionary<string, List<PlayerDataChange>>(StringComparer.Ordinal);
        List<string> fileOrder = new List<string>();

        foreach (ChangeBatch batch in batchesOldestFirst ?? Array.Empty<ChangeBatch>())
        {
            if (batch == null) continue;
            if (batch.Blocks != null)
            {
                IEnumerable<BlockChange> ordered = batch.Blocks
                    .Where(c => c != null)
                    .Select((c, i) => (c, i))
                    .OrderBy(t => t.c.Seq ?? long.MaxValue)
                    .ThenBy(t => t.c.TimeMs ?? long.MaxValue)
                    .ThenBy(t => t.i)
                    .Select(t => t.c);
                foreach (BlockChange c in ordered)
                {
                    var key = (c.Dimension ?? Dimensions.Overworld, c.X, c.Y, c.Z);
                    if (!blocks.TryGetValue(key, out List<BlockChange>? list))
                    {
                        blocks[key] = list = new List<BlockChange>(1);
                        blockOrder.Add(key);
                    }
                    list.Add(c);
                    if (!batch.ForceAllowed) result.NoForceBlocks.Add(key);
                }
            }
            if (batch.Entities != null)
            {
                foreach (EntityChange c in batch.Entities)
                {
                    if (c == null) continue;
                    var key = (c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ);
                    if (!entities.TryGetValue(key, out List<EntityChange>? list))
                    {
                        entities[key] = list = new List<EntityChange>(1);
                        entityOrder.Add(key);
                    }
                    list.Add(c);
                    if (!batch.ForceAllowed) result.NoForceEntities.Add(key);
                }
            }
            if (batch.Files != null)
            {
                foreach (PlayerDataChange c in batch.Files)
                {
                    if (c == null) continue;
                    string key = (c.RelativePath ?? "").Replace('\\', '/');
                    if (!files.TryGetValue(key, out List<PlayerDataChange>? list))
                    {
                        files[key] = list = new List<PlayerDataChange>(1);
                        fileOrder.Add(key);
                    }
                    list.Add(c);
                    if (!batch.ForceAllowed) result.NoForceFiles.Add(key);
                }
            }
        }

        foreach (var key in blockOrder)
        {
            List<BlockChange> list = blocks[key];
            BlockChange net = list.Count == 1 ? list[0] : MergeBlock(list);
            if (list.Count > 1) result.Overlaps++;
            if (net.Before == net.After && !net.BeChanged)
            {
                if (list.Count > 1) result.Cancelled++;
                continue;
            }
            result.Blocks.Add(net);
        }
        foreach (var key in entityOrder)
        {
            List<EntityChange> list = entities[key];
            EntityChange net = list.Count == 1 ? list[0] : MergeEntity(list);
            if (list.Count > 1)
            {
                result.Overlaps++;
                if (EntityChange.ByteEq(net.Before, net.After))
                {
                    result.Cancelled++;
                    continue;
                }
            }
            result.Entities.Add(net);
        }
        foreach (string key in fileOrder)
        {
            List<PlayerDataChange> list = files[key];
            PlayerDataChange net = list.Count == 1 ? list[0] : MergeFile(list, key);
            if (list.Count > 1)
            {
                result.Overlaps++;
                if (!net.Changed)
                {
                    result.Cancelled++;
                    continue;
                }
            }
            if (!IsSafePlayerDataPath(key))
            {
                result.RejectedFiles++;
                continue;
            }
            result.Files.Add(net);
        }
        return result;
    }

    private static BlockChange MergeBlock(List<BlockChange> list)
    {
        BlockChange first = list[0];
        BlockChange last = list[list.Count - 1];
        // 方块实体只采信「带 BE 信息」的记录（RC-01）：日志的 blk 记录不带 BE、快照 diff 只在 BE 变了才填，
        // 它们的 null/null 是「没记录」不是「BE=空」。拆箱子 = blk(箱子→空气，无 BE) + be(A→null)：
        // 以前取第一条的 BeBefore(null) 和最后一条的 BeAfter(null) → BE 没变 → 写回箱子时把物品清掉。
        BlockChange? firstBe = null;
        BlockChange? lastBe = null;
        foreach (BlockChange c in list)
        {
            if (!c.HasBeInfo) continue;
            if (firstBe == null) firstBe = c;
            lastBe = c;
        }
        return new BlockChange
        {
            Dimension = first.Dimension ?? Dimensions.Overworld,
            X = first.X,
            Y = first.Y,
            Z = first.Z,
            Before = first.Before,
            BeBefore = firstBe?.BeBefore,
            After = last.After,
            BeAfter = lastBe?.BeAfter,
            BeRecorded = firstBe != null,
            Natural = list.All(c => c.Natural),
            Seq = last.Seq,
            TimeMs = last.TimeMs,
            Cause = last.Cause,
            Actor = last.Actor,
        };
    }

    private static EntityChange MergeEntity(List<EntityChange> list)
    {
        EntityChange first = list[0];
        EntityChange last = list[list.Count - 1];
        EntityChange net = new EntityChange
        {
            Dimension = first.Dimension ?? Dimensions.Overworld,
            ChunkX = first.ChunkX,
            ChunkZ = first.ChunkZ,
            Before = first.Before,
            After = last.After,
            Added = list.Sum(c => c.Added),
            Removed = list.Sum(c => c.Removed),
            Modified = list.Sum(c => c.Modified),
            Natural = list.All(c => c.Natural),
            TopType = list.Select(c => c.TopType).LastOrDefault(t => !string.IsNullOrEmpty(t)) ?? "",
            MinX = list.Min(c => c.MinX),
            MinY = list.Min(c => c.MinY),
            MinZ = list.Min(c => c.MinZ),
            MaxX = list.Max(c => c.MaxX),
            MaxY = list.Max(c => c.MaxY),
            MaxZ = list.Max(c => c.MaxZ),
        };
        return net;
    }

    private static PlayerDataChange MergeFile(List<PlayerDataChange> list, string key)
    {
        PlayerDataChange first = list[0];
        PlayerDataChange last = list[list.Count - 1];
        return new PlayerDataChange
        {
            RelativePath = key,
            BeforeSha = first.BeforeSha ?? "",
            BeforeSize = first.BeforeSize,
            AfterSha = last.AfterSha ?? "",
            AfterSize = last.AfterSize,
            Kind = last.Kind,
        };
    }

    // ───────────────────────────── 玩家文件路径安全（A10） ─────────────────────────────

    /// <summary>
    /// 玩家数据相对路径是否合法：只能是 level.dat，或 playerdata / advancements / stats 下的直接文件；
    /// 不允许绝对路径、盘符、`..`、空段、备用数据流（冒号）。时间线 JSON 是外部可改的输入，不能信。
    /// </summary>
    public static bool IsSafePlayerDataPath(string? relativePath)
    {
        string rel = (relativePath ?? "").Replace('\\', '/');
        if (rel.Length == 0 || rel.IndexOf(':') >= 0 || rel.IndexOf('\0') >= 0) return false;
        if (rel.StartsWith("/", StringComparison.Ordinal)) return false;
        string[] parts = rel.Split('/');
        foreach (string p in parts)
        {
            if (p.Length == 0 || p == "." || p == ".." || p.Trim().Length == 0) return false;
            if (p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        }
        if (parts.Length == 1) return string.Equals(parts[0], "level.dat", StringComparison.OrdinalIgnoreCase);
        if (parts.Length != 2) return false;
        return string.Equals(parts[0], "playerdata", StringComparison.OrdinalIgnoreCase)
            || string.Equals(parts[0], "advancements", StringComparison.OrdinalIgnoreCase)
            || string.Equals(parts[0], "stats", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 快照整体还原能动的相对路径：玩家数据（见 <see cref="IsSafePlayerDataPath"/>），或某个 region/ 或 entities/ 目录下的
    /// .mca / .mcc；同样不允许绝对路径、盘符、`..`、空段。清单 JSON 也是外部可改的输入。
    /// </summary>
    public static bool IsSnapshotFilePath(string? relativePath)
    {
        string rel = (relativePath ?? "").Replace('\\', '/');
        if (IsSafePlayerDataPath(rel)) return true;
        if (rel.Length == 0 || rel.IndexOf(':') >= 0 || rel.IndexOf('\0') >= 0 || rel.StartsWith("/", StringComparison.Ordinal)) return false;
        string[] parts = rel.Split('/');
        foreach (string p in parts)
        {
            if (p.Length == 0 || p == "." || p == ".." || p.Trim().Length == 0) return false;
            if (p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        }
        if (parts.Length < 2) return false;
        string parent = parts[parts.Length - 2];
        string name = parts[parts.Length - 1];
        bool leaf = string.Equals(parent, "region", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(parent, "entities", StringComparison.OrdinalIgnoreCase);
        return leaf && (name.EndsWith(".mca", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".mcc", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>快照路径 → 世界目录内的绝对路径；不合法或跑出世界目录返回 null。</summary>
    public static string? ResolveSnapshotFilePath(string worldDir, string? relativePath)
    {
        if (string.IsNullOrEmpty(worldDir) || !IsSnapshotFilePath(relativePath)) return null;
        return ResolveInside(worldDir, relativePath!);
    }

    /// <summary>
    /// 把玩家数据相对路径解析成世界目录内的绝对路径；不合法或解析后跑出世界目录时返回 null。
    /// </summary>
    public static string? ResolvePlayerDataPath(string worldDir, string? relativePath)
    {
        if (string.IsNullOrEmpty(worldDir) || !IsSafePlayerDataPath(relativePath)) return null;
        return ResolveInside(worldDir, relativePath!);
    }

    private static string? ResolveInside(string worldDir, string relativePath)
    {
        try
        {
            string root = Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string rel = relativePath.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar);
            string full = Path.GetFullPath(Path.Combine(root, rel));
            string prefix = root + Path.DirectorySeparatorChar;
            StringComparison cmp = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return full.StartsWith(prefix, cmp) ? full : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ───────────────────────────── 规划时的 Head 戳（写前复核用） ─────────────────────────────

    /// <summary>规划时看到的 Head（强制写回的条目 Head 不等于 After，复核要和这里比，而不是和 After 比）。</summary>
    internal sealed class HeadStamp
    {
        public bool HasBe;
        public byte[]? Be;
        public byte[]? Entities;
        public string Sha = "";
    }

    private static readonly ConditionalWeakTable<object, HeadStamp> Stamps = new ConditionalWeakTable<object, HeadStamp>();

    internal static HeadStamp? StampOf(object write)
        => write != null && Stamps.TryGetValue(write, out HeadStamp? s) ? s : null;

    private static void Stamp(object write, HeadStamp stamp)
    {
        try
        {
            Stamps.Add(write, stamp);
        }
        catch (ArgumentException)
        {
            // 同一个对象重复登记：保留第一次
        }
    }

    // ───────────────────────────── 三方比对 ─────────────────────────────

    private static void PlanBlocks(RollbackPlan plan, IEnumerable<BlockChange>? changes, IBlockReader? head,
        bool force, int limit, HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks, HashSet<(string, int, int, int)>? noForce)
    {
        if (changes == null || head == null) return;
        // 读不出来的区块（坏数据 / 不支持的压缩）记一次就够了，别对同一区块的几千格反复解压再失败。
        HashSet<(string, int, int)> unreadable = new HashSet<(string, int, int)>();

        foreach (BlockChange c in changes)
        {
            if (c == null) continue;
            // 方块和方块实体都没变的记录没有回滚意义。
            if (c.Before == c.After && !c.BeChanged) continue;

            int headState = -1;
            byte[]? headBe = null;
            bool beRead = false;
            bool missing = unreadable.Contains((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ));
            if (!missing)
            {
                try
                {
                    headState = head.GetBlock(c.Dimension, c.X, c.Y, c.Z);
                }
                catch (RollbackChunkMissingException)
                {
                    missing = true;
                }
                catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is NotSupportedException
                                           || ex is InvalidCastException || ex is EndOfStreamException)
                {
                    // 区块坏了 / 压缩不支持：读不出 Head 就和缺区块一样处理（冲突，不能写）。
                    missing = true;
                    unreadable.Add((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ));
                }
            }

            // 只有 Before/After 的方块实体真的不同才参与比较；否则不去读 Head 的 NBT（省 IO）。
            if (!missing && c.BeChanged)
            {
                try
                {
                    headBe = head.GetBlockEntity(c.Dimension, c.X, c.Y, c.Z);
                    beRead = true;
                }
                catch (Exception ex) when (ex is RollbackChunkMissingException || ex is InvalidDataException || ex is IOException
                                           || ex is NotSupportedException || ex is InvalidCastException)
                {
                    missing = true;
                    headState = -1;
                    headBe = null;
                }
            }

            // 方块 id 按 int 比；方块实体按语义比（去掉 x/y/z/id/keepPacked、不看键序）：日志端与快照端的字节天生不同（C-P1-6）。
            if (!missing && headState == c.After && (!c.BeChanged || BlockEntityNbt.SemanticEquals(headBe, c.BeAfter)))
            {
                AddWrite(plan, c, headState, beRead, headBe, chunks);
                continue;
            }

            if (!missing && headState == c.Before && (!c.BeChanged || BlockEntityNbt.SemanticEquals(headBe, c.BeBefore)))
            {
                plan.AlreadyDone++;
                continue;
            }

            // 区块缺失（HeadState = -1）：没有区块可写，强制模式也只能算冲突（以前 force 会排进写入，
            // 写回前复核必然判「状态已改变」把整次回滚中止）。其余「后来又被改过」的格 force 时照写，
            // 但来自日志不完整会话的格不许强制（Before 可能不对），仍算冲突。
            if (force && !missing)
            {
                if (noForce == null || !noForce.Contains((c.Dimension ?? Dimensions.Overworld, c.X, c.Y, c.Z)))
                {
                    AddWrite(plan, c, headState, beRead, headBe, chunks);
                    continue;
                }
                plan.ForceRefused++;
            }

            if (plan.Conflicts.Count >= limit) break;
            plan.Conflicts.Add(new RollbackConflict
            {
                Change = c,
                HeadState = missing ? -1 : headState,
                HeadBe = headBe,
            });
        }
    }

    private static void PlanEntities(RollbackPlan plan, IEnumerable<EntityChange>? changes, IEntityReader? head,
        bool force, int limit, HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks, HashSet<(string, int, int)>? noForce)
    {
        if (changes == null || head == null) return;
        foreach (EntityChange c in changes)
        {
            if (c == null || !c.Changed) continue;
            byte[]? now;
            try
            {
                now = head.GetEntityChunk(c.Dimension, c.ChunkX, c.ChunkZ);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is NotSupportedException
                                       || ex is InvalidCastException || ex is EndOfStreamException)
            {
                // 实体区块读不出来：不知道现在是什么，按冲突处理且不强制写。
                if (plan.EntityConflicts.Count >= limit) break;
                plan.EntityConflicts.Add(new EntityRollbackConflict { Change = c, HeadEntities = null });
                continue;
            }
            bool isAfter = EntityChange.ByteEq(now, c.After);
            bool isBefore = EntityChange.ByteEq(now, c.Before);
            bool canForce = force && !isBefore
                            && (noForce == null || !noForce.Contains((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ)));
            if (isAfter || canForce)
            {
                PlannedEntityWrite w = new PlannedEntityWrite { Change = c };
                Stamp(w, new HeadStamp { Entities = now });
                plan.EntityWrites.Add(w);
                chunks.Add((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ));
                continue;
            }
            if (isBefore)
            {
                plan.AlreadyDone++;
                continue;
            }
            if (force) plan.ForceRefused++;
            if (plan.EntityConflicts.Count >= limit) break;
            plan.EntityConflicts.Add(new EntityRollbackConflict { Change = c, HeadEntities = now });
        }
    }

    private static void PlanFiles(RollbackPlan plan, IEnumerable<PlayerDataChange>? changes, SnapshotStore? store,
        bool force, int limit, HashSet<string>? noForce)
    {
        if (changes == null || store == null) return;
        foreach (PlayerDataChange c in changes)
        {
            if (c == null || !c.Changed) continue;
            // A10：时间线里的相对路径不可信，跑出世界目录或不在玩家数据目录下的一律不规划（写回时还会再查一次）。
            string? headPath = ResolvePlayerDataPath(store.WorldPath, c.RelativePath);
            if (headPath == null) continue;
            string now = File.Exists(headPath) ? SnapshotStore.Sha256File(headPath) : "";
            bool isAfter = string.Equals(now, c.AfterSha, StringComparison.Ordinal);
            bool isBefore = string.Equals(now, c.BeforeSha, StringComparison.Ordinal);
            bool canForce = force && !isBefore
                            && (noForce == null || !noForce.Contains((c.RelativePath ?? "").Replace('\\', '/')));
            if (isAfter || canForce)
            {
                PlannedFileWrite w = new PlannedFileWrite { Change = c };
                Stamp(w, new HeadStamp { Sha = now });
                plan.FileWrites.Add(w);
                continue;
            }
            if (isBefore)
            {
                plan.AlreadyDone++;
                continue;
            }
            if (force) plan.ForceRefused++;
            if (plan.FileConflicts.Count >= limit) break;
            plan.FileConflicts.Add(new FileRollbackConflict { Change = c, HeadSha = now });
        }
    }

    private static void AddWrite(RollbackPlan plan, BlockChange c, int headState, bool beRead, byte[]? headBe,
        HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks)
    {
        PlannedWrite w = new PlannedWrite
        {
            Change = c,
            HeadState = headState,
            WriteBe = c.BeChanged,
        };
        if (beRead) Stamp(w, new HeadStamp { HasBe = true, Be = headBe });
        plan.Writes.Add(w);
        chunks.Add((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ));
    }

    private static string NormalizeMode(string? mode)
    {
        string m = (mode ?? "skip").Trim().ToLowerInvariant();
        return m == "force" ? "force" : "skip";
    }
}
