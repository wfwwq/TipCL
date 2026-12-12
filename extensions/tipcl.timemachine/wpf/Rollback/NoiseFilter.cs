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

    private static readonly HashSet<string> LeavesProps = new HashSet<string>(StringComparer.Ordinal)
    {
        "distance", "persistent", "waterlogged",
    };

    /// <summary>给变化打上 Natural 标记，返回被打上标记的条数。</summary>
    public static int MarkNatural(IEnumerable<BlockChange> changes, BlockStateTable table)
    {
        int n = 0;
        foreach (BlockChange c in changes)
        {
            if (c.Natural) continue;
            if (IsNatural(c, table))
            {
                c.Natural = true;
                n++;
            }
        }
        return n;
    }

    public static bool IsNatural(BlockChange c, BlockStateTable table)
    {
        string before = table.Get(c.Before);
        string after = table.Get(c.After);
        string bn = table.NameOf(c.Before);
        string an = table.NameOf(c.After);
        Dictionary<string, string> bp = Props(before);
        Dictionary<string, string> ap = Props(after);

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
                return OnlyDiff(bp, ap, LeavesProps.ToArray());

            if (name == "minecraft:water" || name == "minecraft:lava")
                return OnlyDiff(bp, ap, "level", "falling");

            if (name == "minecraft:snow")
                return OnlyDiff(bp, ap, "layers");

            if (name == "minecraft:snow_block" || name == "minecraft:ice" || name == "minecraft:powder_snow")
                return true;

            if (IsRedstone(name) && bp.Count > 0 && ap.Count > 0)
                return OnlyDiff(bp, ap, RedstoneProps.ToArray());
        }

        // 草/菌丝蔓延
        if (bn == "minecraft:dirt" && (an == "minecraft:grass_block" || an == "minecraft:mycelium")) return true;
        if (an == "minecraft:dirt" && (bn == "minecraft:grass_block" || bn == "minecraft:mycelium")) return true;

        // 叶子腐烂
        if (bn.EndsWith("_leaves", StringComparison.Ordinal) && an == "minecraft:air") return true;

        // 结冰 / 化冰
        if ((bn == "minecraft:water" && an == "minecraft:ice") || (bn == "minecraft:ice" && an == "minecraft:water")) return true;

        // 火（自然蔓延/熄灭）
        if (bn == "minecraft:fire" || an == "minecraft:fire") return true;

        // 雪融化 / 积雪
        if ((bn == "minecraft:snow" && an == "minecraft:air") || (bn == "minecraft:air" && an == "minecraft:snow")) return true;

        // 藤蔓 / 草蔓延
        if ((bn == "minecraft:vine" && an == "minecraft:air") || (bn == "minecraft:air" && an == "minecraft:vine")) return true;

        return false;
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
