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
// 「流体状态非空」不只看名字：含水方块（waterlogged=true）与海带/海草/气泡柱的流体状态都是水，
// 要用带属性的规范串判断（HasFluid），只看名字会漏掉它们（B-P1-5）。
// 1.12 及更早的数字 ID 格式另有一张按光照不透明度的表（LegacyBlocksLight），名字含义也不同
// （1.12 的 grass 是草方块、snow 是雪块），不能套用本表。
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

    /// <summary>流体状态恒为水源的方块（原版 LiquidBlockContainer + 固定水源）：海带、海草、气泡柱。</summary>
    private static readonly HashSet<string> AlwaysWaterNames = new HashSet<string>(StringComparer.Ordinal)
    {
        Mc + "kelp", Mc + "kelp_plant", Mc + "seagrass", Mc + "tall_seagrass", Mc + "bubble_column",
    };

    /// <summary>
    /// 这个状态（规范串，可带 [属性]）的流体状态是否非空：水/岩浆本身、海带海草气泡柱、以及 waterlogged=true 的
    /// 含水方块。原版 MOTION_BLOCKING 用的就是 <c>blocksMotion() || !getFluidState().isEmpty()</c>。
    /// </summary>
    public static bool HasFluid(string state)
    {
        if (string.IsNullOrEmpty(state)) return false;
        string bare = BaseName(state);
        if (FluidNames.Contains(bare) || AlwaysWaterNames.Contains(bare)) return true;
        return PropertyIs(state, "waterlogged", "true");
    }

    /// <summary>
    /// 该状态要排的流体刻 id；没有流体返回 null。1.13+：水源/含水/海带等 = minecraft:water，
    /// level&gt;0 的水 = minecraft:flowing_water（岩浆同理），原版 tickFluid 要求刻的流体类型与格子上的一致。
    /// 1.12 及更早：只有流动水/岩浆（8/10）的方块刻有用（静止液体的 updateTick 什么都不做）。
    /// </summary>
    public static string? FluidTickId(string state, ChunkFormat format)
    {
        if (string.IsNullOrEmpty(state)) return null;
        string bare = BaseName(state);
        if (format == ChunkFormat.Numeric)
        {
            if (bare == Mc + "flowing_water") return Mc + "flowing_water";
            if (bare == Mc + "flowing_lava") return Mc + "flowing_lava";
            return null;
        }
        if (bare == Mc + "water" || bare == Mc + "lava")
        {
            string level = PropertyValue(state, "level") ?? "0";
            string kind = bare.Substring(Mc.Length);
            return level == "0" ? Mc + kind : Mc + "flowing_" + kind;
        }
        if (bare == Mc + "flowing_water" || bare == Mc + "flowing_lava") return bare;
        if (AlwaysWaterNames.Contains(bare) || PropertyIs(state, "waterlogged", "true")) return Mc + "water";
        return null;
    }

    private static string BaseName(string state)
    {
        int i = state.IndexOf('[');
        return i < 0 ? state : state.Substring(0, i);
    }

    private static bool PropertyIs(string state, string key, string value)
        => string.Equals(PropertyValue(state, key), value, StringComparison.Ordinal);

    /// <summary>从规范串 name[k=v,k2=v2] 里取属性值；没有返回 null。</summary>
    private static string? PropertyValue(string state, string key)
    {
        int br = state.IndexOf('[');
        if (br < 0 || !state.EndsWith("]", StringComparison.Ordinal)) return null;
        string inner = state.Substring(br + 1, state.Length - br - 2);
        foreach (string pair in inner.Split(','))
        {
            int eq = pair.IndexOf('=');
            if (eq == key.Length && string.CompareOrdinal(pair, 0, key, 0, eq) == 0)
            {
                return pair.Substring(eq + 1);
            }
        }
        return null;
    }

    // ————— 1.12 及更早（数字 ID 格式）—————

    /// <summary>
    /// 1.12.2 里光照不透明度为 0 的方块（按 1.12 注册名，不带 minecraft: 前缀）。
    /// 1.12 的 Level.HeightMap 不是碰撞高度图，而是「从上往下第一个 getLightOpacity() &gt; 0 的方块 Y + 1」
    /// （Chunk.generateHeightMap / relightBlock）。所以这里按光照不透明度判断，和 1.13+ 的碰撞口径不同：
    ///   * grass(2) 是草方块、snow(80) 是雪块：不透明（255）；
    ///   * tallgrass(31)、snow_layer(78)、玻璃、栅栏、火把、箱子等：透明（0）；
    ///   * 水/冰 3、树叶/蜘蛛网 1：大于 0，算进高度图；楼梯/台阶/耕地/草径 255。
    /// 不在表里的（含模组 ID legacy:id_N）一律按不透明处理，与原表「未知按挡路」同口径。
    /// </summary>
    private static readonly HashSet<string> LegacyTransparent = new HashSet<string>(StringComparer.Ordinal)
    {
        "air", "sapling", "flowing_lava", "lava", "glass", "bed", "golden_rail", "detector_rail",
        "tallgrass", "deadbush", "piston_head", "piston_extension", "yellow_flower", "red_flower",
        "brown_mushroom", "red_mushroom", "torch", "fire", "mob_spawner", "chest", "redstone_wire",
        "wheat", "standing_sign", "wooden_door", "ladder", "rail", "wall_sign", "lever",
        "stone_pressure_plate", "iron_door", "wooden_pressure_plate", "unlit_redstone_torch",
        "redstone_torch", "stone_button", "snow_layer", "cactus", "reeds", "fence", "portal", "cake",
        "unpowered_repeater", "powered_repeater", "stained_glass", "trapdoor", "iron_bars", "glass_pane",
        "pumpkin_stem", "melon_stem", "vine", "fence_gate", "waterlily", "nether_brick_fence",
        "nether_wart", "enchanting_table", "brewing_stand", "cauldron", "end_portal", "end_portal_frame",
        "dragon_egg", "cocoa", "ender_chest", "tripwire_hook", "tripwire", "beacon", "cobblestone_wall",
        "flower_pot", "carrots", "potatoes", "wooden_button", "skull", "anvil", "trapped_chest",
        "light_weighted_pressure_plate", "heavy_weighted_pressure_plate", "unpowered_comparator",
        "powered_comparator", "daylight_detector", "hopper", "activator_rail", "stained_glass_pane",
        "slime", "barrier", "iron_trapdoor", "carpet", "double_plant", "standing_banner", "wall_banner",
        "daylight_detector_inverted", "spruce_fence_gate", "birch_fence_gate", "jungle_fence_gate",
        "dark_oak_fence_gate", "acacia_fence_gate", "spruce_fence", "birch_fence", "jungle_fence",
        "dark_oak_fence", "acacia_fence", "spruce_door", "birch_door", "jungle_door", "acacia_door",
        "dark_oak_door", "end_rod", "chorus_plant", "chorus_flower", "beetroots", "end_gateway",
        "structure_void",
    };

    /// <summary>1.12 数字 ID 格式的状态（minecraft:&lt;1.12 名&gt;[data=n] 或 legacy:id_N）是否挡光（opacity &gt; 0）。</summary>
    public static bool LegacyBlocksLight(string state)
    {
        if (string.IsNullOrEmpty(state)) return false;
        string bare = BaseName(state);
        if (!bare.StartsWith(Mc, StringComparison.Ordinal)) return true; // legacy:id_N / 模组
        string name = bare.Substring(Mc.Length);
        if (name.EndsWith("_shulker_box", StringComparison.Ordinal)) return false;
        return !LegacyTransparent.Contains(name);
    }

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
