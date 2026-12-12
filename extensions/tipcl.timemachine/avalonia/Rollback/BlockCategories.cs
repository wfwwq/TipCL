// 时光机（§9.2）：方块 → 类别（建筑 / 农业 / 红石 / 地形 / 装饰 / 其他）。
// 规则表按「先命中者胜」排列：红石、农业、装饰这些具体功能方块在前，建筑/地形兜底在后。
// timemachine/block_categories.json 存在时，文件里的规则插到内置表前面（文件优先、内置兜底），
// 不是整表替换 —— 用户只想改一两条时不用把整张表抄一遍。文件缺失或解析失败一律回退内置表。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>方块归类的纯逻辑：<see cref="Classify"/> 不读盘，规则表只在首次使用时加载一次。</summary>
public static class BlockCategories
{
    private const string Mc = "minecraft:";

    private static readonly object Gate = new object();

    private static readonly ConcurrentDictionary<string, BlockCategory> Cache =
        new ConcurrentDictionary<string, BlockCategory>(StringComparer.Ordinal);

    private static RuleSet? _rules;

    private static string _rulesPath = PPath.Join(Utils.ROOT, "timemachine", "block_categories.json");

    /// <summary>
    /// 覆盖规则文件路径，默认 &lt;启动器数据目录&gt;/timemachine/block_categories.json。
    /// <see cref="string.Empty"/> 或 null 表示禁用覆盖（只用内置表）。
    /// App 可以把它指到实例/存档目录；改完会自动清缓存。
    /// </summary>
    public static string RulesPath
    {
        get => _rulesPath;
        set
        {
            _rulesPath = value ?? string.Empty;
            Reload();
        }
    }

    /// <summary>丢掉已加载的规则与缓存，下次 <see cref="Classify"/> 重新读盘。</summary>
    public static void Reload()
    {
        lock (Gate)
        {
            _rules = null;
            Cache.Clear();
        }
    }

    /// <summary>方块状态 id → 类别。非 minecraft: 命名空间一律 Other；认不出也归 Other。</summary>
    public static BlockCategory Classify(BlockStateTable table, int stateId)
    {
        if (table == null) return BlockCategory.Other;
        string name = table.NameOf(stateId);
        if (string.IsNullOrEmpty(name)) return BlockCategory.Other;
        if (!name.StartsWith(Mc, StringComparison.Ordinal)) return BlockCategory.Other;
        if (Cache.TryGetValue(name, out BlockCategory cached)) return cached;

        RuleSet rules = Rules;
        BlockCategory result;
        if (!rules.Exact.TryGetValue(name, out result))
        {
            result = BlockCategory.Other;
            foreach (Rule r in rules.Wild)
            {
                if (WildcardMatch(name, r.Pattern))
                {
                    result = r.Category;
                    break;
                }
            }
        }
        Cache[name] = result;
        return result;
    }

    private static RuleSet Rules
    {
        get
        {
            RuleSet? rules = _rules;
            if (rules != null) return rules;
            lock (Gate)
            {
                return _rules ??= Load();
            }
        }
    }

    private static RuleSet Load()
    {
        RuleSet builtin = BuildBuiltin();
        string path = _rulesPath;
        if (string.IsNullOrEmpty(path)) return builtin;
        try
        {
            if (!File.Exists(path)) return builtin;
            RuleSet? custom = ParseRules(File.ReadAllText(path));
            if (custom == null) return builtin;
            // 文件规则优先：把它们插到内置规则前面，同一条方块以文件为准。
            RuleSet merged = new RuleSet();
            foreach (KeyValuePair<string, BlockCategory> kv in custom.Exact) merged.Exact[kv.Key] = kv.Value;
            merged.Wild.AddRange(custom.Wild);
            foreach (KeyValuePair<string, BlockCategory> kv in builtin.Exact)
            {
                if (!merged.Exact.ContainsKey(kv.Key)) merged.Exact[kv.Key] = kv.Value;
            }
            merged.Wild.AddRange(builtin.Wild);
            return merged;
        }
        catch (Exception)
        {
            // 规则文件写坏了不该把时光机带崩：退回内置表。
            return builtin;
        }
    }

