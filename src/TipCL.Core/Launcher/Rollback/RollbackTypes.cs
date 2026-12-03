// 时光机 · 共享数据模型（设计稿 §3 术语、§5.4 维度目录、§7 Change 的紧凑结构；实施计划 §2）。
//
// Wave 1 只放格式层之后各波次都要用的三个类型：维度、方块变化、方块实体变化。
// 后续波次（WorldSession / WorldOperation / RollbackPlan 等）在本文件追加，已有字段只增不改。
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>
/// 一个维度。RegionRoot 是相对世界目录的 region 目录，例如 "region" / "DIM-1/region" /
/// "DIM1/region" / "dimensions/&lt;ns&gt;/&lt;name&gt;/region"。
/// </summary>
public sealed class DimensionInfo
{
    /// <summary>维度 id，例如 minecraft:overworld。</summary>
    public string Id;

    /// <summary>相对世界目录的 region 目录（用 / 分隔）。</summary>
    public string RegionRoot;

    /// <summary>界面显示名。</summary>
    public string DisplayName;
}

/// <summary>
/// 一个方块坐标的变化。Dim 是 DimensionInfo 在会话里的索引；Before/After 是 BlockStateTable 的 id。
/// Before == After 不会出现在结果里。整段缺失（section 不存在）按 air 处理。
/// </summary>
public readonly struct BlockChange
{
    public readonly int Dim;
    public readonly int X, Y, Z;
    public readonly int Before, After;

    public BlockChange(int dim, int x, int y, int z, int before, int after)
    {
        Dim = dim;
        X = x;
        Y = y;
        Z = z;
        Before = before;
        After = after;
    }
}

/// <summary>方块实体变化（箱子内容、告示牌文字等）。Before/After 为 null 表示该坐标原来/现在没有方块实体。</summary>
public sealed class BlockEntityChange
{
    public int Dim;
    public int X, Y, Z;
    public NbtCompound? Before;
    public NbtCompound? After;
}
