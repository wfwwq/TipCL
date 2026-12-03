// 方案 0：区块级回档（总览 §2 方案 0）。从快照里把选中的区块整块恢复。
// 粒度是 16×16 整列，用不了聚类时的兜底；实现只需 RegionFile 读写，不解码方块。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public static class ChunkRollback
{
    /// <summary>
    /// 把 <paramref name="chunks"/> 里列出的区块恢复到基线快照。
    /// 返回写回的区块数；缺失的区块记进 Errors。
    /// </summary>
    public static RollbackApplyResult RestoreFromSnapshot(string worldDir, string dimension,
        IEnumerable<(int ChunkX, int ChunkZ)> chunks, SnapshotManifest manifest, SnapshotStore store)
    {
        RollbackApplyResult result = new RollbackApplyResult();
        string regionRel = Dimensions.DirOf(dimension);
        regionRel = regionRel.Length == 0 ? "region" : regionRel + "/region";

        foreach (var group in chunks.GroupBy(c => (Rx: c.ChunkX >> 5, Rz: c.ChunkZ >> 5)))
        {
            string rel = regionRel + "/r." + group.Key.Rx + "." + group.Key.Rz + ".mca";
            if (!manifest.Files.TryGetValue(rel, out SnapshotFile? sf))
            {
                result.Errors.Add("基线快照里没有这个区域: " + rel);
                continue;
            }
            string basePath = store.ObjectPath(sf.Sha);
            if (!File.Exists(basePath))
            {
                result.Errors.Add("快照内容块丢失: " + basePath);
                continue;
            }
            string headPath = Path.Combine(worldDir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(headPath))
            {
                result.Errors.Add("当前世界没有这个区域: " + rel);
                continue;
            }
            try
            {
                using RegionFile baseRegion = RegionFile.Open(basePath);
                using RegionFile headRegion = RegionFile.Open(headPath);
                foreach ((int cx, int cz) in group)
                {
                    int lx = cx & 31;
                    int lz = cz & 31;
                    if (!baseRegion.HasChunk(lx, lz))
                    {
                        result.Errors.Add($"基线里没有区块 {dimension} {cx},{cz}（新生成？）");
                        continue;
                    }
                    byte[]? raw = baseRegion.ReadChunkRaw(lx, lz);
                    if (raw == null)
                    {
                        result.Errors.Add($"基线区块读不出来 {dimension} {cx},{cz}");
                        continue;
                    }
                    byte compression = headRegion.HasChunk(lx, lz) ? headRegion.CompressionType(lx, lz) : (byte)2;
                    if (compression == 0 || compression == 4) compression = 2;
                    headRegion.SetChunk(lx, lz, raw, compression);
                    result.BlocksWritten++;
                }
                headRegion.Save();
                result.RegionsTouched++;
            }
            catch (Exception ex)
            {
                result.Errors.Add(Path.GetFileName(headPath) + ": " + ex.Message);
            }
        }
        return result;
    }
}
