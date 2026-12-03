// 时光机 · 区块 NBT ⇄ 方块状态数组（设计稿 §5.2、§4「Anvil/ChunkCodec.cs」、§12 第 4 步「改 section 的 palette 和 data」）。
//
// 只处理 1.18+（DataVersion ≥ 2860）的区块格式：
//   sections[]: { Y: byte, block_states: { palette: [ {Name, Properties?}, ... ], data?: long[] }, biomes: {...}, ... }
//   block_entities[]: { id, x, y, z, ... }
// 编码规则（与 Minecraft 的 PalettedContainer 一致）：
//   * palette 只有一项时没有 data，整段都是这个方块；
//   * 否则每格位数 bits = max(4, ceil(log2(palette.Count)))，每个 long 装 floor(64 / bits) 个值，
//     值不跨 long，从低位往高位排，高位留空；
//   * 段内索引 i = (y & 15) * 256 + (z & 15) * 16 + (x & 15)。
// 读出来的格子值是 BlockStateTable 的 id；写回时按首次出现顺序重建 palette、按最小位宽重算 data，
// 原 palette 里已有的项沿用原 NBT（保留它原来的属性顺序）。
// 只动 block_states 的 palette / data；biomes、Heightmaps、光照、block_entities 等其它字段一概不碰。
using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>区块里的一个方块实体：世界坐标 + 完整 NBT（引用区块树里的原对象）。</summary>
public readonly struct ChunkBlockEntity
{
    public readonly int X, Y, Z;
    public readonly NbtCompound Nbt;

    public ChunkBlockEntity(int x, int y, int z, NbtCompound nbt)
    {
        X = x;
        Y = y;
        Z = z;
        Nbt = nbt;
    }
}

/// <summary>区块 section 的 palette/data 编解码与方块实体读取（无状态，线程安全）。</summary>
public static class ChunkCodec
{
    /// <summary>一个 section 的格子数（16×16×16）。</summary>
    public const int SectionVolume = 4096;

    /// <summary>1.18 的数据版本号，低于它的世界不支持。</summary>
    public const int MinDataVersion = 2860;

    /// <summary>段内索引：(y&amp;15)*256 + (z&amp;15)*16 + (x&amp;15)，接受世界坐标（含负数）。</summary>
    public static int Index(int x, int y, int z) => ((y & 15) << 8) | ((z & 15) << 4) | (x & 15);

    /// <summary>palette 大小 → data 的每格位数；单值 palette 返回 0（没有 data）。</summary>
    public static int BitsFor(int paletteCount)
    {
        if (paletteCount <= 1)
        {
            return 0;
        }
        int bits = 0;
        while ((1 << bits) < paletteCount)
        {
            bits++;
        }
        return Math.Max(4, bits);
    }

    /// <summary>给定位宽时 data 应有的 long 个数。</summary>
    public static int DataLength(int bits)
    {
        int perLong = 64 / bits;
        return (SectionVolume + perLong - 1) / perLong;
    }

    public static int DataVersion(NbtCompound chunk) => (int)chunk.GetInteger("DataVersion");

    /// <summary>区块是否已完整生成（1.18 写 "full"，较新版本写 "minecraft:full"）。</summary>
    public static bool IsFull(NbtCompound chunk)
    {
        string? status = chunk.GetString("Status");
        return status == "full" || status == "minecraft:full";
    }

    /// <summary>找 Y 等于 sectionY 的 section；没有返回 null。</summary>
    public static NbtCompound? FindSection(NbtCompound chunk, int sectionY)
    {
        NbtList? sections = chunk.Get<NbtList>("sections");
        if (sections == null)
        {
            return null;
        }
        foreach (NbtTag tag in sections)
        {
            if (tag is NbtCompound s && s.ContainsKey("Y") && s.GetInteger("Y") == sectionY)
            {
                return s;
            }
        }
        return null;
    }

    /// <summary>所有带 block_states 的 section 的 Y，升序。</summary>
    public static List<int> SectionYs(NbtCompound chunk)
    {
        List<int> ys = new List<int>();
        NbtList? sections = chunk.Get<NbtList>("sections");
        if (sections == null)
        {
            return ys;
        }
        foreach (NbtTag tag in sections)
        {
            if (tag is NbtCompound s && s.ContainsKey("Y") && s.Get<NbtCompound>("block_states") != null)
            {
                ys.Add((int)s.GetInteger("Y"));
            }
        }
        ys.Sort();
        return ys;
    }

    /// <summary>读一个 section 的 4096 格（BlockStateTable id）；section 不存在或没有 block_states 返回 null（调用方按 air 处理）。</summary>
    public static int[]? ReadSection(NbtCompound chunk, int sectionY)
    {
        NbtCompound? blockStates = FindSection(chunk, sectionY)?.Get<NbtCompound>("block_states");
        return blockStates == null ? null : DecodeBlockStates(blockStates);
    }

