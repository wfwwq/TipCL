// 时光机（路线 A）：按操作选择性回档 —— 公共数据模型。
// 这里只放类型与纯换算，不放算法：Nbt/Anvil 与 Diff/Cluster/Planner 各自引用本文件，互相不引用。
using System;
using System.Collections.Generic;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>维度标识 ↔ 存档内目录。</summary>
public static class Dimensions
{
    public const string Overworld = "minecraft:overworld";
    public const string Nether = "minecraft:the_nether";
    public const string End = "minecraft:the_end";

    /// <summary>维度标识换成世界目录下的相对目录（不含 region）。</summary>
    public static string DirOf(string dimension)
    {
        string dim = dimension ?? Overworld;
        if (dim == Overworld) return "";
        if (dim == Nether) return "DIM-1";
        if (dim == End) return "DIM1";
        if (dim.StartsWith("minecraft:", StringComparison.Ordinal)) return "dimensions/" + dim;
        return "dimensions/" + dim;
    }

    /// <summary>目录换回维度标识；认不出返回 null。经典布局（region/、DIM-1/）与 26.x 的 dimensions/&lt;ns&gt;/&lt;name&gt;/ 都认。</summary>
    public static string? FromDir(string dir)
    {
        string d = (dir ?? "").Replace('\\', '/').Trim('/');
        if (d.Length == 0 || d == "region") return Overworld;
        if (d == "DIM-1") return Nether;
        if (d == "DIM1") return End;
        if (d.StartsWith("dimensions/", StringComparison.Ordinal))
        {
            string tail = d.Substring("dimensions/".Length);
            if (tail.Length == 0) return null;
            if (tail == "minecraft/overworld") return Overworld;
            if (tail == "minecraft/the_nether") return Nether;
            if (tail == "minecraft/the_end") return End;
            return tail.Replace('/', ':');
        }
        return null;
    }

    /// <summary>维度标识换成 26.x 的 dimensions/&lt;ns&gt;/&lt;name&gt; 相对目录。</summary>
    public static string ModernDirOf(string dimension)
    {
        string dim = dimension ?? Overworld;
        int i = dim.IndexOf(':');
        string ns = i >= 0 ? dim.Substring(0, i) : "minecraft";
        string name = i >= 0 ? dim.Substring(i + 1) : dim;
        return "dimensions/" + ns + "/" + name;
    }

    /// <summary>
    /// 维度在存档里的 region 目录。26.x 把主世界/下界/末地也挪到了 dimensions/&lt;ns&gt;/&lt;name&gt;/region/，
    /// 这里先探测磁盘上真实存在的那个，再退回经典布局。
    /// </summary>
    public static string RegionDir(string worldDir, string dimension)
    {
        string rel = DirOf(dimension);
        string classic = rel.Length == 0 || rel.StartsWith("dimensions/", StringComparison.Ordinal)
            ? System.IO.Path.Combine(worldDir, "region")
            : System.IO.Path.Combine(worldDir, rel.Replace('/', System.IO.Path.DirectorySeparatorChar), "region");
        string modern = System.IO.Path.Combine(worldDir,
            ModernDirOf(dimension).Replace('/', System.IO.Path.DirectorySeparatorChar), "region");
        if (System.IO.Directory.Exists(modern)) return modern;
        if (System.IO.Directory.Exists(classic)) return classic;
        return classic;
    }
}

/// <summary>方块类别（§9.2）。数字值会被写进时间线，别改既有顺序。</summary>
public enum BlockCategory
{
    Other = 0,
    Building = 1,
    Farming = 2,
    Redstone = 3,
    Terrain = 4,
    Decor = 5,
}

/// <summary>单个坐标上的方块变化。<see cref="Before"/> / <see cref="After"/> 是 BlockStateTable 的 id。</summary>
public sealed class BlockChange
{
    public string Dimension = Dimensions.Overworld;
    public int X;
    public int Y;
    public int Z;
    public int Before;
    public int After;

    /// <summary>该坐标回滚时要写回的方块实体 NBT（无压缩大端）；null = 当时没有方块实体。</summary>
    public byte[]? BeBefore;

    /// <summary>会话结束时该坐标的方块实体 NBT；null = 没有。</summary>
    public byte[]? BeAfter;

    /// <summary>被噪声规则认定为自然变化（默认不回滚，但保留在记录里）。</summary>
    public bool Natural;

