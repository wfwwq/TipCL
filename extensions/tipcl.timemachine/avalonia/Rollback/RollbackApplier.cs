// 写回（§12）：只在游戏没运行时动存档；整档备份由调用方先做。
// 逐个 region 文件重写受影响区块，最后紧凑重排 + 原子替换（RegionFile.Save 负责）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public List<string> Errors = new List<string>();
    public bool Ok => Errors.Count == 0;
}

public static class RollbackApplier
{
    /// <summary>
    /// 独占打开世界的 session.lock：游戏在跑时这个文件被 Java 进程锁着。
    /// 成功返回真正持锁的句柄，调用方用完要 Dispose。
    /// </summary>
    public static FileStream? TryAcquireWorldLock(string worldDir)
    {
        string path = Path.Combine(worldDir, "session.lock");
        try
        {
            Directory.CreateDirectory(worldDir);
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// 执行回滚计划。先做三方比对的二次校验（写之前再读一次 Head），
    /// 然后按 region 分组改写。任何异常都记进 Errors，不吞掉。
    /// </summary>
    public static RollbackApplyResult Apply(RollbackPlan plan, string worldDir, BlockStateTable table,
        Action<string, long, long>? onProgress = null, bool verifyHead = true, SnapshotStore? store = null)
    {
        RollbackApplyResult result = new RollbackApplyResult();
        if (!plan.HasWork) return result;

        HeadWorld head = new HeadWorld(worldDir, table);
        try
        {
            if (verifyHead)
            {
                int drifted = 0;
                foreach (PlannedWrite w in plan.Writes)
                {
                    try
                    {
                        int now = head.GetBlock(w.Change.Dimension, w.Change.X, w.Change.Y, w.Change.Z);
                        if (now != w.HeadState) drifted++;
                    }
                    catch (RollbackChunkMissingException)
                    {
                        drifted++;
                    }
                }
                foreach (PlannedEntityWrite w in plan.EntityWrites)
                {
                    byte[]? now = head.GetEntityChunk(w.Change.Dimension, w.Change.ChunkX, w.Change.ChunkZ);
                    if (!EntityChange.ByteEq(now, w.Change.After)) drifted++;
                }
                drifted += CountFileDrift(plan.FileWrites, worldDir);
                if (drifted > 0)
                {
                    result.Errors.Add($"写回前复核发现 {drifted} 处状态已改变，已中止（请重新生成回滚计划）");
                    return result;
                }
            }
        }
        finally
        {
            head.Dispose();
        }

        var byRegion = plan.Writes
            .GroupBy(w => new
            {
                Dim = w.Change.Dimension,
                Rx = w.Change.X >> 9,
                Rz = w.Change.Z >> 9,
            })
            .ToList();
        var entityRegions = plan.EntityWrites
            .GroupBy(w => new
            {
                Dim = w.Change.Dimension,
                Rx = w.Change.ChunkX >> 5,
                Rz = w.Change.ChunkZ >> 5,
            })
            .ToList();
        long total = byRegion.Count + entityRegions.Count + plan.FileWrites.Count;
        long done = 0;

        foreach (var regionGroup in byRegion)
        {
            string path = Path.Combine(Dimensions.RegionDir(worldDir, regionGroup.Key.Dim),
                "r." + regionGroup.Key.Rx + "." + regionGroup.Key.Rz + ".mca");
            if (!File.Exists(path))
            {
                result.Errors.Add("区域文件不存在: " + path);
                onProgress?.Invoke(Path.GetFileName(path), ++done, total);
                continue;
            }
            try
            {
                using RegionFile region = RegionFile.Open(path);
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
                        result.Errors.Add($"区块不存在，跳过: {regionGroup.Key.Dim} {chunkGroup.Key.Cx},{chunkGroup.Key.Cz}");
                        continue;
                    }
                    byte[]? raw = region.ReadChunkRaw(lx, lz);
                    if (raw == null)
                    {
                        result.Errors.Add($"区块读不出来: {regionGroup.Key.Dim} {chunkGroup.Key.Cx},{chunkGroup.Key.Cz}");
                        continue;
                    }
                    DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table);
                    foreach (PlannedWrite w in chunkGroup)
                    {
                        chunk.SetBlock(w.Change.X & 15, w.Change.Y, w.Change.Z & 15, w.Change.Before);
                        result.BlocksWritten++;
                        if (w.WriteBe)
                        {
                            ApplyBlockEntity(chunk.Root, w.Change);
                            result.BlockEntitiesWritten++;
                        }
                    }
                    // 方块变了，随区块存的光照数组和高度图就都过期了（§12.4）：
                    // 删掉每个 section 的 SkyLight/BlockLight 并置 isLightOn=0，让游戏重算光照；
                    // 再按写回后的方块重算 Heightmaps，避免客户端按旧高度算天空。
                    ChunkPostWrite.Prepare(chunk);
                    NbtCompound outRoot = ChunkCodec.Encode(chunk, table);
                    byte compression = region.CompressionType(lx, lz);
                    if (compression == 0) compression = 2;
                    region.SetChunk(lx, lz, NbtIo.Write(outRoot), compression);
                }
                region.Save();
                result.RegionsTouched++;
            }
            catch (Exception ex)
            {
                result.Errors.Add(Path.GetFileName(path) + ": " + ex.Message);
            }
            onProgress?.Invoke(Path.GetFileName(path), ++done, total);
        }

