// 时光机（§9.2）：操作命名。纯本地模板，不依赖 AI；AI 命名失败或关闭时用它兜底。
// 模板：建造 · 橡木木板为主 · 412 块 / 农田 · 小麦 · 96 块 / 挖掘 · 1,203 块 / 红石 · 中继器 · 12 块。
using System;
using System.Collections.Generic;
using System.Globalization;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public static class OperationNamer
{
    /// <summary>
    /// 给操作起一个中文短名。已经带名字的操作（例如聚类的「零散改动」）原样返回。
    /// 数字用千分位逗号；认不出的方块退回注册名（去掉 minecraft:）。
    /// </summary>
    public static string Name(WorldOperation op, BlockStateTable table)
    {
        if (op == null) return I18nCore.Tr("改动 · {n} 块").Replace("{n}", "0");
        if (!string.IsNullOrEmpty(op.Name)) return op.Name;
        if (table == null) table = BlockStateTable.Shared;

        if (op.Category == BlockCategory.Entity) return EntityName(op);
        if (op.Category == BlockCategory.PlayerData)
            return I18nCore.Tr("玩家数据 · {n} 个文件")
                .Replace("{n}", op.FileCount.ToString(CultureInfo.InvariantCulture));

        int count = op.BlockCount;
        string number = count.ToString("N0", CultureInfo.InvariantCulture);
        if (count == 0) return ChangeName(number);

        // 操作可能来自时间线反序列化，统计字段不一定齐；缺了就地从 Changes 算，命名永远不依赖调用顺序。
        OperationStats.Stats s = OperationStats.Compute(op, table);
        BlockCategory category = op.CategoryCounts.Count > 0 ? op.Category : s.Category;
        string primary = op.TopBlocks.Count > 0 ? op.TopBlocks[0].Key : (s.Top.Count > 0 ? s.Top[0].Key : "");
        return Compose(op, category, primary, s.Placed, s.Removed, number);
    }

    /// <summary>
    /// 只用统计字段（类别、主方块、放置/移除、块数/实体数/文件数）拼出的模板名，不看 <see cref="WorldOperation.Name"/>。
    /// 发给 AI 命名时用它：Name 在多人日志会话里带「玩家名 · 」前缀和时间，不能外发。
    /// </summary>
    public static string TemplateName(WorldOperation op) => TemplateName(op, hideModNames: false);

    /// <summary>
    /// <paramref name="hideModNames"/> 为 true 时（发给 AI）：模组 / 数据包命名空间的方块与实体不带出注册名
    /// （模组方块名可能是整合包作者、服务器、甚至玩家自己起的），只用通用的类别名。
    /// </summary>
    public static string TemplateName(WorldOperation op, bool hideModNames)
    {
        if (op == null) return ChangeName("0");
        if (op.Category == BlockCategory.Entity) return EntityName(op, hideModNames);
        if (op.Category == BlockCategory.PlayerData)
            return I18nCore.Tr("玩家数据 · {n} 个文件").Replace("{n}", op.FileCount.ToString(CultureInfo.InvariantCulture));
        int count = op.BlockCount;
        string number = count.ToString("N0", CultureInfo.InvariantCulture);
        if (count == 0) return ChangeName(number);
        string primary = op.TopBlocks.Count > 0 ? op.TopBlocks[0].Key : "";
        if (hideModNames && !IsVanilla(primary)) primary = "";
        return Compose(op, op.Category, primary, op.Placed, op.Removed, number);
    }

    /// <summary>原版命名空间（没写命名空间的旧名字也算原版）。</summary>
    public static bool IsVanilla(string? registryName)
    {
        string name = registryName ?? "";
        int colon = name.IndexOf(':');
        return colon < 0 || string.Equals(name.Substring(0, colon), "minecraft", StringComparison.Ordinal);
    }

    private static string Compose(WorldOperation op, BlockCategory category, string primary, int placed, int removed, string number)
    {
        string? zh = ChineseName(primary);
        if (zh == "空气") zh = null;

        if (OperationTags.Has(op, OperationTags.Container))
        {
            return zh == null
                ? I18nCore.Tr("容器内容 · {n} 处").Replace("{n}", number)
                : I18nCore.Tr("容器内容 · {zh} · {n} 处").Replace("{zh}", zh).Replace("{n}", number);
        }

        switch (category)
        {
            case BlockCategory.Building:
                if (placed == 0 && removed > 0) return I18nCore.Tr("拆除 · {n} 块").Replace("{n}", number);
                if (zh == null) return ChangeName(number);
                return I18nCore.Tr("建造 · {zh}为主 · {n} 块").Replace("{zh}", zh).Replace("{n}", number);

            case BlockCategory.Farming:
                return zh == null ? ChangeName(number) : I18nCore.Tr("农田 · {zh} · {n} 块").Replace("{zh}", zh).Replace("{n}", number);

            case BlockCategory.Redstone:
                return zh == null ? ChangeName(number) : I18nCore.Tr("红石 · {zh} · {n} 块").Replace("{zh}", zh).Replace("{n}", number);

            case BlockCategory.Terrain:
                if (removed > placed) return I18nCore.Tr("挖掘 · {n} 块").Replace("{n}", number);
                return zh == null ? ChangeName(number) : I18nCore.Tr("地形 · {zh} · {n} 块").Replace("{zh}", zh).Replace("{n}", number);

            case BlockCategory.Decor:
                return zh == null ? ChangeName(number) : I18nCore.Tr("布置 · {zh} · {n} 块").Replace("{zh}", zh).Replace("{n}", number);

            default:
                return zh == null ? ChangeName(number) : I18nCore.Tr("改动 · {zh} · {n} 块").Replace("{zh}", zh).Replace("{n}", number);
        }
    }

    private static string ChangeName(string number) => I18nCore.Tr("改动 · {n} 块").Replace("{n}", number);

    /// <summary>实体操作用「实体 · 僵尸 · 3 只」；认不出的类型归到「生物」。</summary>
    private static string EntityName(WorldOperation op, bool hideModNames = false)
    {
        string raw = op.TopBlocks.Count > 0 ? op.TopBlocks[0].Key : "";
        if (hideModNames && !IsVanilla(raw)) raw = "";
        string type = raw.Length > 0 ? I18nCore.Tr(EntityZh(raw)) : I18nCore.Tr("生物");
        int count = Math.Max(1, op.EntityCount);
        return I18nCore.Tr("实体 · {type} · {n} 只")
            .Replace("{type}", type)
            .Replace("{n}", count.ToString("N0", CultureInfo.InvariantCulture));
    }

    // 只翻译常见实体；认不出的退回注册名（去掉 minecraft:）。表里的值都会过 I18nCore.Tr。
    // i18n:runtime-tr-begin
    private static readonly Dictionary<string, string> EntityNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["minecraft:zombie"] = "僵尸",
        ["minecraft:skeleton"] = "骷髅",
        ["minecraft:creeper"] = "苦力怕",
        ["minecraft:spider"] = "蜘蛛",
        ["minecraft:enderman"] = "末影人",
        ["minecraft:cow"] = "牛",
        ["minecraft:pig"] = "猪",
        ["minecraft:sheep"] = "羊",
        ["minecraft:chicken"] = "鸡",
        ["minecraft:villager"] = "村民",
        ["minecraft:item"] = "掉落物",
        ["minecraft:experience_orb"] = "经验球",
    };
    // i18n:runtime-tr-end

    private static string EntityZh(string name)
    {
        if (EntityNames.TryGetValue(name, out string? zh)) return zh;
        int i = name.IndexOf(':');
        return i >= 0 ? name.Substring(i + 1) : name;
    }

    private static string? ChineseName(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (ZhNames.TryGetValue(name, out string? zh)) return zh;
        string fallback = name.StartsWith("minecraft:", StringComparison.Ordinal) ? name.Substring("minecraft:".Length) : name;
        return fallback.Length == 0 ? null : fallback;
    }

    // 常用方块的中文名（30~60 条即可）。没有的就用注册名，UI 上也不会难看。
    private static readonly Dictionary<string, string> ZhNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["minecraft:air"] = "空气",
        ["minecraft:oak_planks"] = "橡木木板",
        ["minecraft:spruce_planks"] = "云杉木板",
        ["minecraft:birch_planks"] = "白桦木板",
        ["minecraft:jungle_planks"] = "丛林木板",
        ["minecraft:acacia_planks"] = "金合欢木板",
        ["minecraft:dark_oak_planks"] = "深色橡木木板",
        ["minecraft:cherry_planks"] = "樱花木板",
        ["minecraft:bamboo_planks"] = "竹板",
        ["minecraft:crimson_planks"] = "绯红木板",
        ["minecraft:warped_planks"] = "诡异木板",
        ["minecraft:oak_log"] = "橡木原木",
        ["minecraft:spruce_log"] = "云杉原木",
        ["minecraft:birch_log"] = "白桦原木",
        ["minecraft:oak_stairs"] = "橡木楼梯",
        ["minecraft:oak_slab"] = "橡木台阶",
        ["minecraft:oak_door"] = "橡木门",
        ["minecraft:oak_trapdoor"] = "橡木活板门",
        ["minecraft:oak_fence"] = "橡木栅栏",
        ["minecraft:glass"] = "玻璃",
        ["minecraft:glass_pane"] = "玻璃板",
        ["minecraft:dirt"] = "泥土",
        ["minecraft:grass_block"] = "草方块",
        ["minecraft:stone"] = "石头",
        ["minecraft:cobblestone"] = "圆石",
        ["minecraft:deepslate"] = "深板岩",
        ["minecraft:sand"] = "沙子",
        ["minecraft:gravel"] = "沙砾",
        ["minecraft:water"] = "水",
        ["minecraft:lava"] = "岩浆",
        ["minecraft:snow"] = "雪",
        ["minecraft:snow_block"] = "雪块",
        ["minecraft:ice"] = "冰",
        ["minecraft:clay"] = "黏土",
        ["minecraft:bedrock"] = "基岩",
        ["minecraft:obsidian"] = "黑曜石",
        ["minecraft:netherrack"] = "下界岩",
        ["minecraft:end_stone"] = "末地石",
        ["minecraft:sandstone"] = "砂岩",
        ["minecraft:farmland"] = "耕地",
        ["minecraft:wheat"] = "小麦",
        ["minecraft:carrots"] = "胡萝卜",
        ["minecraft:potatoes"] = "马铃薯",
        ["minecraft:beetroots"] = "甜菜根",
        ["minecraft:pumpkin"] = "南瓜",
        ["minecraft:melon"] = "西瓜",
        ["minecraft:sugar_cane"] = "甘蔗",
        ["minecraft:composter"] = "堆肥桶",
        ["minecraft:hay_block"] = "干草捆",
        ["minecraft:sweet_berry_bush"] = "甜浆果丛",
        ["minecraft:redstone_wire"] = "红石线",
        ["minecraft:redstone_torch"] = "红石火把",
        ["minecraft:redstone_lamp"] = "红石灯",
        ["minecraft:repeater"] = "中继器",
        ["minecraft:comparator"] = "比较器",
        ["minecraft:piston"] = "活塞",
        ["minecraft:sticky_piston"] = "黏性活塞",
        ["minecraft:piston_head"] = "活塞头",
        ["minecraft:hopper"] = "漏斗",
        ["minecraft:dropper"] = "投掷器",
        ["minecraft:dispenser"] = "发射器",
        ["minecraft:observer"] = "侦测器",
        ["minecraft:lever"] = "拉杆",
        ["minecraft:torch"] = "火把",
        ["minecraft:lantern"] = "灯笼",
        ["minecraft:sea_lantern"] = "海晶灯",
        ["minecraft:glowstone"] = "萤石",
        ["minecraft:white_wool"] = "白色羊毛",
        ["minecraft:white_concrete"] = "白色混凝土",
        ["minecraft:terracotta"] = "陶瓦",
        ["minecraft:bricks"] = "砖块",
        ["minecraft:stone_bricks"] = "石砖",
        ["minecraft:deepslate_bricks"] = "深板岩砖",
        ["minecraft:blackstone"] = "黑石",
        ["minecraft:copper_block"] = "铜块",
        ["minecraft:iron_block"] = "铁块",
        ["minecraft:gold_block"] = "金块",
        ["minecraft:coal_block"] = "煤炭块",
        ["minecraft:diamond_block"] = "钻石块",
        ["minecraft:emerald_block"] = "绿宝石块",
        ["minecraft:chest"] = "箱子",
        ["minecraft:trapped_chest"] = "陷阱箱",
        ["minecraft:crafting_table"] = "工作台",
        ["minecraft:furnace"] = "熔炉",
        ["minecraft:bookshelf"] = "书架",
        ["minecraft:white_bed"] = "白色床",
        ["minecraft:nether_portal"] = "下界传送门",
    };
}