    /// <summary>路线 B：会话内序号（排序 / 去重）。</summary>
    public long? Seq;

    /// <summary>路线 B：毫秒时间戳。</summary>
    public long? TimeMs;

    /// <summary>路线 B：来源串（player.break / explosion / command / natural …）。</summary>
    public string? Cause;

    /// <summary>路线 B：玩家名（没有就 null）。</summary>
    public string? Actor;

    public int ChunkX => X >> 4;
    public int ChunkZ => Z >> 4;

    public bool BeChanged => !ByteEq(BeBefore, BeAfter);

    public static bool ByteEq(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return a == null && b == null;
        return a.AsSpan().SequenceEqual(b);
    }
}

/// <summary>一个「操作」：一次会话里玩家做的一件事（房子、农田、挖掘……）。</summary>
public sealed class WorldOperation
{
    public string Id = "";
    public string Name = "";

    /// <summary>占比最高的类别，用于命名与上色。</summary>
    public BlockCategory Category = BlockCategory.Other;

    public string Dimension = Dimensions.Overworld;
    public List<BlockChange> Changes = new List<BlockChange>();

    public int Placed;
    public int Removed;

    public int MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

    public Dictionary<BlockCategory, int> CategoryCounts = new Dictionary<BlockCategory, int>();

    /// <summary>出现最多的几种方块（规范名 → 块数），最多 5 条。</summary>
    public List<KeyValuePair<string, int>> TopBlocks = new List<KeyValuePair<string, int>>();

    // —— 混合方案（A+B）加的可选字段：路线 A 产出时留默认值 ——
    public string SessionId = "";
    public OperationKind Kind = OperationKind.Mixed;
    public SourceKind Source = SourceKind.SnapshotDiff;
    public Confidence Confidence = Confidence.Medium;
    public long? StartMs;
    public long? EndMs;
    public string? PlayerUuid;
    public string? PlayerName;

    /// <summary>时间线索引里记录的块数。Changes 还没读进来时用它，读进来后以明细为准。</summary>
    public int CountHint;

    public int BlockCount => Changes.Count > 0 ? Changes.Count : CountHint;

    public void Recompute()
    {
        Placed = 0;
        Removed = 0;
        CategoryCounts.Clear();
        if (Changes.Count == 0)
        {
            MinX = MinY = MinZ = MaxX = MaxY = MaxZ = 0;
            return;
        }
        MinX = MinY = MinZ = int.MaxValue;
        MaxX = MaxY = MaxZ = int.MinValue;
        foreach (BlockChange c in Changes)
        {
            if (c.Before != c.After) { }
            if (MinX > c.X) MinX = c.X;
            if (MaxX < c.X) MaxX = c.X;
            if (MinY > c.Y) MinY = c.Y;
            if (MaxY < c.Y) MaxY = c.Y;
            if (MinZ > c.Z) MinZ = c.Z;
            if (MaxZ < c.Z) MaxZ = c.Z;
        }
        Dimension = Changes[0].Dimension;
    }
}

/// <summary>一次游戏会话（启动前快照 → 退出后 diff）。</summary>
public sealed class SessionRecord
{
    public string Id = "";
    public string WorldName = "";
    public string WorldPath = "";
    public long StartedAt;
    public long EndedAt;

    public int DataVersion;
    public string GameVersion = "";

    /// <summary>这一次是「回滚」而不是玩家游玩：撤销回滚就是再回滚一次。</summary>
    public bool IsRollback;
    public string RollbackOf = "";

    /// <summary>基线快照清单文件名（timemachine/<world>/sessions/ 下）。</summary>
    public string SnapshotId = "";

    public int ChangeCount;
    public int NaturalCount;
    public int NewChunkCount;

    public List<WorldOperation> Operations = new List<WorldOperation>();

    /// <summary>被噪声规则判定为自然变化、不参与聚类的那些 Change（默认不回滚）。</summary>
    public List<BlockChange> NaturalChanges = new List<BlockChange>();

    /// <summary>diff 是否算完；算完但没有变化时也为 true。</summary>
    public bool Analyzed;

    /// <summary>算完 diff 后的说明（错误、暂不支持等）。</summary>
    public string Note = "";