        ApplyEntities(plan.EntityWrites, worldDir, result, (name) => onProgress?.Invoke(name, ++done, total));
        ApplyFiles(plan.FileWrites, worldDir, store, result, (name) => onProgress?.Invoke(name, ++done, total));
        return result;
    }

    private static int CountFileDrift(IEnumerable<PlannedFileWrite> writes, string worldDir)
    {
        int drifted = 0;
        foreach (PlannedFileWrite w in writes)
        {
            string path = Path.Combine(worldDir, w.Change.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            string now = File.Exists(path) ? SnapshotStore.Sha256File(path) : "";
            if (!string.Equals(now, w.Change.AfterSha, StringComparison.Ordinal)) drifted++;
        }
        return drifted;
    }

    /// <summary>实体回滚：只替换区块的 Entities 键，区块其它数据（方块、光照等）原样保留。</summary>
    private static void ApplyEntities(List<PlannedEntityWrite> writes, string worldDir, RollbackApplyResult result,
        Action<string> progress)
    {
        foreach (var regionGroup in writes.GroupBy(w => new
        {
            Dim = w.Change.Dimension,
            Rx = w.Change.ChunkX >> 5,
            Rz = w.Change.ChunkZ >> 5,
        }))
        {
            string path = Path.Combine(Dimensions.EntityDir(worldDir, regionGroup.Key.Dim),
                "r." + regionGroup.Key.Rx + "." + regionGroup.Key.Rz + ".mca");
            if (!File.Exists(path))
            {
                result.Errors.Add(I18nCore.Tr("实体区域文件不存在：{path}").Replace("{path}", path));
                progress(Path.GetFileName(path));
                continue;
            }
            try
            {
                using RegionFile region = RegionFile.Open(path);
                foreach (var chunkGroup in regionGroup.GroupBy(w => new
                {
                    Cx = w.Change.ChunkX,
                    Cz = w.Change.ChunkZ,
                }))
                {
                    int lx = chunkGroup.Key.Cx & 31;
                    int lz = chunkGroup.Key.Cz & 31;
                    if (!region.HasChunk(lx, lz))
                    {
                        result.Errors.Add(I18nCore.Tr("实体区块不存在，跳过：{dim} {cx},{cz}")
                        .Replace("{dim}", regionGroup.Key.Dim)
                        .Replace("{cx}", chunkGroup.Key.Cx.ToString())
                        .Replace("{cz}", chunkGroup.Key.Cz.ToString()));
                        continue;
                    }
                    byte[]? raw = region.ReadChunkRaw(lx, lz);
                    if (raw == null)
                    {
                        result.Errors.Add(I18nCore.Tr("实体区块读不出来：{dim} {cx},{cz}")
                        .Replace("{dim}", regionGroup.Key.Dim)
                        .Replace("{cx}", chunkGroup.Key.Cx.ToString())
                        .Replace("{cz}", chunkGroup.Key.Cz.ToString()));
                        continue;
                    }
                    NbtCompound root = (NbtCompound)NbtIo.Read(raw);
                    PlannedEntityWrite first = chunkGroup.First();
                    root.Set("Entities", EntityDiff.EntitiesOf(first.Change.Before));
                    byte compression = region.CompressionType(lx, lz);
                    if (compression == 0 || compression == 4) compression = 2;
                    region.SetChunk(lx, lz, NbtIo.Write(root), compression);
                    result.EntityChunksWritten++;
                    foreach (PlannedEntityWrite w in chunkGroup) result.EntitiesWritten += w.Change.EntityCount;
                }
                region.Save();
                result.EntityRegionsTouched++;
            }
            catch (Exception ex)
            {
                result.Errors.Add(Path.GetFileName(path) + ": " + ex.Message);
            }
            progress(Path.GetFileName(path));
        }
    }

    /// <summary>玩家数据回滚：整文件从快照对象库复制；BeforeSha 为空就删除（会话前没有这个文件）。</summary>
    private static void ApplyFiles(List<PlannedFileWrite> writes, string worldDir, SnapshotStore? store,
        RollbackApplyResult result, Action<string> progress)
    {
        foreach (PlannedFileWrite w in writes)
        {
            string rel = w.Change.RelativePath.Replace('\\', '/');
            string path = Path.Combine(worldDir, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (w.Change.BeforeSha.Length == 0)
                {
                    if (File.Exists(path)) File.Delete(path);
                    result.FilesWritten++;
                }
                else
                {
                    if (store == null)
                    {
                        result.Errors.Add(I18nCore.Tr("没有快照仓库，无法恢复：{path}").Replace("{path}", rel));
                        continue;
                    }
                    string src = store.ResolveObjectPath(w.Change.BeforeSha);
                    if (!File.Exists(src))
                    {
                        result.Errors.Add(I18nCore.Tr("快照内容块丢失：{path}").Replace("{path}", rel));
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    string tmp = path + ".tm-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    File.Copy(src, tmp, overwrite: true);
                    try { File.Move(tmp, path, overwrite: true); }
                    catch (IOException)
                    {
                        if (File.Exists(tmp)) File.Delete(tmp);
                        throw;
                    }
                    result.FilesWritten++;
                }
            }
            catch (Exception ex)
            {
                result.Errors.Add(rel + ": " + ex.Message);
            }
            progress(rel);
        }
    }

    /// <summary>把某个坐标的方块实体换成 BeBefore（null = 删掉）。</summary>
    private static void ApplyBlockEntity(NbtCompound root, BlockChange change)
    {
        NbtList old = LegacyChunkCodec.BlockEntityList(root) ?? new NbtList(NbtTagType.Compound);
        NbtList next = new NbtList(NbtTagType.Compound);
        foreach (NbtTag t in old.Items)
        {
            if (t is NbtCompound be
                && be.GetInt("x", int.MinValue) == change.X
                && be.GetInt("y", int.MinValue) == change.Y
                && be.GetInt("z", int.MinValue) == change.Z)
            {
                continue;
            }
            next.Add(t);
        }
        if (change.BeBefore != null)
        {
            NbtTag parsed = NbtIo.Read(change.BeBefore);
            if (parsed is NbtCompound be)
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
