// 写回（§12）：只在游戏没运行时动存档；整档备份、占用探测、写前快照与失败还原由 RollbackService.Apply 编排。
// 逐个 region 文件重写受影响区块，最后紧凑重排 + 原子替换（RegionFile.Save 负责）。
// 任何一个文件失败就停（不再继续写剩下的），交给调用方用写前快照把动过的文件还原。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

public sealed class RollbackApplyResult
{
    public int BlocksWritten;
    public int BlockEntitiesWritten;
    public int RegionsTouched;

    /// <summary>写回的实体数（按区块 Entities 列表里的增删改条目计）。</summary>
    public int EntitiesWritten;

    /// <summary>写回的实体区块数。</summary>
    public int EntityChunksWritten;

    /// <summary>实体 region 文件数。</summary>
    public int EntityRegionsTouched;

    /// <summary>恢复 / 删除的玩家数据文件数。</summary>
    public int FilesWritten;

    /// <summary>这次写回登记成的「回滚」会话 id（AI 工具拿它回给模型；空 = 没登记成功，只能靠备份 zip 恢复）。</summary>
    public string UndoSessionId = "";

    /// <summary>回滚前整档备份 zip 的完整路径（RollbackService.Apply 填；还没备份或备份失败时为空串）。</summary>
    public string BackupPath = "";

    /// <summary>
    /// 写回中途失败后已用写前快照把本次动过的每个文件还原（存档与写回前逐字节一致）。
    /// 只在 <see cref="Ok"/> 为 false 时有意义；false + 有错误 = 没动任何文件就中止了，或者还原也失败（看 Errors 里的备份路径）。
    /// </summary>
    public bool Restored;

    public List<string> Errors = new List<string>();
    public bool Ok => Errors.Count == 0;
}

public static class RollbackApplier
{
    /// <summary>
    /// 独占打开世界的 session.lock：游戏在跑时这个文件被 Java 进程锁着。
    /// 先用 <see cref="WorldInUse.Check"/> 判定（Linux 上 FileShare.None 与 Java 的 fcntl 锁互不冲突，光靠独占打开拦不住），
    /// 世界在用就返回 null。成功返回真正持锁的句柄，调用方用完要 Dispose。
    /// </summary>
    public static FileStream? TryAcquireWorldLock(string worldDir)
    {
        if (WorldInUse.Check(worldDir, null, out _)) return null;
        string path = Path.Combine(worldDir, "session.lock");
        try
        {
            Directory.CreateDirectory(worldDir);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception)
        {
            // 被占用 / 没权限 / 路径不合法：都当成拿不到
            return null;
        }
    }

    private static readonly AsyncLocal<Action<string>?> _beforeFileWrite = new AsyncLocal<Action<string>?>();

    /// <summary>
    /// 测试注入点：每次真正写一个文件（region 保存 / 玩家文件替换或删除）之前调用，参数是目标完整路径；
    /// 在里面抛异常就是模拟「写到一半失败」。只对当前线程 / async 流生效，产品代码不要设。
    /// public 是刻意的：Windows 测试工程看不到 internal。
    /// </summary>
    public static Action<string>? BeforeFileWrite
    {
        get => _beforeFileWrite.Value;
        set => _beforeFileWrite.Value = value;
    }

    private static string RegionPath(string worldDir, string? dim, int rx, int rz)
        => Path.Combine(Dimensions.RegionDir(worldDir, dim ?? Dimensions.Overworld), "r." + rx + "." + rz + ".mca");

    private static string EntityRegionPath(string worldDir, string? dim, int rx, int rz)
        => Path.Combine(Dimensions.EntityDir(worldDir, dim ?? Dimensions.Overworld), "r." + rx + "." + rz + ".mca");