    /// <summary>
    /// 解析 <c>{ "Building": ["*_planks", "minecraft:glass"], "农业": ["wheat"] }</c>。
    /// 类别名支持枚举名（大小写不敏感）与中文别名；解析不出任何规则返回 null。
    /// </summary>
    internal static RuleSet? ParseRules(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        object parsed;
        try
        {
            parsed = PyJson.Loads(json);
        }
        catch (Exception)
        {
            return null;
        }
        if (parsed is not PyDict dict) return null;

        RuleSet set = new RuleSet();
        bool any = false;
        foreach (KeyValuePair<string, object> entry in dict)
        {
            BlockCategory cat = ParseCategory(entry.Key);
            if (cat == BlockCategory.Other && !IsOtherName(entry.Key)) continue;
            if (entry.Value is not List<object> items) continue;
            foreach (object item in items)
            {
                string? pattern = item as string;
                if (string.IsNullOrWhiteSpace(pattern)) continue;
                string normalized = Normalize(pattern);
                if (normalized.Length == 0) continue;
                if (normalized.IndexOf('*') >= 0 || normalized.IndexOf('?') >= 0) set.Wild.Add(new Rule(normalized, cat));
                else set.Exact[normalized] = cat;
                any = true;
            }
        }
        return any ? set : null;
    }

    private static bool IsOtherName(string key)
    {
        string k = (key ?? "").Trim();
        return k.Equals("Other", StringComparison.OrdinalIgnoreCase) || k == "其他" || k == "其它";
    }

    private static BlockCategory ParseCategory(string key)
    {
        string k = (key ?? "").Trim();
        if (k.Length == 0) return BlockCategory.Other;
        if (k.Equals("Building", StringComparison.OrdinalIgnoreCase) || k == "建筑") return BlockCategory.Building;
        if (k.Equals("Farming", StringComparison.OrdinalIgnoreCase) || k == "农业" || k == "农田") return BlockCategory.Farming;
        if (k.Equals("Redstone", StringComparison.OrdinalIgnoreCase) || k == "红石") return BlockCategory.Redstone;
        if (k.Equals("Terrain", StringComparison.OrdinalIgnoreCase) || k == "地形") return BlockCategory.Terrain;
        if (k.Equals("Decor", StringComparison.OrdinalIgnoreCase) || k == "装饰") return BlockCategory.Decor;
        return BlockCategory.Other;
    }

    /// <summary>没写命名空间的精确规则默认补 minecraft:（"glass" 当 "minecraft:glass"）。</summary>
    private static string Normalize(string pattern)
    {
        string p = pattern.Trim();
        if (p.Length == 0) return p;
        if (p.IndexOf(':') < 0 && p.IndexOf('*') < 0 && p.IndexOf('?') < 0) return Mc + p;
        return p;
    }

