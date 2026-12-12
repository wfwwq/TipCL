// 方块名的「形状」近似（写回重算高度图用）。
//
// 为什么只能按名字猜：区块 NBT 里只有方块状态名 + 属性，没有碰撞箱；vanilla 的
// Heightmap 判定走 BlockState.blocksMotion() / isAir()，那要方块注册表才知道。
// 所以这里给一张「无碰撞方块」黑名单：
//   * 命中黑名单 → 不挡路，高度图忽略它；
//   * 没命中 → 一律当挡路。
//
// 已知误差（只影响列顶那一格的 ±1，不影响光照/黑块）：
//   * 黑名单里的方块其实有碰撞（例如 2 层以上的雪、某些版本/模组的按钮压力板）→ 高度图低 1 格；
//   * 不在黑名单里的装饰方块其实没有碰撞（灯笼、蜡烛以外的挂件、模组方块）→ 高度图高 1 格。
// 拿不准的一律不列，宁可偏高。真实存档验证见 ChunkPostWrite.cs 顶部注释。
//
// 流体（水 / 岩浆 / 气泡柱）不算「挡路」，但 vanilla 的 MOTION_BLOCKING 判定是
// `blocksMotion() || !fluidState.isEmpty()`，所以调用方要把流体单独补回来。
// 这一点用真实存档逐列比对过：1.21.1 生成地形（含水）与 26.3 超平坦区块的
// MOTION_BLOCKING 都是「水算挡路」，见 tests/TipCL.Tests/Core/TimeMachine/ChunkPostWriteTests.cs。
using System;
using System.Collections.Generic;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>只依赖方块名与状态的形状判断；未知方块按「挡路」处理。</summary>
public static class BlockShapes
{
    private const string Mc = "minecraft:";

    private static readonly HashSet<string> AirNames = new HashSet<string>(StringComparer.Ordinal)
    {
        Mc + "air", Mc + "cave_air", Mc + "void_air",
    };

    private static readonly HashSet<string> FluidNames = new HashSet<string>(StringComparer.Ordinal)
    {
        Mc + "water", Mc + "lava", Mc + "flowing_water", Mc + "flowing_lava", Mc + "bubble_column",
    };

    /// <summary>
    /// 没有碰撞箱、或碰撞箱不挡运动的方块。宁缺毋滥：拿不准的（灯笼、蜡烛、雪层以外的
    /// 小方块、模组方块）不列，让它们落到「挡路」那边。
    /// </summary>
    private static readonly HashSet<string> NoCollision = new HashSet<string>(StringComparer.Ordinal)
    {
        // 植物 / 花草 / 作物
        Mc + "grass", Mc + "short_grass", Mc + "tall_grass", Mc + "fern", Mc + "large_fern",
        Mc + "dead_bush", Mc + "bush", Mc + "short_dry_grass", Mc + "tall_dry_grass",
        Mc + "dandelion", Mc + "poppy", Mc + "blue_orchid", Mc + "allium", Mc + "azure_bluet",
        Mc + "red_tulip", Mc + "orange_tulip", Mc + "white_tulip", Mc + "pink_tulip",
        Mc + "oxeye_daisy", Mc + "cornflower", Mc + "lily_of_the_valley", Mc + "wither_rose",
        Mc + "torchflower", Mc + "pitcher_plant", Mc + "sunflower", Mc + "lilac",
        Mc + "rose_bush", Mc + "peony", Mc + "wildflowers", Mc + "leaf_litter",
        Mc + "firefly_bush", Mc + "cactus_flower", Mc + "pink_petals",
        Mc + "wheat", Mc + "carrots", Mc + "potatoes", Mc + "beetroots",
        Mc + "torchflower_crop", Mc + "pitcher_crop", Mc + "pumpkin_stem", Mc + "melon_stem",
        Mc + "attached_pumpkin_stem", Mc + "attached_melon_stem",
        Mc + "sugar_cane", Mc + "kelp", Mc + "kelp_plant", Mc + "seagrass", Mc + "tall_seagrass",
        Mc + "vine", Mc + "glow_lichen", Mc + "hanging_roots", Mc + "cave_vines", Mc + "cave_vines_plant",
        Mc + "weeping_vines", Mc + "weeping_vines_plant", Mc + "twisting_vines", Mc + "twisting_vines_plant",
        Mc + "sculk_vein", Mc + "lily_pad", Mc + "sea_pickle", Mc + "frogspawn", Mc + "spore_blossom",
        Mc + "small_dripleaf", Mc + "big_dripleaf_stem",
        Mc + "brown_mushroom", Mc + "red_mushroom", Mc + "crimson_fungus", Mc + "warped_fungus",
        Mc + "nether_wart", Mc + "sweet_berry_bush", Mc + "cocoa",
        Mc + "nether_sprouts", Mc + "warped_roots", Mc + "crimson_roots", Mc + "chorus_flower",
        Mc + "end_rod", Mc + "snow",
        // 火 / 结构空位 / 光源
        Mc + "fire", Mc + "soul_fire", Mc + "structure_void", Mc + "light",
        // 红石与铁轨（都只有很薄的碰撞箱或不挡运动）
        Mc + "redstone_wire", Mc + "tripwire", Mc + "tripwire_hook", Mc + "lever",
        Mc + "rail", Mc + "powered_rail", Mc + "detector_rail", Mc + "activator_rail",
        // 攀爬 / 装饰
        Mc + "ladder", Mc + "scaffolding", Mc + "flower_pot",
        // 后缀规则接不住的单名（没有下划线前缀）
        Mc + "torch", Mc + "wall_torch", Mc + "soul_torch", Mc + "soul_wall_torch",
        Mc + "redstone_torch", Mc + "redstone_wall_torch", Mc + "copper_torch", Mc + "candle",
    };

    /// <summary>按后缀归类的无碰撞方块族（告示牌、按钮、压力板、火把、珊瑚扇、蜡烛、花）。</summary>
    private static readonly string[] NoCollisionSuffixes =
    {
        "_sign", "_sapling", "_button", "_pressure_plate", "_torch",
        "_coral_fan", "_coral_wall_fan", "_candle", "_flower",
    };

    private static readonly string[] NoCollisionPrefixes =
    {
        "potted_",
    };

    /// <summary>三种空气（air / cave_air / void_air）。</summary>
    public static bool IsAir(string name) => name != null && AirNames.Contains(name);

    /// <summary>水、岩浆、气泡柱。它们不挡运动，但算流体（MOTION_BLOCKING 要算上）。</summary>
    public static bool IsFluid(string name) => name != null && FluidNames.Contains(name);

    /// <summary>树叶（MOTION_BLOCKING_NO_LEAVES 要排除）。按名字后缀近似：*_leaves。</summary>
    public static bool IsLeaves(string name)
        => name != null && name.EndsWith("_leaves", StringComparison.Ordinal);

    /// <summary>
    /// 是否有碰撞箱挡运动。未知方块返回 true（保守）：高度图偏高比偏低安全。
    /// </summary>
    public static bool BlocksMotion(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        if (AirNames.Contains(name) || FluidNames.Contains(name)) return false;
        if (NoCollision.Contains(name)) return false;

        string bare = name;
        int bracket = bare.IndexOf('[');
        if (bracket >= 0) bare = bare.Substring(0, bracket);
        foreach (string suffix in NoCollisionSuffixes)
        {
            if (bare.EndsWith(suffix, StringComparison.Ordinal)) return false;
        }
        foreach (string prefix in NoCollisionPrefixes)
        {
            if (bare.StartsWith(Mc + prefix, StringComparison.Ordinal)) return false;
        }
        return true;
    }
}