    /// <summary>
    /// 这份计划会写到的全部文件（方块 region、实体 region、玩家数据），绝对路径、去重。
    /// 玩家数据路径不合法（跑出世界目录 / 不在玩家数据目录下）的放进 <paramref name="rejected"/>，不列入目标。
    /// </summary>
    public static List<string> TargetFiles(RollbackPlan plan, string worldDir, out List<string> rejected)
    {
        rejected = new List<string>();
        List<string> list = new List<string>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PlannedWrite w in plan.Writes)
        {
            string p = RegionPath(worldDir, w.Change.Dimension, w.Change.X >> 9, w.Change.Z >> 9);
            if (seen.Add(p)) list.Add(p);
        }
        foreach (PlannedEntityWrite w in plan.EntityWrites)
        {
            string p = EntityRegionPath(worldDir, w.Change.Dimension, w.Change.ChunkX >> 5, w.Change.ChunkZ >> 5);
            if (seen.Add(p)) list.Add(p);
        }
        foreach (PlannedFileWrite w in plan.FileWrites)
        {
            string? p = RollbackPlanner.ResolvePlayerDataPath(worldDir, w.Change.RelativePath);
            if (p == null)
            {
                rejected.Add(w.Change.RelativePath ?? "");
                continue;
            }
            if (seen.Add(p)) list.Add(p);
        }
        return list;
    }

    /// <summary>
    /// 执行回滚计划。先做三方比对的二次校验（写之前再读一次 Head），然后按 region 分组改写。
    /// 任何异常都记进 Errors，不吞掉；一个文件失败就停，剩下的不再写。
    /// <paramref name="touched"/> 非空时，每个开始写（可能已被改动）的文件完整路径都会加进去，调用方拿它做还原。
    /// </summary>
    public static RollbackApplyResult Apply(RollbackPlan plan, string worldDir, BlockStateTable table,
        Action<string, long, long>? onProgress = null, bool verifyHead = true, SnapshotStore? store = null,
        ICollection<string>? touched = null)
    {
        RollbackApplyResult result = new RollbackApplyResult();
        if (!plan.HasWork) return result;

        // A10：玩家数据路径一个不合法就整体拒绝（写任何东西之前）。
        TargetFiles(plan, worldDir, out List<string> rejected);
        if (rejected.Count > 0)
        {
            result.Errors.Add(I18nCore.Tr("玩家数据路径不合法，已拒绝写入：{path}").Replace("{path}", string.Join(", ", rejected)));
            return result;
        }

        if (verifyHead)
        {
            int drifted;
            try
            {
                drifted = CountDrift(plan, worldDir, table);
            }
            catch (Exception ex)
            {
                result.Errors.Add(I18nCore.Tr("写回前复核失败，已中止：{error}").Replace("{error}", ex.Message));
                return result;
            }
            if (drifted > 0)
            {
                result.Errors.Add($"写回前复核发现 {drifted} 处状态已改变，已中止（请重新生成回滚计划）");
                return result;
            }
        }

        var byRegion = plan.Writes
            .GroupBy(w => new
            {
                Dim = w.Change.Dimension ?? Dimensions.Overworld,
                Rx = w.Change.X >> 9,
                Rz = w.Change.Z >> 9,
            })
            .ToList();
        var entityRegions = plan.EntityWrites
            .GroupBy(w => new
            {
                Dim = w.Change.Dimension ?? Dimensions.Overworld,
                Rx = w.Change.ChunkX >> 5,
                Rz = w.Change.ChunkZ >> 5,
            })
            .ToList();
        long total = byRegion.Count + entityRegions.Count + plan.FileWrites.Count;
        long done = 0;

        foreach (var regionGroup in byRegion)
        {
            string path = RegionPath(worldDir, regionGroup.Key.Dim, regionGroup.Key.Rx, regionGroup.Key.Rz);
            if (!File.Exists(path))
            {
                result.Errors.Add("区域文件不存在: " + path);
                return result;
            }
            try
            {
                using RegionFile region = RegionFile.Open(path);
                HashSet<(int, int)> written = new HashSet<(int, int)>();
                // 相邻区块 → 其中贴着写回格的那些格子（区块内坐标）：光照重算 + 跨区块流体刻
                Dictionary<(int, int), List<(int X, int Y, int Z)>> neighbours = new Dictionary<(int, int), List<(int X, int Y, int Z)>>();
                foreach (var chunkGroup in regionGroup.GroupBy(w => new
                {
                    Cx = w.Change.X >> 4,
                    Cz = w.Change.Z >> 4,
                }))
                {
                    int lx = chunkGroup.Key.Cx & 31;
                    int lz = chunkGroup.Key.Cz & 31;
                    if (!region.HasChunk(lx, lz))
                    {
                        result.Errors.Add($"区块不存在: {regionGroup.Key.Dim} {chunkGroup.Key.Cx},{chunkGroup.Key.Cz}");
                        return result;
                    }
                    byte[]? raw = region.ReadChunkRaw(lx, lz);
                    if (raw == null)
                    {
                        result.Errors.Add($"区块读不出来: {regionGroup.Key.Dim} {chunkGroup.Key.Cx},{chunkGroup.Key.Cz}");
                        return result;
                    }
                    DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table);
                    written.Add((chunkGroup.Key.Cx, chunkGroup.Key.Cz));
                    // 同一个区块的方块实体改动放在一起改一次列表（逐格重建是 O(格数×实体数)）。
                    Dictionary<long, (BlockChange Change, bool Put)> beOps = new Dictionary<long, (BlockChange, bool)>();
                    foreach (PlannedWrite w in chunkGroup)
                    {
                        chunk.SetBlock(w.Change.X & 15, w.Change.Y, w.Change.Z & 15, w.Change.Before);
                        result.BlocksWritten++;
                        long key = WorldDiff.PackKey(w.Change.X, w.Change.Y, w.Change.Z);
                        if (w.WriteBe)
                        {
                            beOps[key] = (w.Change, true);
                            result.BlockEntitiesWritten++;
                        }
                        else if (w.Change.BeBefore == null && w.Change.HasBeInfo && !beOps.ContainsKey(key))
                        {
                            // 写回的方块当时没有方块实体：顺手清掉这一格上可能残留的（force 覆盖后来放的箱子时会留下孤儿）。
                            // 只有记录明确记了「没有 BE」才清：没记录 BE 的（日志 blk、快照 diff 的 BE 未变）不能当成 BE=空（RC-01）。
                            beOps[key] = (w.Change, false);
                        }
                    }
                    // 贴边且真的改了的格：相邻区块的光照也会变，相邻区块里贴边的流体也要流动
                    CollectEdgeNeighbours(chunk, chunkGroup.Key.Cx, chunkGroup.Key.Cz, neighbours);
                    if (beOps.Count > 0) ApplyBlockEntities(chunk.Root, beOps);
                    // 方块变了，随区块存的光照数组和高度图就都过期了（§12.4）：
                    // 删掉每个 section 的 SkyLight/BlockLight 并置 isLightOn=0，让游戏重算光照；
                    // 再按写回后的方块重算 Heightmaps，避免客户端按旧高度算天空；区块内的流体安排流体刻。
                    ChunkPostWrite.Prepare(chunk);
                    NbtCompound outRoot = ChunkCodec.Encode(chunk, table);
                    region.SetChunk(lx, lz, NbtIo.Write(outRoot), WriteCompression(region.CompressionType(lx, lz), false));
                }
                FixNeighbours(region, regionGroup.Key.Rx, regionGroup.Key.Rz, neighbours, written, table);
                touched?.Add(path);
                BeforeFileWrite?.Invoke(path);
                // RegionFile.Save 替换前自己做占用检查（游戏开着抛 RegionFileBusyException，什么都没写）
                region.Save();
                result.RegionsTouched++;
            }
            catch (RegionFileBusyException ex)
            {
                result.Errors.Add(BusyMessage(ex));
                return result;
            }
            catch (Exception ex)
            {
                result.Errors.Add(Path.GetFileName(path) + ": " + ex.Message);
                return result;
            }
            onProgress?.Invoke(Path.GetFileName(path), ++done, total);
        }

        if (!ApplyEntities(plan.EntityWrites, worldDir, result, touched, (name) => onProgress?.Invoke(name, ++done, total)))
            return result;
        ApplyFiles(plan.FileWrites, worldDir, store, result, touched, (name) => onProgress?.Invoke(name, ++done, total));
        return result;
    }

    /// <summary>
    /// 写回前复核：方块比规划时的 HeadState（有读过方块实体的连它一起比），实体 / 文件比规划时看到的 Head
    /// （强制写回的条目 Head 本来就不是 After，以前一律和 After 比，导致 force 的实体 / 玩家数据回滚永远被中止）。
    /// 手工拼的计划（没有规划戳）按「Head 应当是 After」比。
    /// </summary>
    private static int CountDrift(RollbackPlan plan, string worldDir, BlockStateTable table)
    {
        int drifted = 0;
        using HeadWorld head = new HeadWorld(worldDir, table);
        foreach (PlannedWrite w in plan.Writes)
        {
            try
            {
                int now = head.GetBlock(w.Change.Dimension, w.Change.X, w.Change.Y, w.Change.Z);
                if (now != w.HeadState)
                {
                    drifted++;
                    continue;
                }
                RollbackPlanner.HeadStamp? stamp = RollbackPlanner.StampOf(w);
                // 方块实体按语义比（与规划同口径，C-P1-6）；方块 id 上面已按 int 比过
                if (stamp != null && stamp.HasBe)
                {
                    if (!BlockEntityNbt.SemanticEquals(head.GetBlockEntity(w.Change.Dimension, w.Change.X, w.Change.Y, w.Change.Z), stamp.Be)) drifted++;
                }
                else if (stamp == null && w.WriteBe && w.HeadState == w.Change.After)
                {
                    if (!BlockEntityNbt.SemanticEquals(head.GetBlockEntity(w.Change.Dimension, w.Change.X, w.Change.Y, w.Change.Z), w.Change.BeAfter)) drifted++;
                }
            }
            catch (RollbackChunkMissingException)
            {
                drifted++;
            }
        }
        foreach (PlannedEntityWrite w in plan.EntityWrites)
        {
            byte[]? now = head.GetEntityChunk(w.Change.Dimension, w.Change.ChunkX, w.Change.ChunkZ);
            RollbackPlanner.HeadStamp? stamp = RollbackPlanner.StampOf(w);
            byte[]? expected = stamp != null ? stamp.Entities : w.Change.After;
            if (!EntityChange.ByteEq(now, expected)) drifted++;
        }
        foreach (PlannedFileWrite w in plan.FileWrites)
        {
            string? path = RollbackPlanner.ResolvePlayerDataPath(worldDir, w.Change.RelativePath);
            if (path == null)
            {
                drifted++;
                continue;
            }
            string now = File.Exists(path) ? SnapshotStore.Sha256File(path) : "";
            RollbackPlanner.HeadStamp? stamp = RollbackPlanner.StampOf(w);
            string expected = stamp != null ? stamp.Sha : w.Change.AfterSha;
            if (!string.Equals(now, expected, StringComparison.Ordinal)) drifted++;
        }
        return drifted;
    }

    /// <summary>
    /// 实体回滚：只替换区块的 Entities 键，区块其它数据原样保留。同一区块多条写入时按净变化取最早那条的 Before。
    /// 区块（或整个实体 region）已经不在了：原版在区块实体全没了时会删掉该区块，这时新建一个只含实体的区块。
    /// 返回 false = 出错已停。
    /// </summary>
    private static bool ApplyEntities(List<PlannedEntityWrite> writes, string worldDir, RollbackApplyResult result,
        ICollection<string>? touched, Action<string> progress)
    {
        int dataVersion = -1;
        foreach (var regionGroup in writes.GroupBy(w => new
        {
            Dim = w.Change.Dimension ?? Dimensions.Overworld,
            Rx = w.Change.ChunkX >> 5,
            Rz = w.Change.ChunkZ >> 5,
        }))
        {
            string path = EntityRegionPath(worldDir, regionGroup.Key.Dim, regionGroup.Key.Rx, regionGroup.Key.Rz);
            try
            {
                // 先记下：文件不存在时 RegionFile.Open 会新建一个空头文件，还原时要删掉。
                touched?.Add(path);
                bool existed = File.Exists(path);
                using RegionFile region = RegionFile.Open(path);
                bool changed = false;
                foreach (var chunkGroup in regionGroup.GroupBy(w => new
                {
                    Cx = w.Change.ChunkX,
                    Cz = w.Change.ChunkZ,
                }))
                {
                    int lx = chunkGroup.Key.Cx & 31;
                    int lz = chunkGroup.Key.Cz & 31;
                    List<PlannedEntityWrite> items = chunkGroup.ToList();
                    byte[]? before = items.Count == 1
                        ? items[0].Change.Before
                        : NetBefore(items);
                    NbtCompound root;
                    if (region.HasChunk(lx, lz))
                    {
                        byte[]? raw = region.ReadChunkRaw(lx, lz);
                        if (raw == null)
                        {
                            result.Errors.Add(I18nCore.Tr("实体区块读不出来：{dim} {cx},{cz}")
                                .Replace("{dim}", regionGroup.Key.Dim)
                                .Replace("{cx}", chunkGroup.Key.Cx.ToString(CultureInfo.InvariantCulture))
                                .Replace("{cz}", chunkGroup.Key.Cz.ToString(CultureInfo.InvariantCulture)));
                            return false;
                        }
                        root = (NbtCompound)NbtIo.Read(raw);
                    }
                    else
                    {
                        if (before == null)
                        {
                            // 目标就是「没有实体」，区块也确实不在：已是目标状态。
                            result.EntityChunksWritten++;
                            foreach (PlannedEntityWrite w in items) result.EntitiesWritten += w.Change.EntityCount;
                            continue;
                        }
                        if (dataVersion < 0)
                        {
                            // 字段照同世界其它实体区块：先找本 region 里现成的区块，没有再读 level.dat。
                            dataVersion = SiblingDataVersion(region);
                            if (dataVersion <= 0)
                            {
                                SnapshotSync.ReadLevelDat(worldDir, out int dv, out _);
                                dataVersion = dv;
                            }
                        }
                        root = new NbtCompound();
                        if (dataVersion > 0) root.Set("DataVersion", new NbtInt(dataVersion));
                        root.Set("Position", new NbtIntArray(new[] { chunkGroup.Key.Cx, chunkGroup.Key.Cz }));
                    }
                    root.Set("Entities", EntityDiff.EntitiesOf(before));
                    byte compression = WriteCompression(region.HasChunk(lx, lz) ? region.CompressionType(lx, lz) : (byte)0, true);
                    region.SetChunk(lx, lz, NbtIo.Write(root), compression);
                    changed = true;
                    result.EntityChunksWritten++;
                    foreach (PlannedEntityWrite w in items) result.EntitiesWritten += w.Change.EntityCount;
                }
                if (changed)
                {
                    BeforeFileWrite?.Invoke(path);
                    region.Save();
                }
                else if (!existed)
                {
                    // 只是为了看一眼才新建的空 region：删掉，别留垃圾
                    region.Dispose();
                    File.Delete(path);
                }
                result.EntityRegionsTouched++;
            }
            catch (RegionFileBusyException ex)
            {
                result.Errors.Add(BusyMessage(ex));
                return false;
            }
            catch (Exception ex)
            {
                result.Errors.Add(Path.GetFileName(path) + ": " + ex.Message);
                return false;
            }
            progress(Path.GetFileName(path));
        }
        return true;
    }

    /// <summary>
    /// 写回用的压缩类型：只取原类型的低 7 位（外置位 0x80 交给 RegionFile 按大小自己决定），没有区块 / 未知时用 zlib。
    /// 实体区块沿用以前的口径把 LZ4 改成 zlib——内联（4）与外置（0x84）一样处理，不再一个改一个不改。
    /// 压缩后超过 255 扇区的区块由 RegionFile.Save 自动外置成 c.X.Z.mcc（变小了就写回内联并删旧 .mcc）。
    /// </summary>
    private static byte WriteCompression(byte original, bool entity)
    {
        int low = original & 0x7F;
        if (low != 1 && low != 2 && low != 3 && low != 4) return 2;
        if (entity && low == 4) return 2;
        return (byte)low;
    }

    /// <summary>
    /// 贴边写回后修补同一 region 里的相邻区块：
    /// ① 尚未重写的 1.18+ 邻居置「需要重算光照」（与本区块同一种标志：删光照数组 + isLightOn=0）；
    /// ② 邻居里贴着写回格的流体安排流体刻（各格式都做，已重写的邻居也做——它自己的 Prepare 只看自己区块内）。
    /// 跨 region 的邻居不动（低风险优先）；邻居读不出来就跳过，不影响本次写回。
    /// </summary>
    private static void FixNeighbours(RegionFile region, int rx, int rz, Dictionary<(int, int), List<(int X, int Y, int Z)>> neighbours,
        HashSet<(int, int)> written, BlockStateTable table)
    {
        foreach (KeyValuePair<(int, int), List<(int X, int Y, int Z)>> kv in neighbours)
        {
            (int cx, int cz) = kv.Key;
            if (cx >> 5 != rx || cz >> 5 != rz) continue;
            int lx = cx & 31, lz = cz & 31;
            if (!region.HasChunk(lx, lz)) continue;
            try
            {
                byte[]? raw = region.ReadChunkRaw(lx, lz);
                if (raw == null || NbtIo.Read(raw) is not NbtCompound root) continue;
                bool changed = false;
                if (!written.Contains((cx, cz)) && root.GetCompound("Level") == null && root.GetList("sections") != null)
                {
                    ChunkPostWrite.ClearLight(root);
                    changed = true;
                }
                // Decode 不改 root；流体刻直接加在 root 上，不需要 Encode（不重写任何 section）。
                if (ChunkPostWrite.ScheduleFluidTicksAt(ChunkCodec.Decode(root, table), kv.Value) > 0) changed = true;
                if (changed) region.SetChunk(lx, lz, NbtIo.Write(root), WriteCompression(region.CompressionType(lx, lz), false));
            }
            catch (Exception)
            {
                // 邻居读不出来：不影响本次写回，游戏自己会处理
            }
        }
    }

    /// <summary>区块内真正改过的贴边格 → 相邻区块里与它相邻的那一格（相邻区块的区块内坐标）。</summary>
    private static void CollectEdgeNeighbours(DecodedChunk chunk, int cx, int cz, Dictionary<(int, int), List<(int X, int Y, int Z)>> into)
    {
        foreach ((int x, int y, int z) in chunk.WrittenPositions())
        {
            if (x == 0) AddNeighbour(into, cx - 1, cz, (15, y, z));
            if (x == 15) AddNeighbour(into, cx + 1, cz, (0, y, z));
            if (z == 0) AddNeighbour(into, cx, cz - 1, (x, y, 15));
            if (z == 15) AddNeighbour(into, cx, cz + 1, (x, y, 0));
        }
    }

    private static void AddNeighbour(Dictionary<(int, int), List<(int X, int Y, int Z)>> into, int cx, int cz, (int X, int Y, int Z) cell)
    {
        if (!into.TryGetValue((cx, cz), out List<(int X, int Y, int Z)>? list))
        {
            list = new List<(int X, int Y, int Z)>();
            into[(cx, cz)] = list;
        }
        list.Add(cell);
    }

    /// <summary>RegionFile.Save 发现目标被占用（什么都没写）：给用户看的说法与写回前的占用检查一致。</summary>
    private static string BusyMessage(RegionFileBusyException ex)
    {
        string file = Path.GetFileName(ex.FilePath);
        return ex.ByGame
            ? I18nCore.Tr("存档正被游戏占用，请先退出游戏（{file}）").Replace("{file}", file)
            : ex.Message;
    }

    /// <summary>同一实体 region 里任一现成区块的 DataVersion；没有可读的区块返回 0。</summary>
    private static int SiblingDataVersion(RegionFile region)
    {
        for (int z = 0; z < 32; z++)
        {
            for (int x = 0; x < 32; x++)
            {
                if (!region.HasChunk(x, z)) continue;
                try
                {
                    byte[]? raw = region.ReadChunkRaw(x, z);
                    if (raw != null && NbtIo.Read(raw) is NbtCompound root)
                    {
                        int dv = root.GetInt("DataVersion", 0);
                        if (dv > 0) return dv;
                    }
                }
                catch (Exception)
                {
                    // 坏区块跳过，找下一个
                }
            }
        }
        return 0;
    }

    /// <summary>同一实体区块多条写入（手拼的、没合并过的计划）：按净变化取最早一条的 Before。</summary>
    private static byte[]? NetBefore(List<PlannedEntityWrite> items)
    {
        NetChangeSet net = RollbackPlanner.MergeNet(new[]
        {
            new RollbackPlanner.ChangeBatch { Entities = items.Select(w => w.Change).ToList() },
        });
        return net.Entities.Count > 0 ? net.Entities[0].Before : items[0].Change.Before;
    }

    /// <summary>玩家数据回滚：整文件从快照对象库复制；BeforeSha 为空就删除（会话前没有这个文件）。返回 false = 出错已停。</summary>
    private static bool ApplyFiles(List<PlannedFileWrite> writes, string worldDir, SnapshotStore? store,
        RollbackApplyResult result, ICollection<string>? touched, Action<string> progress)
    {
        foreach (PlannedFileWrite w in writes)
        {
            string rel = (w.Change.RelativePath ?? "").Replace('\\', '/');
            string? path = RollbackPlanner.ResolvePlayerDataPath(worldDir, rel);
            if (path == null)
            {
                result.Errors.Add(I18nCore.Tr("玩家数据路径不合法，已拒绝写入：{path}").Replace("{path}", rel));
                return false;
            }
            try
            {
                if (w.Change.BeforeSha.Length == 0)
                {
                    if (File.Exists(path))
                    {
                        touched?.Add(path);
                        BeforeFileWrite?.Invoke(path);
                        File.Delete(path);
                    }
                    result.FilesWritten++;
                }
                else
                {
                    if (store == null)
                    {
                        result.Errors.Add(I18nCore.Tr("没有快照仓库，无法恢复：{path}").Replace("{path}", rel));
                        return false;
                    }
                    string src = store.ResolveObjectPath(w.Change.BeforeSha);
                    if (!File.Exists(src))
                    {
                        result.Errors.Add(I18nCore.Tr("快照内容块丢失：{path}").Replace("{path}", rel));
                        return false;
                    }
                    touched?.Add(path);
                    BeforeFileWrite?.Invoke(path);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    ReplaceWithCopy(src, path);
                    result.FilesWritten++;
                }
            }
            catch (Exception ex)
            {
                result.Errors.Add(rel + ": " + ex.Message);
                return false;
            }
            progress(rel);
        }
        return true;
    }

    /// <summary>
    /// 把 src 复制到 dst 旁边的临时文件再原子替换；失败时清掉临时文件。
    /// 例外（SV-04）：替换失败后 dst 已经不在而临时文件还在（Windows File.Replace 中途失败可能出现），
    /// 这时临时文件是唯一完整副本：先尝试把它挪回 dst，挪不回就保留它并在错误里写明路径，绝不删。
    /// </summary>
    internal static void ReplaceWithCopy(string src, string dst)
    {
        string tmp = dst + ".tm-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        try
        {
            File.Copy(src, tmp, overwrite: true);
            File.Move(tmp, dst, overwrite: true);
        }
        catch (Exception ex)
        {
            if (File.Exists(tmp))
            {
                if (File.Exists(dst))
                {
                    try { File.Delete(tmp); } catch (Exception) { }
                }
                else
                {
                    try
                    {
                        // 临时文件就是要写的内容：挪回去等于写成功了
                        File.Move(tmp, dst);
                        return;
                    }
                    catch (Exception)
                    {
                        throw new IOException(ex.Message + " " + I18nCore.Tr("（目标文件已不在，完整副本保留在 {path}）").Replace("{path}", tmp), ex);
                    }
                }
            }
            throw;
        }
    }

    /// <summary>
    /// 一个区块的方块实体改动一次写完：Put = 换成 BeBefore（null 即删掉），否则只删掉该格残留的方块实体。
    /// 写回的 NBT 强制带上正确的 x/y/z（快照里来的带 id，缺 id 的日志记录只能原样写）。
    /// </summary>
    private static void ApplyBlockEntities(NbtCompound root, Dictionary<long, (BlockChange Change, bool Put)> ops)
    {
        NbtList? old = LegacyChunkCodec.BlockEntityList(root);
        bool needed = ops.Values.Any(o => o.Put && o.Change.BeBefore != null);
        NbtList next = new NbtList(NbtTagType.Compound);
        if (old != null)
        {
            foreach (NbtTag t in old.Items)
            {
                if (t is NbtCompound be)
                {
                    int x = be.GetInt("x", int.MinValue);
                    int y = be.GetInt("y", int.MinValue);
                    int z = be.GetInt("z", int.MinValue);
                    if (x != int.MinValue && y != int.MinValue && z != int.MinValue
                        && ops.ContainsKey(WorldDiff.PackKey(x, y, z)))
                    {
                        needed = true;
                        continue;
                    }
                }
                next.Add(t);
            }
        }
        if (!needed) return;
        foreach ((BlockChange change, bool put) in ops.Values)
        {
            if (!put || change.BeBefore == null) continue;
            if (NbtIo.Read(change.BeBefore) is NbtCompound be)
            {
                be.Set("x", new NbtInt(change.X));
                be.Set("y", new NbtInt(change.Y));
                be.Set("z", new NbtInt(change.Z));
                next.Add(be);
            }
        }
        LegacyChunkCodec.SetBlockEntityList(root, next);
    }
}