    /// <summary>通配匹配：* 任意串，? 单字符，其余按序数比较。</summary>
    internal static bool WildcardMatch(string name, string pattern)
    {
        int ni = 0, pi = 0, star = -1, mark = 0;
        while (ni < name.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == name[ni] || pattern[pi] == '?'))
            {
                ni++;
                pi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                star = pi++;
                mark = ni;
            }
            else if (star >= 0)
            {
                pi = star + 1;
                ni = ++mark;
            }
            else
            {
                return false;
            }
        }
        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }

    private static RuleSet BuildBuiltin()
    {
        RuleSet set = new RuleSet();

        void Add(BlockCategory cat, params string[] patterns)
        {
            foreach (string p in patterns)
            {
                string n = Normalize(p);
                if (n.IndexOf('*') >= 0 || n.IndexOf('?') >= 0) set.Wild.Add(new Rule(n, cat));
                else set.Exact[n] = cat;
            }
        }

        // 明确的非实体方块：必须排在最前面，防止被后面的通配规则吞掉。
        Add(BlockCategory.Other,
            "air", "cave_air", "void_air", "structure_void", "barrier", "light",
            "moving_piston", "fire", "soul_fire", "end_portal", "end_gateway", "nether_portal_frame");

        // 红石：功能方块优先于建筑通配（按钮/压力板/铁轨本身也是「建材」）。
        Add(BlockCategory.Redstone,
            "redstone_wire", "redstone_torch", "redstone_wall_torch", "redstone_lamp",
            "redstone_block", "repeater", "comparator", "observer", "piston", "sticky_piston",
            "piston_head", "hopper", "dropper", "dispenser", "lever", "tripwire_hook", "tripwire",
            "target", "daylight_detector", "sculk_sensor", "calibrated_sculk_sensor",
            "*_rail", "*_button", "*_pressure_plate");

        // 农业：耕地、作物、水源、畜棚周边。
        Add(BlockCategory.Farming,
            "farmland", "wheat", "carrots", "potatoes", "beetroots", "nether_wart",
            "torchflower_crop", "pitcher_crop", "*_crop", "pumpkin", "carved_pumpkin",
            "melon", "melon_stem", "pumpkin_stem", "composter", "sugar_cane",
            "sweet_berry_bush", "cave_vines", "cave_vines_plant", "kelp", "kelp_plant",
            "seagrass", "tall_seagrass", "cocoa", "*_sapling", "hay_block",
            "chorus_flower", "chorus_plant", "bamboo", "bamboo_sapling");

        // 装饰：花草、挂饰、灯具、家具。
        Add(BlockCategory.Decor,
            "short_grass", "grass", "tall_grass", "fern", "large_fern", "dead_bush", "bush",
            "*_tulip", "dandelion", "poppy", "blue_orchid", "allium", "azure_bluet",
            "oxeye_daisy", "cornflower", "lily_of_the_valley", "wither_rose", "torchflower",
            "pink_petals", "sunflower", "lilac", "rose_bush", "peony", "spore_blossom",
            "vine", "glow_lichen", "hanging_roots",
            "*_carpet", "*_banner", "*_sign", "*_hanging_sign", "*_candle", "*_candle_cake",
            "lantern", "soul_lantern", "sea_lantern", "glowstone", "shroomlight",
            "torch", "soul_torch", "wall_torch", "soul_wall_torch",
            "campfire", "soul_campfire", "flower_pot", "painting", "item_frame",
            "glow_item_frame", "armor_stand", "*_head", "*_skull", "*_bed",
            "chest", "trapped_chest", "barrel", "crafting_table", "furnace", "blast_furnace",
            "smoker", "lectern", "anvil", "chipped_anvil", "damaged_anvil", "enchanting_table",
            "brewing_stand", "cauldron", "ladder", "scaffolding", "jukebox", "note_block");

        // 建筑：木头、石头加工件、玻璃、羊毛、混凝土、砖、金属块。
        Add(BlockCategory.Building,
            "*_planks", "*_log", "*_wood", "*_stem", "*_hyphae",
            "*_stairs", "*_slab", "*_wall", "*_fence", "*_fence_gate", "*_door", "*_trapdoor",
            "glass", "glass_pane", "*_glass", "*_glass_pane",
            "*_wool", "*_concrete", "*_concrete_powder", "*_terracotta", "*_glazed_terracotta",
            "terracotta", "bricks", "*_bricks", "*_tiles",
            "sandstone", "*_sandstone", "smooth_stone", "chiseled_stone_bricks",
            "polished_deepslate", "deepslate_bricks", "deepslate_tiles", "chiseled_deepslate",
            "blackstone", "polished_blackstone", "polished_blackstone_bricks", "chiseled_polished_blackstone",
            "gilded_blackstone", "polished_basalt",
            "copper_block", "*_copper", "*_cut_copper", "*_copper_grate", "*_copper_bulb",
            "iron_block", "iron_bars", "gold_block", "diamond_block", "emerald_block",
            "netherite_block", "lapis_block", "coal_block",
            "quartz_block", "chiseled_quartz_block", "quartz_bricks", "quartz_pillar", "smooth_quartz",
            "prismarine", "prismarine_bricks", "dark_prismarine",
            "purpur_block", "purpur_pillar", "bookshelf", "chiseled_bookshelf",
            "mud_bricks", "packed_mud", "dripstone_block");

        // 1.12 及更早数字 ID 世界的旧名字（LegacyChunkCodec 产出的 minecraft:<1.12 名字>）：新版通配认不出，单独列。
        // minecraft:grass 在 1.12 是草方块、在 1.13–1.20.2 是草丛，名字撞了，保持在装饰里（草方块↔泥土本来就按自然变化处理）。
        Add(BlockCategory.Redstone,
            "unpowered_repeater", "powered_repeater", "unlit_redstone_torch", "lit_redstone_lamp",
            "unpowered_comparator", "powered_comparator", "daylight_detector_inverted", "noteblock", "piston_extension");
        Add(BlockCategory.Farming, "reeds", "melon_block", "lit_pumpkin");
        Add(BlockCategory.Decor,
            "tallgrass", "double_plant", "red_flower", "yellow_flower", "waterlily", "deadbush", "standing_sign",
            "standing_banner", "wall_banner", "bed", "carpet", "lit_furnace", "skull", "web");
        Add(BlockCategory.Building,
            "planks", "log", "log2", "stonebrick", "wool", "stained_glass", "stained_glass_pane", "hardened_clay",
            "stained_hardened_clay", "brick_block", "nether_brick", "red_nether_brick", "quartz_block", "stone_slab", "stone_slab2",
            "wooden_slab", "double_stone_slab", "double_stone_slab2", "double_wooden_slab", "purpur_slab", "purpur_double_slab",
            "fence", "fence_gate", "trapdoor", "iron_trapdoor", "cobblestone_wall", "concrete", "concrete_powder", "end_bricks",
            "red_sandstone", "sandstone");
        Add(BlockCategory.Terrain, "snow_layer", "flowing_water", "flowing_lava", "lit_redstone_ore", "magma", "monster_egg");

        // 地形：自然方块与挖掘对象。放最后，前面没命中的自然方块落在这里。
        Add(BlockCategory.Terrain,
            "dirt", "grass_block", "stone", "cobblestone", "mossy_cobblestone",
            "sand", "red_sand", "gravel", "clay",
            "deepslate", "cobbled_deepslate", "tuff", "calcite",
            "andesite", "diorite", "granite", "basalt", "smooth_basalt",
            "water", "flowing_water", "lava", "flowing_lava",
            "snow", "snow_block", "powder_snow", "ice", "packed_ice", "blue_ice",
            "bedrock", "podzol", "mycelium", "coarse_dirt", "rooted_dirt", "dirt_path",
            "mud", "moss_block", "netherrack", "soul_sand", "soul_soil",
            "end_stone", "obsidian", "crying_obsidian", "magma_block", "ancient_debris",
            "amethyst_block", "budding_amethyst", "pointed_dripstone",
            "sculk", "sculk_vein", "sculk_catalyst", "sculk_shrieker", "sculk_spreader",
            "*_ore");

        return set;
    }

    internal readonly struct Rule
    {
        public readonly string Pattern;
        public readonly BlockCategory Category;

        public Rule(string pattern, BlockCategory category)
        {
            Pattern = pattern;
            Category = category;
        }
    }

    internal sealed class RuleSet
    {
        public readonly Dictionary<string, BlockCategory> Exact = new Dictionary<string, BlockCategory>(StringComparer.Ordinal);
        public readonly List<Rule> Wild = new List<Rule>();
    }
}