    // —— 混合方案（A+B）——
    public string WorldId = "";
    public SourceKind Source = SourceKind.SnapshotDiff;
    public SessionHealth Health = SessionHealth.Unverified;

    /// <summary>对账发现的「日志没记到的变化」，单独一组，默认不勾选。</summary>
    public List<WorldOperation> Unrecorded = new List<WorldOperation>();

    /// <summary>外部会话：世界里有伴生模组日志，但 TipCL 没有这次会话前的快照（只读展示）。</summary>
    public bool External;
}

/// <summary>冲突：Head 既不是 before 也不是 after。</summary>
public sealed class RollbackConflict
{
    public BlockChange Change = null!;
    public int HeadState;
    public byte[]? HeadBe;
}

/// <summary>一条待写入：把 Head 上的某个坐标写回 before。</summary>
public sealed class PlannedWrite
{
    public BlockChange Change = null!;
    public int HeadState;
    public bool WriteBe;
}

/// <summary>回滚计划（纯数据，UI 与 AI 都读它）。</summary>
public sealed class RollbackPlan
{
    public List<string> OperationIds = new List<string>();
    public List<PlannedWrite> Writes = new List<PlannedWrite>();
    public List<RollbackConflict> Conflicts = new List<RollbackConflict>();

    /// <summary>Head 已经是 before，不需要写。</summary>
    public int AlreadyDone;

    /// <summary>被影响的区块数（按 region 文件分组前的去重计数）。</summary>
    public int AffectedChunks;

    /// <summary>冲突处理策略：skip / force。</summary>
    public string ConflictMode = "skip";

    public int Total => Writes.Count + Conflicts.Count;
}

/// <summary>阈值与保留策略（来自 config.json 的 timemachine.* 键）。</summary>
public sealed class RollbackOptions
{
    public bool Enabled = true;
    public int KeepSessions = 20;
    public int KeepDays = 30;
    public int ClusterGap = 2;
    public int SplitMinBlocks = 30;
    public double SplitMinRatio = 0.15;
    public bool AiNaming = true;

    /// <summary>少于这个块数的小分量并入邻近操作（§9.3）。</summary>
    public int MergeMinBlocks = 8;

    /// <summary>并入邻近操作的最大距离（格）。</summary>
    public int MergeRadius = 6;

    public static RollbackOptions FromConfig()
    {
        RollbackOptions o = new RollbackOptions();
        try
        {
            PyDict cfg = Config.CONFIG.data;
            if (Py.Truthy(cfg.Get("timemachine.enabled"))) o.Enabled = Py.Truthy(cfg.Get("timemachine.enabled"));
            o.KeepSessions = (int)Py.Int(Py.Or(cfg.Get("timemachine.keep_sessions"), (long)o.KeepSessions));
            o.KeepDays = (int)Py.Int(Py.Or(cfg.Get("timemachine.keep_days"), (long)o.KeepDays));
            o.ClusterGap = (int)Py.Int(Py.Or(cfg.Get("timemachine.cluster_gap"), (long)o.ClusterGap));
            o.SplitMinBlocks = (int)Py.Int(Py.Or(cfg.Get("timemachine.split_min_blocks"), (long)o.SplitMinBlocks));
            double ratio = Py.Float(Py.Or(cfg.Get("timemachine.split_min_ratio"), o.SplitMinRatio));
            o.SplitMinRatio = ratio;
            o.AiNaming = Py.Truthy(Py.Or(cfg.Get("timemachine.ai_naming"), true));
        }
        catch (Exception)
        {
            // config 读不出来就用默认值：时光机不该因为配置损坏把启动流程带崩。
        }
        return o;
    }
}

/// <summary>读当前世界（Head）的方块与方块实体。实现见 HeadWorld（WorldDiff 一侧）。</summary>
public interface IBlockReader
{
    /// <summary>读方块状态 id；区块不存在抛 <see cref="RollbackChunkMissingException"/>。</summary>
    int GetBlock(string dimension, int x, int y, int z);

    /// <summary>读方块实体 NBT（无压缩大端）；没有返回 null。</summary>
    byte[]? GetBlockEntity(string dimension, int x, int y, int z);
}

/// <summary>坐标所在区块不存在（世界被删过 / 只读了一部分）。</summary>
public sealed class RollbackChunkMissingException : Exception
{
    public RollbackChunkMissingException(string message) : base(message) { }
}
