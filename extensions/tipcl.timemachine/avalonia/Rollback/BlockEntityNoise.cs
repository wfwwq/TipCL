// 时光机：方块实体（BE）变化的噪声与「容器内容」判定。
// 熔炉烧着、漏斗冷却、刷怪笼倒计时、末地折跃门 Age、蜂巢进出、信标层数……只有计时字段变化的 BE 不算玩家操作；
// 只有物品栏（Items / RecordItem / Book ……）变化的 BE 是「容器内容」，单独成操作且默认不勾选
// （回滚房子顺手把箱子里的东西也回滚，会让物品丢失或复制）。
// 比较是语义比较：compound 不看键顺序，忽略 x/y/z/keepPacked 这些元字段。
using System;
using System.Collections.Generic;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

public enum BeDiffKind
{
    /// <summary>语义上完全一样（字节不同只是键顺序 / 元字段）。</summary>
    Same = 0,

    /// <summary>只有计时 / 自动状态字段变了（噪声）。</summary>
    NaturalOnly = 1,

    /// <summary>除噪声字段外，只有容器内容变了。</summary>
    ContainerOnly = 2,

    /// <summary>其它变化（改了牌子字、刷怪笼换了怪、BE 新增/消失……）。</summary>
    Other = 3,
}

public static class BlockEntityNoise
{
    private static readonly HashSet<string> MetaKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "x", "y", "z", "keepPacked", "id",
    };

    /// <summary>任何 BE 都算容器内容的键。</summary>
    private static readonly HashSet<string> ContainerKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "Items", "Item", "item", "RecordItem", "Book", "Fuel", "LootTable", "LootTableSeed", "last_interacted_slot",
    };

    /// <summary>按 BE 类型的噪声键（名字已归一：小写、去命名空间、旧版名映射到新名）。</summary>
    private static readonly Dictionary<string, HashSet<string>> NaturalKeys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
    {
        ["furnace"] = Set("BurnTime", "CookTime", "CookTimeTotal", "RecipesUsed", "lit_time_remaining", "lit_total_time", "cooking_time_spent", "cooking_total_time"),
        ["blast_furnace"] = Set("BurnTime", "CookTime", "CookTimeTotal", "RecipesUsed", "lit_time_remaining", "lit_total_time", "cooking_time_spent", "cooking_total_time"),
        ["smoker"] = Set("BurnTime", "CookTime", "CookTimeTotal", "RecipesUsed", "lit_time_remaining", "lit_total_time", "cooking_time_spent", "cooking_total_time"),
        ["hopper"] = Set("TransferCooldown"),
        ["mob_spawner"] = Set("Delay"),
        ["end_gateway"] = Set("Age"),
        ["beehive"] = Set("Bees", "bees", "FlowerPos", "flower_pos"),
        ["bee_nest"] = Set("Bees", "bees", "FlowerPos", "flower_pos"),
        ["beacon"] = Set("Levels"),
        ["brewing_stand"] = Set("BrewTime"),
        ["campfire"] = Set("CookingTimes", "CookingTotalTimes"),
        ["soul_campfire"] = Set("CookingTimes", "CookingTotalTimes"),
        ["conduit"] = Set("Target", "target"),
        ["sculk_sensor"] = Set("last_vibration_frequency", "listener"),
        ["calibrated_sculk_sensor"] = Set("last_vibration_frequency", "listener"),
        ["sculk_shrieker"] = Set("warning_level", "listener"),
        ["sculk_catalyst"] = Set("cursors"),
        ["trial_spawner"] = Set("cooldown_end_at", "next_mob_spawns_at", "current_mobs", "registered_players",
            "total_mobs_spawned", "spawn_data", "ejecting_loot_table"),
        ["jukebox"] = Set("TickCount", "RecordStartTick", "ticks_since_song_started", "IsPlaying"),
        ["comparator"] = Set("OutputSignal"),
        ["lectern"] = Set("Page"),
        ["crafter"] = Set("crafting_ticks_remaining", "triggered"),
    };

    /// <summary>
    /// 方块状态里跟着 BE 自动变的属性：只有这些属性不同时，「方块本身」仍算没动。
    /// Natural = 自然变（熔炉熄灭、蜂蜜累积）；Container = 放/拿东西带出来的（唱片机有无唱片、讲台有无书）。
    /// </summary>
    private static readonly Dictionary<string, HashSet<string>> NaturalProps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
    {
        ["minecraft:furnace"] = Set("lit"),
        ["minecraft:blast_furnace"] = Set("lit"),
        ["minecraft:smoker"] = Set("lit"),
        ["minecraft:beehive"] = Set("honey_level"),
        ["minecraft:bee_nest"] = Set("honey_level"),
        ["minecraft:hopper"] = Set("enabled"),
        ["minecraft:crafter"] = Set("crafting", "triggered"),
    };

    private static readonly Dictionary<string, HashSet<string>> ContainerProps = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
    {
        ["minecraft:furnace"] = Set("lit"),
        ["minecraft:blast_furnace"] = Set("lit"),
        ["minecraft:smoker"] = Set("lit"),
        ["minecraft:jukebox"] = Set("has_record"),
        ["minecraft:lectern"] = Set("has_book"),
        ["minecraft:brewing_stand"] = Set("has_bottle_0", "has_bottle_1", "has_bottle_2"),
        ["minecraft:chiseled_bookshelf"] = Set("slot_0_occupied", "slot_1_occupied", "slot_2_occupied",
            "slot_3_occupied", "slot_4_occupied", "slot_5_occupied", "last_interacted_slot"),
        ["minecraft:hopper"] = Set("enabled"),
        ["minecraft:crafter"] = Set("crafting", "triggered"),
    };

    private static HashSet<string> Set(params string[] keys) => new HashSet<string>(keys, StringComparer.Ordinal);

    /// <summary>BE id 归一：小写、去命名空间；1.10 及更早的驼峰名映射到现在的名字。</summary>
    public static string NormalizeId(string id)
    {
        string s = (id ?? "").Trim();
        int colon = s.IndexOf(':');
        if (colon >= 0) s = s.Substring(colon + 1);
        s = s.ToLowerInvariant();
        switch (s)
        {
            case "mobspawner": return "mob_spawner";
            case "endgateway": return "end_gateway";
            case "cauldron": return "brewing_stand"; // 1.10 及更早酿造台的 BE id 叫 Cauldron
            case "recordplayer": return "jukebox";
            case "trap": return "dispenser";
            case "enchanttable": return "enchanting_table";
            default: return s;
        }
    }

    /// <summary>两份 BE NBT（无压缩大端）的变化类型。任何一边解析失败都按 Other。</summary>
    public static BeDiffKind Classify(byte[]? before, byte[]? after)
    {
        if (before == null && after == null) return BeDiffKind.Same;
        if (before == null || after == null) return BeDiffKind.Other;
        if (BlockChange.ByteEq(before, after)) return BeDiffKind.Same;
        NbtCompound? a = Parse(before);
        NbtCompound? b = Parse(after);
        if (a == null || b == null) return BeDiffKind.Other;
        string idA = NormalizeId(a.GetString("id"));
        string idB = NormalizeId(b.GetString("id"));
        if (!string.Equals(idA, idB, StringComparison.Ordinal)) return BeDiffKind.Other;
        NaturalKeys.TryGetValue(idA, out HashSet<string>? natural);

        HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string k in a.Keys) keys.Add(k);
        foreach (string k in b.Keys) keys.Add(k);
        bool anyNatural = false;
        bool anyContainer = false;
        foreach (string k in keys)
        {
            if (MetaKeys.Contains(k)) continue;
            NbtTag? va = a.Get(k);
            NbtTag? vb = b.Get(k);
            if (va != null && vb != null && SemanticEqual(va, vb)) continue;
            if (natural != null && natural.Contains(k)) { anyNatural = true; continue; }
            if (k == "SpawnData" && idA == "mob_spawner" && SpawnerRotatesNaturally(a, b)) { anyNatural = true; continue; }
            if (ContainerKeys.Contains(k)) { anyContainer = true; continue; }
            return BeDiffKind.Other;
        }
        if (anyContainer) return BeDiffKind.ContainerOnly;
        return anyNatural ? BeDiffKind.NaturalOnly : BeDiffKind.Same;
    }

    /// <summary>刷怪笼有多条 SpawnPotentials 时，每次刷怪会从里面换一条 SpawnData：列表没变就是自然轮换。</summary>
    private static bool SpawnerRotatesNaturally(NbtCompound a, NbtCompound b)
    {
        NbtTag? pa = a.Get("SpawnPotentials");
        NbtTag? pb = b.Get("SpawnPotentials");
        if (pa is not NbtList la || pb is not NbtList || la.Count < 2) return false;
        return SemanticEqual(pa, pb);
    }

    /// <summary>只有容器内容变化（方块本身没变或只变了跟容器联动的属性）。</summary>
    public static bool IsContainerOnly(BlockChange c, BlockStateTable table)
    {
        if (c == null || table == null || !c.BeChanged) return false;
        if (c.Before != c.After && !SameBlockExcept(table, c.Before, c.After, ContainerProps)) return false;
        return Classify(c.BeBefore, c.BeAfter) == BeDiffKind.ContainerOnly;
    }

    /// <summary>方块本身没变（或只变了熔炉 lit 这类联动属性）且 BE 只有噪声字段变化。</summary>
    public static bool IsNaturalOnly(BlockChange c, BlockStateTable table)
    {
        if (c == null || table == null) return false;
        if (c.Before != c.After && !SameBlockExcept(table, c.Before, c.After, NaturalProps)) return false;
        if (!c.BeChanged) return c.Before != c.After; // 只有联动属性变了（比如熔炉熄灭）
        BeDiffKind kind = Classify(c.BeBefore, c.BeAfter);
        return kind == BeDiffKind.NaturalOnly || kind == BeDiffKind.Same;
    }

    private static bool SameBlockExcept(BlockStateTable table, int before, int after, Dictionary<string, HashSet<string>> allowedByName)
    {
        string name = table.NameOf(before);
        string other = table.NameOf(after);
        if (!string.Equals(name, other, StringComparison.Ordinal))
        {
            // 1.12 的熔炉点着时换成 lit_furnace 这个名字（data 是朝向，不变）
            bool furnacePair = (name == "minecraft:furnace" && other == "minecraft:lit_furnace") || (name == "minecraft:lit_furnace" && other == "minecraft:furnace");
            return furnacePair && allowedByName.TryGetValue("minecraft:furnace", out HashSet<string>? lit) && lit.Contains("lit")
                && string.Equals(table.PropertiesOf(before), table.PropertiesOf(after), StringComparison.Ordinal);
        }
        if (!allowedByName.TryGetValue(name, out HashSet<string>? allowed)) return false;
        Dictionary<string, string> a = NoiseFilter.Props(table.Get(before));
        Dictionary<string, string> b = NoiseFilter.Props(table.Get(after));
        HashSet<string> keys = new HashSet<string>(a.Keys, StringComparer.Ordinal);
        foreach (string k in b.Keys) keys.Add(k);
        foreach (string k in keys)
        {
            a.TryGetValue(k, out string? av);
            b.TryGetValue(k, out string? bv);
            if (string.Equals(av, bv, StringComparison.Ordinal)) continue;
            if (!allowed.Contains(k)) return false;
        }
        return true;
    }

    /// <summary>两份 BE NBT 语义相等（不看键顺序，忽略 x/y/z/keepPacked）。</summary>
    public static bool SemanticallyEqual(byte[]? before, byte[]? after)
    {
        if (before == null || after == null) return before == null && after == null;
        if (BlockChange.ByteEq(before, after)) return true;
        NbtCompound? a = Parse(before);
        NbtCompound? b = Parse(after);
        if (a == null || b == null) return false;
        HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string k in a.Keys) keys.Add(k);
        foreach (string k in b.Keys) keys.Add(k);
        foreach (string k in keys)
        {
            if (k == "x" || k == "y" || k == "z" || k == "keepPacked") continue;
            NbtTag? va = a.Get(k);
            NbtTag? vb = b.Get(k);
            if (va == null || vb == null || !SemanticEqual(va, vb)) return false;
        }
        return true;
    }

    /// <summary>NBT 语义相等：compound 不看键顺序，list 看顺序，数值类型必须一致。</summary>
    public static bool SemanticEqual(NbtTag a, NbtTag b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null || a.Type != b.Type) return false;
        switch (a)
        {
            case NbtCompound ca:
            {
                NbtCompound cb = (NbtCompound)b;
                if (ca.Count != cb.Count) return false;
                foreach (KeyValuePair<string, NbtTag> kv in ca)
                {
                    NbtTag? other = cb.Get(kv.Key);
                    if (other == null || !SemanticEqual(kv.Value, other)) return false;
                }
                return true;
            }
            case NbtList la:
            {
                NbtList lb = (NbtList)b;
                if (la.Count != lb.Count) return false;
                for (int i = 0; i < la.Count; i++)
                {
                    if (!SemanticEqual(la[i], lb[i])) return false;
                }
                return true;
            }
            case NbtByte x: return x.Value == ((NbtByte)b).Value;
            case NbtShort x: return x.Value == ((NbtShort)b).Value;
            case NbtInt x: return x.Value == ((NbtInt)b).Value;
            case NbtLong x: return x.Value == ((NbtLong)b).Value;
            case NbtFloat x: return x.Value.Equals(((NbtFloat)b).Value);
            case NbtDouble x: return x.Value.Equals(((NbtDouble)b).Value);
            case NbtString x: return string.Equals(x.Value, ((NbtString)b).Value, StringComparison.Ordinal);
            case NbtByteArray x: return x.Value.AsSpan().SequenceEqual(((NbtByteArray)b).Value);
            case NbtIntArray x: return x.Value.AsSpan().SequenceEqual(((NbtIntArray)b).Value);
            case NbtLongArray x: return x.Value.AsSpan().SequenceEqual(((NbtLongArray)b).Value);
            default: return NbtIo.Write(a).AsSpan().SequenceEqual(NbtIo.Write(b));
        }
    }

    private static NbtCompound? Parse(byte[] data)
    {
        try
        {
            return NbtIo.Read(data) as NbtCompound;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
