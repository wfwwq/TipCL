// 时光机（§11.1）：回滚计划 —— 三方比对 Head / Before / After。
// 只读 Head，不写盘；Applier 拿 PlannedWrite 列表去写，UI 读 Conflicts 提示「哪些地方后来又被改过」。
using System;
using System.Collections.Generic;
using System.IO;

namespace TipCL.Core.Launcher.Rollback;

public static class RollbackPlanner
{
    /// <summary>
    /// 生成回滚计划。
    /// <paramref name="conflictMode"/> 为 "force" 时冲突也写（覆盖玩家后来的改动）；
    /// 其余值一律按 "skip" 处理。<paramref name="maxConflicts"/> 是收集上限，到了就停，
    /// 已收集的写入与冲突照样返回，不抛异常。
    /// </summary>
    public static RollbackPlan Plan(IEnumerable<BlockChange> changes, IBlockReader head,
        string conflictMode = "skip", int maxConflicts = 5000)
        => Plan(changes, null, null, head, null, null, conflictMode, maxConflicts);

    /// <summary>
    /// 方块 + 实体 + 玩家数据一起做三方比对。实体只比 Entities 列表，玩家数据只比文件 sha：
    /// 后两者都按「Head 是 after → 写；Head 是 before → 已是目标；否则冲突」处理。
    /// </summary>
    public static RollbackPlan Plan(IEnumerable<BlockChange>? changes, IEnumerable<EntityChange>? entityChanges,
        IEnumerable<PlayerDataChange>? fileChanges, IBlockReader? head, IEntityReader? entityHead, SnapshotStore? store,
        string conflictMode = "skip", int maxConflicts = 5000)
    {
        RollbackPlan plan = new RollbackPlan { ConflictMode = NormalizeMode(conflictMode) };
        bool force = plan.ConflictMode == "force";
        int limit = Math.Max(0, maxConflicts);
        HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks = new HashSet<(string, int, int)>();

        PlanBlocks(plan, changes, head, force, limit, chunks);
        PlanEntities(plan, entityChanges, entityHead, force, limit, chunks);
        PlanFiles(plan, fileChanges, store, force, limit);
        plan.AffectedChunks = chunks.Count;
        return plan;
    }

    private static void PlanBlocks(RollbackPlan plan, IEnumerable<BlockChange>? changes, IBlockReader? head,
        bool force, int limit, HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks)
    {
        if (changes == null || head == null) return;

        foreach (BlockChange c in changes)
        {
            if (c == null) continue;
            // 方块和方块实体都没变的记录没有回滚意义。
            if (c.Before == c.After && !c.BeChanged) continue;

            int headState = -1;
            byte[]? headBe = null;
            bool missing = false;
            try
            {
                headState = head.GetBlock(c.Dimension, c.X, c.Y, c.Z);
            }
            catch (RollbackChunkMissingException)
            {
                missing = true;
            }

            // 只有 Before/After 的方块实体真的不同才参与比较；否则不去读 Head 的 NBT（省 IO）。
            if (!missing && c.BeChanged)
            {
                try
                {
                    headBe = head.GetBlockEntity(c.Dimension, c.X, c.Y, c.Z);
                }
                catch (RollbackChunkMissingException)
                {
                    missing = true;
                    headState = -1;
                    headBe = null;
                }
            }

            if (!missing && headState == c.After && (!c.BeChanged || BlockChange.ByteEq(headBe, c.BeAfter)))
            {
                AddWrite(plan, c, headState, chunks);
                continue;
            }

            if (!missing && headState == c.Before && (!c.BeChanged || BlockChange.ByteEq(headBe, c.BeBefore)))
            {
                plan.AlreadyDone++;
                continue;
            }

            // 区块缺失（HeadState = -1）与「后来又被改过」一样按冲突算。
            if (force)
            {
                AddWrite(plan, c, missing ? -1 : headState, chunks);
                continue;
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
        bool force, int limit, HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks)
    {
        if (changes == null || head == null) return;
        foreach (EntityChange c in changes)
        {
            if (c == null || !c.Changed) continue;
            byte[]? now = head.GetEntityChunk(c.Dimension, c.ChunkX, c.ChunkZ);
            if (EntityChange.ByteEq(now, c.After))
            {
                plan.EntityWrites.Add(new PlannedEntityWrite { Change = c });
                chunks.Add((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ));
                continue;
            }
            if (EntityChange.ByteEq(now, c.Before))
            {
                plan.AlreadyDone++;
                continue;
            }
            if (force)
            {
                plan.EntityWrites.Add(new PlannedEntityWrite { Change = c });
                chunks.Add((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ));
                continue;
            }
            if (plan.EntityConflicts.Count >= limit) break;
            plan.EntityConflicts.Add(new EntityRollbackConflict { Change = c, HeadEntities = now });
        }
    }

    private static void PlanFiles(RollbackPlan plan, IEnumerable<PlayerDataChange>? changes, SnapshotStore? store,
        bool force, int limit)
    {
        if (changes == null || store == null) return;
        foreach (PlayerDataChange c in changes)
        {
            if (c == null || !c.Changed) continue;
            string headPath = Path.Combine(store.WorldPath, c.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            string now = File.Exists(headPath) ? SnapshotStore.Sha256File(headPath) : "";
            if (string.Equals(now, c.AfterSha, StringComparison.Ordinal))
            {
                plan.FileWrites.Add(new PlannedFileWrite { Change = c });
                continue;
            }
            if (string.Equals(now, c.BeforeSha, StringComparison.Ordinal))
            {
                plan.AlreadyDone++;
                continue;
            }
            if (force)
            {
                plan.FileWrites.Add(new PlannedFileWrite { Change = c });
                continue;
            }
            if (plan.FileConflicts.Count >= limit) break;
            plan.FileConflicts.Add(new FileRollbackConflict { Change = c, HeadSha = now });
        }
    }

    private static void AddWrite(RollbackPlan plan, BlockChange c, int headState,
        HashSet<(string Dimension, int ChunkX, int ChunkZ)> chunks)
    {
        plan.Writes.Add(new PlannedWrite
        {
            Change = c,
            HeadState = headState,
            WriteBe = c.BeChanged,
        });
        chunks.Add((c.Dimension ?? Dimensions.Overworld, c.ChunkX, c.ChunkZ));
    }

    private static string NormalizeMode(string? mode)
    {
        string m = (mode ?? "skip").Trim().ToLowerInvariant();
        return m == "force" ? "force" : "skip";
    }
}
