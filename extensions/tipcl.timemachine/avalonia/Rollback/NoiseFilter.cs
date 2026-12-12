// 噪声过滤（§8）：玩家没动手世界也会变，这些不算「操作」。
// 被判定为自然变化的 Change **不丢弃**（Natural = true），默认不回滚，高级选项里可以一起回滚。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public static class NoiseFilter
{
    private static readonly HashSet<string> CropLike = new HashSet<string>(StringComparer.Ordinal)
    {
        "minecraft:wheat", "minecraft:carrots", "minecraft:potatoes", "minecraft:beetroots",
        "minecraft:nether_wart", "minecraft:cocoa", "minecraft:sweet_berry_bush",
        "minecraft:melon_stem", "minecraft:pumpkin_stem", "minecraft:torchflower_crop",
        "minecraft:pitcher_crop",
    };

    private static readonly HashSet<string> RedstoneProps = new HashSet<string>(StringComparer.Ordinal)
    {
        "power", "powered", "lit", "triggered", "extended", "eye", "in_wall", "east", "west", "north", "south", "waterlogged",
    };

    /// <summary>
    /// 给变化打上 Natural 标记，返回被打上标记的条数。
    /// 打完后再做一遍「火」的修正：方块被烧成火（X→火，按真实变化）旁边的「空气→火」属于同一场火，
    /// 不能留作自然变化，否则回滚烧毁的房子时火还留在原处继续烧。
    /// </summary>
    public static int MarkNatural(IEnumerable<BlockChange> changes, BlockStateTable table)
    {
        List<BlockChange> list = changes as List<BlockChange> ?? new List<BlockChange>(changes);
        int n = 0;
        foreach (BlockChange c in list)
        {
            if (c.Natural) continue;
            if (IsNatural(c, table))
            {
                c.Natural = true;
                n++;
            }
        }
        n -= ReclaimFireNextToBurns(list, table);
        return n;
    }

    private static int ReclaimFireNextToBurns(List<BlockChange> list, BlockStateTable table)
    {
        HashSet<(string, int, int, int)> burns = new HashSet<(string, int, int, int)>();
        foreach (BlockChange c in list)
        {
            if (c.Natural) continue;
            if (IsFire(table.NameOf(c.After)) && !IsAirName(table.NameOf(c.Before))) burns.Add((c.Dimension, c.X, c.Y, c.Z));
        }
        if (burns.Count == 0) return 0;
        int reclaimed = 0;
        foreach (BlockChange c in list)
        {
            if (!c.Natural || !IsFire(table.NameOf(c.After)) || !IsAirName(table.NameOf(c.Before))) continue;
            bool near = false;
            for (int dx = -1; dx <= 1 && !near; dx++)
                for (int dy = -1; dy <= 1 && !near; dy++)
                    for (int dz = -1; dz <= 1 && !near; dz++)
                        near = burns.Contains((c.Dimension, c.X + dx, c.Y + dy, c.Z + dz));
            if (!near) continue;
            c.Natural = false;
            reclaimed++;
        }
        return reclaimed;
    }

    private static bool IsFire(string name) => name == "minecraft:fire" || name == "minecraft:soul_fire";

    private static bool IsAirName(string name) => name == "minecraft:air" || name == "minecraft:cave_air" || name == "minecraft:void_air";

    /// <summary>
    /// 单条变化是不是自然变化。方块实体也一起看：方块规则命中但 BE 有实质变化（不只是计时字段）时不算自然；
    /// 方块没变、BE 只有计时字段变化（熔炉烧着、漏斗冷却、刷怪笼倒计时……）算自然。
    /// </summary>
    public static bool IsNatural(BlockChange c, BlockStateTable table)
    {
        if (c == null || table == null) return false;
        if (c.BeChanged || c.Before == c.After) return BlockEntityNoise.IsNaturalOnly(c, table) || (IsNaturalBlock(c, table) && BeIsNoise(c));
        if (BlockEntityNoise.IsNaturalOnly(c, table)) return true; // 熔炉熄灭这类只有联动属性变了
        return IsNaturalBlock(c, table);
    }

    private static bool BeIsNoise(BlockChange c)
    {
        BeDiffKind kind = BlockEntityNoise.Classify(c.BeBefore, c.BeAfter);
        return kind == BeDiffKind.Same || kind == BeDiffKind.NaturalOnly;
    }

    private static bool IsNaturalBlock(BlockChange c, BlockStateTable table)
    {
        if (c.Before == c.After) return false;
        string before = table.Get(c.Before);
        string after = table.Get(c.After);
        string bn = table.NameOf(c.Before);
        string an = table.NameOf(c.After);
        Dictionary<string, string> bp = Props(before);
        Dictionary<string, string> ap = Props(after);

        // 1.12 及更早的数字 ID 世界：规范串是 minecraft:<1.12 名字>[data=<meta>]，属性只有 data
        if (IsLegacyNatural(bn, an, bp, ap)) return true;

        if (bn == an)
        {
            string name = bn;
            if (CropLike.Contains(name) || name.EndsWith("_crop", StringComparison.Ordinal) || name.EndsWith("_stem", StringComparison.Ordinal))
                return OnlyDiff(bp, ap, "age", "stage", "waterlogged");

            if (name.EndsWith("_sapling", StringComparison.Ordinal) || name == "minecraft:bamboo")
                return OnlyDiff(bp, ap, "stage", "age", "leaves");

            if (name == "minecraft:farmland")
                return OnlyDiff(bp, ap, "moisture");

            if (name.EndsWith("_leaves", StringComparison.Ordinal))
                return OnlyDiff(bp, ap, "distance");

            // 1.12 及更早的数字 ID 树叶：data 的 0x8 位是「待检查腐烂」，游戏自己翻
            if (IsLegacyLeaves(name))
                return LegacyLeafData(bp) is int bd && LegacyLeafData(ap) is int ad && bd != ad && (bd & ~8) == (ad & ~8);

            if (name == "minecraft:water" || name == "minecraft:lava")
                return OnlyDiff(bp, ap, "level", "falling");

            if (name == "minecraft:snow")
                return OnlyDiff(bp, ap, "layers");

            if (name == "minecraft:snow_block" || name == "minecraft:ice" || name == "minecraft:powder_snow")
                return true;

            if (IsRedstone(name) && bp.Count > 0 && ap.Count > 0)
                return OnlyDiff(bp, ap, RedstoneProps.ToArray());
        }

        // 草/菌丝蔓延（1.12 的 minecraft:grass 就是草方块）
        if (bn == "minecraft:dirt" && (an == "minecraft:grass_block" || an == "minecraft:mycelium" || an == "minecraft:grass")) return true;
        if (an == "minecraft:dirt" && (bn == "minecraft:grass_block" || bn == "minecraft:mycelium" || bn == "minecraft:grass")) return true;

        // 叶子腐烂：只有 persistent=false（自然生成的树叶）才会腐烂；玩家放的树叶（persistent=true）消失是玩家拆的。
        if (bn.EndsWith("_leaves", StringComparison.Ordinal) && IsAirName(an))
            return bp.TryGetValue("persistent", out string? persistent) && persistent == "false";
        // 1.12：data 的 0x4 位是「不会腐烂」（玩家放置）
        if (IsLegacyLeaves(bn) && IsAirName(an))
            return LegacyLeafData(bp) is int ld && (ld & 4) == 0;

        // 结冰 / 化冰
        if ((bn == "minecraft:water" && an == "minecraft:ice") || (bn == "minecraft:ice" && an == "minecraft:water")) return true;

        // 火：只有「空气→火」（蔓延 / 雷击）与「火→空气」（熄灭）算自然。
        // 「方块→火」是方块被烧毁，回滚就是要把它恢复，算真实变化；「火→方块」是有人在火上放了东西，同样是真实变化。
        if ((IsFire(bn) && IsAirName(an)) || (IsAirName(bn) && IsFire(an))) return true;

        // 雪融化 / 积雪
        if ((bn == "minecraft:snow" && an == "minecraft:air") || (bn == "minecraft:air" && an == "minecraft:snow")) return true;

        // 藤蔓 / 草蔓延
        if ((bn == "minecraft:vine" && an == "minecraft:air") || (bn == "minecraft:air" && an == "minecraft:vine")) return true;

        return false;
    }

    private static bool IsLegacyLeaves(string name) => name == "minecraft:leaves" || name == "minecraft:leaves2";

    /// <summary>1.12 里同名、只有 data（生长阶段 / 含水量 / 红石强度 / 水位……）会自己变的方块。</summary>
    private static readonly HashSet<string> LegacyDataNatural = new HashSet<string>(StringComparer.Ordinal)
    {
        "minecraft:wheat", "minecraft:carrots", "minecraft:potatoes", "minecraft:beetroots", "minecraft:nether_wart",
        "minecraft:melon_stem", "minecraft:pumpkin_stem", "minecraft:reeds", "minecraft:cactus", "minecraft:chorus_flower",
        "minecraft:farmland", "minecraft:redstone_wire", "minecraft:snow_layer", "minecraft:water", "minecraft:flowing_water",
        "minecraft:lava", "minecraft:flowing_lava", "minecraft:vine", "minecraft:frosted_ice", "minecraft:fire",
    };

    /// <summary>1.12 里靠换方块名表示开关状态的成对方块（data 相同才算同一个方块的自然切换）。</summary>
    private static readonly (string, string)[] LegacyStatePairs =
    {
        ("minecraft:unpowered_repeater", "minecraft:powered_repeater"),
        ("minecraft:redstone_torch", "minecraft:unlit_redstone_torch"),
        ("minecraft:redstone_lamp", "minecraft:lit_redstone_lamp"),
        ("minecraft:redstone_ore", "minecraft:lit_redstone_ore"),
        ("minecraft:furnace", "minecraft:lit_furnace"),
    };

    private static bool IsLegacyProps(Dictionary<string, string> p) => p.Count == 0 || (p.Count == 1 && p.ContainsKey("data"));

    private static bool IsLegacyNatural(string bn, string an, Dictionary<string, string> bp, Dictionary<string, string> ap)
    {
        if (!IsLegacyProps(bp) || !IsLegacyProps(ap)) return false;
        int? bd = LegacyLeafData(bp);
        int? ad = LegacyLeafData(ap);
        if (bd == null || ad == null) return false;
        if (bn == an)
        {
            if (bd == ad) return false;
            if (LegacyDataNatural.Contains(bn)) return true;
            switch (bn)
            {
                case "minecraft:cocoa": return (bd & 3) == (ad & 3);           // 低 2 位朝向，高位是成熟度
                case "minecraft:sapling": return (bd & 7) == (ad & 7);         // 0x8 是生长阶段
                case "minecraft:piston":
                case "minecraft:sticky_piston":
                case "minecraft:unpowered_comparator":
                case "minecraft:powered_comparator":
                    return (bd & ~8) == (ad & ~8); // 0x8 是伸出 / 通电
                case "minecraft:daylight_detector":
                case "minecraft:daylight_detector_inverted":
                    return true; // data 是输出强度
                default: return false;
            }
        }
        foreach ((string a, string b) in LegacyStatePairs)
        {
            if (((bn == a && an == b) || (bn == b && an == a)) && bd == ad) return true;
        }
        if ((bn == "minecraft:unpowered_comparator" && an == "minecraft:powered_comparator")
            || (bn == "minecraft:powered_comparator" && an == "minecraft:unpowered_comparator"))
            return (bd & ~8) == (ad & ~8);
        bool bw = bn == "minecraft:water" || bn == "minecraft:flowing_water";
        bool aw = an == "minecraft:water" || an == "minecraft:flowing_water";
        if (bw && aw) return true;
        bool bl = bn == "minecraft:lava" || bn == "minecraft:flowing_lava";
        bool al = an == "minecraft:lava" || an == "minecraft:flowing_lava";
        if (bl && al) return true;
        if ((bw && (an == "minecraft:ice" || an == "minecraft:frosted_ice")) || (aw && (bn == "minecraft:ice" || bn == "minecraft:frosted_ice"))) return true;
        if ((bn == "minecraft:snow_layer" && IsAirName(an)) || (IsAirName(bn) && an == "minecraft:snow_layer")) return true;
        return false;
    }

    /// <summary>数字 ID 规范串的 meta（minecraft:leaves[data=4]）；meta=0 时规范串不带方括号，按 0。</summary>
    private static int? LegacyLeafData(Dictionary<string, string> props)
    {
        if (props.Count == 0) return 0;
        if (!props.TryGetValue("data", out string? v)) return null;
        return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) ? d : (int?)null;
    }

    private static bool IsRedstone(string name)
    {
        return name == "minecraft:redstone_wire" || name == "minecraft:repeater" || name == "minecraft:comparator"
            || name == "minecraft:lever" || name == "minecraft:redstone_torch" || name == "minecraft:redstone_wall_torch"
            || name == "minecraft:redstone_block" || name == "minecraft:observer" || name == "minecraft:piston"
            || name == "minecraft:sticky_piston" || name == "minecraft:piston_head"
            || name == "minecraft:powered_rail" || name == "minecraft:detector_rail"
            || name == "minecraft:daylight_detector" || name == "minecraft:sculk_sensor"
            || name == "minecraft:calibrated_sculk_sensor" || name == "minecraft:tripwire_hook";
    }

    /// <summary>两个属性表只在给定键上有差别（其余键完全一致，且至少有一处差）。</summary>
    private static bool OnlyDiff(Dictionary<string, string> a, Dictionary<string, string> b, params string[] allowed)
    {
        HashSet<string> set = new HashSet<string>(allowed, StringComparer.Ordinal);
        HashSet<string> keys = new HashSet<string>(a.Keys, StringComparer.Ordinal);
        foreach (string k in b.Keys) keys.Add(k);
        bool diff = false;
        foreach (string k in keys)
        {
            a.TryGetValue(k, out string? av);
            b.TryGetValue(k, out string? bv);
            if (string.Equals(av, bv, StringComparison.Ordinal)) continue;
            if (!set.Contains(k)) return false;
            diff = true;
        }
        return diff;
    }

    public static Dictionary<string, string> Props(string canonical)
    {
        Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.Ordinal);
        int i = canonical.IndexOf('[');
        if (i < 0) return map;
        string inner = canonical.Substring(i + 1).TrimEnd(']');
        foreach (string pair in inner.Split(','))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            map[pair.Substring(0, eq).Trim()] = pair.Substring(eq + 1).Trim();
        }
        return map;
    }

    /// <summary>自然变化在时间线里单独归类，命名用这个。</summary>
    public static string DescribeNatural(IReadOnlyList<BlockChange> changes, BlockStateTable table)
    {
        if (changes.Count == 0) return I18nCore.Tr("自然变化");
        var top = changes.GroupBy(c => table.NameOf(c.After)).OrderByDescending(g => g.Count()).First();
        return I18nCore.Tr("自然变化 · {zh} · {n} 块")
            .Replace("{zh}", NameZh.Of(top.Key))
            .Replace("{n}", changes.Count.ToString(CultureInfo.InvariantCulture));
    }
}