/// <summary>
/// 写回前的还原点（FINDINGS A4）：记下每个目标文件写前是否存在、内容对象 sha（内容寻址，来自写前快照；
/// 快照不收的 .mcc 外置区块也在这里补进对象库）。写到一半失败时把动过的文件逐个原子地还原，写前不存在的删掉。
/// </summary>
public sealed class RollbackRestorePoint
{
    private sealed class Entry
    {
        public string Path = "";
        public bool Existed;
        public string Sha = "";
    }

    private sealed class RegionGroup
    {
        public string Dir = "";
        public int Rx;
        public int Rz;
        public List<Entry> External = new List<Entry>();
    }

    private readonly SnapshotStore _store;
    private readonly Dictionary<string, Entry> _files = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RegionGroup> _regions = new Dictionary<string, RegionGroup>(StringComparer.OrdinalIgnoreCase);

    private RollbackRestorePoint(SnapshotStore store)
    {
        _store = store;
    }

    /// <summary>目标文件（含各 region 的 .mcc）相对世界目录的路径（正斜杠），写进 apply-intent.json 用。</summary>
    public List<string> RelativePaths { get; } = new List<string>();

    /// <summary>
    /// 记下 <paramref name="targets"/> 的写前状态。<paramref name="before"/> 是刚拍的写前快照（有就复用它的 sha）。
    /// 快照没收的已存在文件（.mcc 外置区块等）补进对象库并补登到 <paramref name="before"/> 清单里再存盘：
    /// 这样清单完整描述了每个目标文件的写前状态（清单里没有 = 写前不存在），进程被杀后也能凭它还原，
    /// 且这些对象被清单引用，GC 不会删。
    /// </summary>
    public static RollbackRestorePoint Capture(SnapshotStore store, SnapshotManifest? before, string worldDir, IEnumerable<string> targets)
    {
        RollbackRestorePoint rp = new RollbackRestorePoint(store);
        string root = Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool dirty = false;
        foreach (string target in targets)
        {
            string full = Path.GetFullPath(target);
            if (rp._files.ContainsKey(full)) continue;
            rp._files[full] = rp.CaptureFile(full, RelOf(root, full), before, ref dirty);
            if (IsRegionFile(full, out int rx, out int rz))
            {
                RegionGroup g = new RegionGroup { Dir = Path.GetDirectoryName(full) ?? "", Rx = rx, Rz = rz };
                foreach (string mcc in ExternalFiles(g.Dir, rx, rz))
                {
                    g.External.Add(rp.CaptureFile(mcc, RelOf(root, mcc), before, ref dirty));
                }
                rp._regions[full] = g;
            }
        }
        if (dirty && before != null) store.SaveManifest(before);
        return rp;
    }