    /// <summary>解码一个 block_states compound 为 4096 格 id。数据不合法抛 InvalidDataException。</summary>
    public static int[] DecodeBlockStates(NbtCompound blockStates)
    {
        NbtList? palette = blockStates.Get<NbtList>("palette");
        if (palette == null || palette.Count == 0)
        {
            throw new InvalidDataException("block_states 缺少 palette 或 palette 为空");
        }
        int n = palette.Count;
        int[] map = new int[n];
        for (int i = 0; i < n; i++)
        {
            if (!(palette[i] is NbtCompound entry))
            {
                throw new InvalidDataException("block_states.palette 第 " + i + " 项不是 Compound");
            }
            map[i] = BlockStateTable.GetId(entry);
        }
        int[] result = new int[SectionVolume];
        if (n == 1)
        {
            int only = map[0];
            for (int i = 0; i < SectionVolume; i++)
            {
                result[i] = only;
            }
            return result;
        }
        long[]? data = blockStates.Get<NbtLongArray>("data")?.Value;
        if (data == null)
        {
            throw new InvalidDataException("block_states 的 palette 有 " + n + " 项但缺少 data");
        }
        int bits = BitsFor(n);
        int expected = DataLength(bits);
        if (data.Length != expected)
        {
            throw new InvalidDataException("block_states.data 长度 " + data.Length + " 与 palette 大小 " + n + "（每格 " + bits + " 位）应有的 " + expected + " 不符");
        }
        int perLong = 64 / bits;
        ulong mask = (1UL << bits) - 1;
        int idx = 0;
        for (int w = 0; w < data.Length; w++)
        {
            ulong word = (ulong)data[w];
            int count = Math.Min(perLong, SectionVolume - idx);
            for (int j = 0; j < count; j++)
            {
                int v = (int)(word & mask);
                if (v >= n)
                {
                    throw new InvalidDataException("block_states.data 第 " + idx + " 格引用了 palette 下标 " + v + "，但 palette 只有 " + n + " 项");
                }
                result[idx++] = map[v];
                word >>= bits;
            }
        }
        return result;
    }

    /// <summary>
    /// 把 4096 格 id 写回 Y = sectionY 的 section：重建 palette（首次出现顺序）与 data（最小位宽）。
    /// section 不存在就按 Y 顺序插入一个只有 Y 与 block_states 的新 section；section 的其它字段不动。
    /// </summary>
    public static void WriteSection(NbtCompound chunk, int sectionY, int[] ids)
    {
        if (sectionY < sbyte.MinValue || sectionY > sbyte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(sectionY), sectionY, "section Y 超出字节范围");
        }
        NbtList? sections = chunk.Get<NbtList>("sections");
        if (sections == null)
        {
            sections = new NbtList(NbtType.Compound);
            chunk["sections"] = sections;
        }
        NbtCompound? section = FindSection(chunk, sectionY);
        if (section == null)
        {
            section = new NbtCompound();
            section["Y"] = new NbtByte((sbyte)sectionY);
            int at = 0;
            while (at < sections.Count && sections[at] is NbtCompound s && s.GetInteger("Y") < sectionY)
            {
                at++;
            }
            sections.Insert(at, section);
        }
        NbtCompound? blockStates = section.Get<NbtCompound>("block_states");
        if (blockStates == null)
        {
            blockStates = new NbtCompound();
            section["block_states"] = blockStates;
        }
        EncodeInto(blockStates, ids);
    }

    /// <summary>
    /// 用 4096 格 id 重写 block_states 的 palette / data（原地改，键顺序不变）。
    /// 原 palette 里已有的状态沿用原 NBT 项，新状态按规范化字符串生成。
    /// </summary>
    public static void EncodeInto(NbtCompound blockStates, int[] ids)
    {
        if (ids == null || ids.Length != SectionVolume)
        {
            throw new ArgumentException("section 必须正好 4096 格", nameof(ids));
        }
        Dictionary<int, NbtCompound> reuse = new Dictionary<int, NbtCompound>();
        NbtList? oldPalette = blockStates.Get<NbtList>("palette");
        if (oldPalette != null)
        {
            foreach (NbtTag tag in oldPalette)
            {
                if (tag is NbtCompound entry && entry.GetString("Name") != null)
                {
                    reuse[BlockStateTable.GetId(entry)] = entry;
                }
            }
        }
        Dictionary<int, int> toIndex = new Dictionary<int, int>();
        List<int> order = new List<int>();
        int[] indices = new int[SectionVolume];
        for (int i = 0; i < SectionVolume; i++)
        {
            int id = ids[i];
            if (!toIndex.TryGetValue(id, out int pi))
            {
                pi = order.Count;
                toIndex[id] = pi;
                order.Add(id);
            }
            indices[i] = pi;
        }
        NbtList palette = new NbtList(NbtType.Compound);
        foreach (int id in order)
        {
            palette.Add(reuse.TryGetValue(id, out NbtCompound? old) ? (NbtCompound)old.Clone() : BlockState.ToNbt(BlockStateTable.GetName(id)));
        }
        blockStates["palette"] = palette;
        if (order.Count == 1)
        {
            blockStates.Remove("data");
            return;
        }
        int bits = BitsFor(order.Count);
        int perLong = 64 / bits;
        long[] data = new long[DataLength(bits)];
        for (int i = 0; i < SectionVolume; i++)
        {
            data[i / perLong] |= (long)indices[i] << ((i % perLong) * bits);
        }
        blockStates["data"] = new NbtLongArray(data);
    }

    /// <summary>读区块的 block_entities；项缺坐标视为损坏数据。</summary>
    public static List<ChunkBlockEntity> ReadBlockEntities(NbtCompound chunk)
    {
        List<ChunkBlockEntity> result = new List<ChunkBlockEntity>();
        NbtList? list = chunk.Get<NbtList>("block_entities");
        if (list == null)
        {
            return result;
        }
        for (int i = 0; i < list.Count; i++)
        {
            if (!(list[i] is NbtCompound be) || !be.ContainsKey("x") || !be.ContainsKey("y") || !be.ContainsKey("z"))
            {
                throw new InvalidDataException("block_entities 第 " + i + " 项不是带 x/y/z 坐标的 Compound");
            }
            result.Add(new ChunkBlockEntity((int)be.GetInteger("x"), (int)be.GetInteger("y"), (int)be.GetInteger("z"), be));
        }
        return result;
    }
}