/// <summary>方块名 → 中文常用名。认不出就用注册名（去掉 minecraft:）。</summary>
internal static class NameZh
{
    private static readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["minecraft:oak_planks"] = "橡木木板", ["minecraft:spruce_planks"] = "云杉木板", ["minecraft:birch_planks"] = "白桦木板",
        ["minecraft:jungle_planks"] = "丛林木板", ["minecraft:acacia_planks"] = "金合欢木板", ["minecraft:dark_oak_planks"] = "深色橡木木板",
        ["minecraft:cherry_planks"] = "樱花木板", ["minecraft:mangrove_planks"] = "红树木板",
        ["minecraft:oak_log"] = "橡木原木", ["minecraft:spruce_log"] = "云杉原木", ["minecraft:birch_log"] = "白桦原木",
        ["minecraft:stone"] = "石头", ["minecraft:cobblestone"] = "圆石", ["minecraft:stone_bricks"] = "石砖",
        ["minecraft:deepslate"] = "深板岩", ["minecraft:cobbled_deepslate"] = "深板岩圆石", ["minecraft:blackstone"] = "黑石",
        ["minecraft:glass"] = "玻璃", ["minecraft:glass_pane"] = "玻璃板", ["minecraft:dirt"] = "泥土",
        ["minecraft:grass_block"] = "草方块", ["minecraft:farmland"] = "耕地", ["minecraft:water"] = "水",
        ["minecraft:wheat"] = "小麦", ["minecraft:carrots"] = "胡萝卜", ["minecraft:potatoes"] = "马铃薯",
        ["minecraft:beetroots"] = "甜菜根", ["minecraft:pumpkin"] = "南瓜", ["minecraft:melon"] = "西瓜",
        ["minecraft:sand"] = "沙子", ["minecraft:gravel"] = "沙砾", ["minecraft:snow"] = "雪", ["minecraft:ice"] = "冰",
        ["minecraft:oak_door"] = "橡木门", ["minecraft:oak_stairs"] = "橡木楼梯", ["minecraft:oak_slab"] = "橡木台阶",
        ["minecraft:torch"] = "火把", ["minecraft:lantern"] = "灯笼", ["minecraft:chest"] = "箱子",
        ["minecraft:furnace"] = "熔炉", ["minecraft:crafting_table"] = "工作台", ["minecraft:bed"] = "床",
        ["minecraft:redstone_wire"] = "红石线", ["minecraft:repeater"] = "红石中继器", ["minecraft:piston"] = "活塞",
        ["minecraft:hopper"] = "漏斗", ["minecraft:observer"] = "侦测器", ["minecraft:lever"] = "拉杆",
        ["minecraft:short_grass"] = "草", ["minecraft:grass"] = "草", ["minecraft:fern"] = "蕨",
        ["minecraft:poppy"] = "虞美人", ["minecraft:dandelion"] = "蒲公英", ["minecraft:vine"] = "藤蔓",
        ["minecraft:nether_portal"] = "下界传送门", ["minecraft:obsidian"] = "黑曜石", ["minecraft:netherrack"] = "下界岩",
        ["minecraft:air"] = "空气", ["minecraft:bedrock"] = "基岩",
    };

    public static string Of(string name)
    {
        if (string.IsNullOrEmpty(name)) return "方块";
        if (Map.TryGetValue(name, out string? zh)) return zh;
        int i = name.IndexOf(':');
        return i >= 0 ? name.Substring(i + 1) : name;
    }
}