    private Entry CaptureFile(string full, string rel, SnapshotManifest? before, ref bool dirty)
    {
        if (rel.Length > 0 && !RelativePaths.Contains(rel, StringComparer.OrdinalIgnoreCase)) RelativePaths.Add(rel);
        Entry e = new Entry { Path = full, Existed = File.Exists(full) };
        if (!e.Existed)
        {
            if (before != null && rel.Length > 0 && before.Files.Remove(rel)) dirty = true;
            return e;
        }
        FileInfo fi = new FileInfo(full);
        long size = fi.Length;
        if (before != null && rel.Length > 0 && before.Files.TryGetValue(rel, out SnapshotFile? sf) && sf != null
            && sf.Sha.Length > 0 && sf.Size == size && File.Exists(_store.ResolveObjectPath(sf.Sha)))
        {
            e.Sha = sf.Sha;
            return e;
        }
        e.Sha = SnapshotStore.Sha256File(full);
        string obj = _store.ObjectPath(e.Sha);
        if (!File.Exists(obj))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(obj)!);
            string tmp = obj + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.Copy(full, tmp, overwrite: true);
            try { File.Move(tmp, obj, overwrite: true); }
            catch (IOException) { if (File.Exists(tmp)) File.Delete(tmp); if (!File.Exists(obj)) throw; }
        }
        if (before != null && rel.Length > 0)
        {
            before.Files[rel] = new SnapshotFile { Sha = e.Sha, Size = size, MTime = fi.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerSecond };
            dirty = true;
        }
        return e;
    }

    /// <summary>
    /// 还原。<paramref name="touched"/> 为 null 时还原全部目标；否则只还原其中列出的文件（及其 region 的 .mcc / .tmp）。
    /// 返回还原失败的描述；空列表 = 全部已与写前逐字节一致（写完会再算一遍 sha 核对）。
    /// </summary>
    public List<string> Restore(IEnumerable<string>? touched = null)
    {
        List<string> errors = new List<string>();
        IEnumerable<string> which = touched == null
            ? _files.Keys.ToList()
            : touched.Select(Path.GetFullPath).Where(_files.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (string full in which)
        {
            RestoreEntry(_files[full], errors);
            if (_regions.TryGetValue(full, out RegionGroup? g))
            {
                foreach (Entry ext in g.External) RestoreEntry(ext, errors);
                // 写回时新出现的 .mcc（写前没有）删掉；RegionFile.Save 失败留下的 .tmp 也清掉。
                HashSet<string> known = new HashSet<string>(g.External.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (string mcc in ExternalFiles(g.Dir, g.Rx, g.Rz))
                    {
                        if (known.Contains(mcc)) continue;
                        try { File.Delete(mcc); }
                        catch (Exception ex) { errors.Add(mcc + ": " + ex.Message); }
                    }
                    DeleteQuietly(full + ".tmp");
                    foreach (Entry ext in g.External) DeleteQuietly(ext.Path + ".tmp");
                }
                catch (Exception ex)
                {
                    errors.Add(g.Dir + ": " + ex.Message);
                }
            }
        }
        return errors;
    }

    private void RestoreEntry(Entry e, List<string> errors)
    {
        try
        {
            if (!e.Existed)
            {
                if (File.Exists(e.Path)) File.Delete(e.Path);
                return;
            }
            if (File.Exists(e.Path) && string.Equals(SnapshotStore.Sha256File(e.Path), e.Sha, StringComparison.Ordinal)) return;
            string src = _store.ResolveObjectPath(e.Sha);
            if (!File.Exists(src))
            {
                errors.Add(e.Path + ": " + I18nCore.Tr("快照内容块丢失"));
                return;
            }
            string? dir = Path.GetDirectoryName(e.Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            RollbackApplier.ReplaceWithCopy(src, e.Path);
            if (!string.Equals(SnapshotStore.Sha256File(e.Path), e.Sha, StringComparison.Ordinal))
                errors.Add(e.Path + ": " + I18nCore.Tr("还原后内容校验不一致"));
        }
        catch (Exception ex)
        {
            errors.Add(e.Path + ": " + ex.Message);
        }
    }

    /// <summary>
    /// <paramref name="rels"/> 里各个 region（r.x.z.mca）同目录下、属于该 region 的外置区块 c.*.mcc（相对世界目录，正斜杠）。
    /// 恢复未完成的回滚时用（RC-13）：中断那次新建的 .mcc 不在 intent 里，也要按写前快照处理（清单里没有就删）。
    /// </summary>
    public static List<string> ExternalChunkFiles(string worldDir, IEnumerable<string> rels)
    {
        List<string> result = new List<string>();
        string root = Path.GetFullPath(worldDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (string rel in rels ?? Array.Empty<string>())
        {
            string? full = RollbackPlanner.ResolveSnapshotFilePath(worldDir, rel);
            if (full == null || !IsRegionFile(full, out int rx, out int rz)) continue;
            foreach (string mcc in ExternalFiles(Path.GetDirectoryName(full) ?? "", rx, rz))
            {
                string r = RelOf(root, mcc);
                if (r.Length > 0 && !result.Contains(r, StringComparer.OrdinalIgnoreCase)) result.Add(r);
            }
        }
        return result;
    }

    private static void DeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }

    private static string RelOf(string root, string full)
    {
        string prefix = root + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? full.Substring(prefix.Length).Replace('\\', '/')
            : "";
    }

    /// <summary>r.&lt;x&gt;.&lt;z&gt;.mca（不认别的文件名不算 region）。</summary>
    private static bool IsRegionFile(string path, out int rx, out int rz)
    {
        rx = 0;
        rz = 0;
        string name = Path.GetFileName(path);
        if (!name.EndsWith(".mca", StringComparison.OrdinalIgnoreCase)) return false;
        return RegionFile.TryParseRegionName(name, out rx, out rz);
    }

    /// <summary>同目录下属于这个 region 的外置区块文件 c.&lt;cx&gt;.&lt;cz&gt;.mcc。</summary>
    private static List<string> ExternalFiles(string dir, int rx, int rz)
    {
        List<string> list = new List<string>();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return list;
        foreach (string f in Directory.EnumerateFiles(dir, "c.*.mcc"))
        {
            string name = Path.GetFileName(f);
            string[] parts = name.Substring(0, name.Length - 4).Split('.');
            if (parts.Length == 3 && parts[0] == "c"
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cx)
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cz)
                && cx >> 5 == rx && cz >> 5 == rz)
            {
                list.Add(Path.GetFullPath(f));
            }
        }
        return list;
    }
}

/// <summary>
/// 「回滚进行中」持久标记（&lt;仓库根&gt;/apply-intent.json）的内容：开始写之前落盘，写成功或自动还原完成后删除。
/// 进程在写回中途被杀 / 断电后它还在：<see cref="RollbackService.RecoverPendingApply"/> 凭 <see cref="Before"/> 快照把 <see cref="Files"/> 还原。
/// </summary>
public sealed class PendingApplyInfo
{
    /// <summary>intent 文件本身的完整路径。</summary>
    public string Path = "";
    public string World = "";
    public string WorldPath = "";

    /// <summary>写前快照 id（清单在仓库 sessions/ 下；清单里没有的目标文件 = 写前不存在）。</summary>
    public string Before = "";

    /// <summary>回滚前整档备份 zip 的完整路径（可能为空）。</summary>
    public string BackupZip = "";

    /// <summary>将要写 / 删的文件，世界目录内相对路径（正斜杠）。</summary>
    public List<string> Files = new List<string>();

    /// <summary>开始时间（Unix 毫秒）。</summary>
    public long StartedMs;
}
