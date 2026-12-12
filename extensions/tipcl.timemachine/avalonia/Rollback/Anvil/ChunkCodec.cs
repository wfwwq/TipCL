// 区块 NBT ⇄ 方块状态数组（1.18+ 格式，§4 Anvil/ChunkCodec.cs）。
// 方块状态统一走 BlockStateTable 的 int id；palette 项按 ["Name" + Properties] 还原成规范串。
// 坐标约定：GetBlock/SetBlock 的 x/z 是区块内 0..15 的局部坐标，y 是绝对世界 Y（section = y >> 4，
// 段内索引 = (y & 15) * 256 + (z & 15) * 16 + (x & 15)）。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>一个 section 的方块数据。<see cref="Blocks"/> 是 palette 下标，不是全局状态 id。</summary>
public sealed class SectionData
{
    public int Y;
    public int[] PaletteIds = Array.Empty<int>();
    public ushort[] Blocks = new ushort[4096];

    /// <summary>
    /// 这个 section 自己的 palette 写法。26.3 在同一区块里会混用：有属性的段写
    /// {"":name} / {id,properties}，纯空气段写 "minecraft:air" 字符串；必须逐段记，
    /// 不能拿最后一段的写法套全块（否则整段被写成字符串，游戏解析不了带属性的状态）。
    /// </summary>
    public PaletteStyle Style = PaletteStyle.Name;

    /// <summary>
    /// 这一段是否要在 Encode 时重写。Decode 出来的段默认 false（原 NBT 原样保留，包括认不出的
    /// palette 条目）；SetBlock 真正改了值才置 true。手工 new 出来的段默认 true。
    /// </summary>
    public bool Dirty = true;
}

/// <summary>解出来的区块：保留原始 NBT 树，Sections / BlockEntities 是便于读写的视图。</summary>
public sealed class DecodedChunk
{
    public NbtCompound Root = new NbtCompound();
    public Dictionary<int, SectionData> Sections = new Dictionary<int, SectionData>();
    public Dictionary<long, byte[]> BlockEntities = new Dictionary<long, byte[]>();
    public int DataVersion;
    public string Status = "";

    /// <summary>存储格式：1.18+ / 1.13–1.17 / 1.2–1.12 数字 ID（见 LegacyChunkCodec）。Encode 按它选写法。</summary>
    public ChunkFormat Format = ChunkFormat.Modern;

    /// <summary>
    /// 新 section 的默认写法（各版本不同）。已有 section 各带自己的 <see cref="SectionData.Style"/>，
    /// 这里只用于 Decode 后新建（或手工构造）的 section：优先取区块里出现过的复合写法，
    /// 全都只有字符串时退回 String。
    /// </summary>
    public PaletteStyle Style = PaletteStyle.Name;

    /// <summary>兼容旧字段：字符串 palette。</summary>
    public bool PaletteAsString => Style == PaletteStyle.String;

    /// <summary>palette 解出来的状态 id 属于哪张表；Decode 会设置。手工构造时请先赋值。</summary>
    public BlockStateTable Table = BlockStateTable.Shared;

    private int _air = -1;

    /// <summary>空气 id（同一次 Decode 内缓存；新 section 的 palette 用它）。</summary>
    public int AirId => _air >= 0 ? _air : (_air = Table.Air);

    /// <summary>方块实体字典的键：x、z 各 9 位，y 12 位，互不重叠。</summary>
    public static long BlockEntityKey(int x, int y, int z)
        => ((long)(x & 511) << 38) | ((long)(z & 511) << 26) | ((long)(y & 4095) << 12);

    /// <summary>读区块内某个方块的全局状态 id；没有对应 section 返回空气。</summary>
    public int GetBlock(int lx, int ly, int lz)
    {
        if (!Sections.TryGetValue(ly >> 4, out SectionData? s)) return AirId;
        int i = ((ly & 15) << 8) | ((lz & 15) << 4) | (lx & 15);
        int pi = s.Blocks[i];
        return pi < s.PaletteIds.Length ? s.PaletteIds[pi] : AirId;
    }

    /// <summary>写区块内某个方块；缺 section 时新建一个整段空气的 section。值没变就什么都不做。</summary>
    public void SetBlock(int lx, int ly, int lz, int id)
    {
        if (id < 0) throw new ArgumentOutOfRangeException(nameof(id));
        int sy = ly >> 4;
        if (!Sections.TryGetValue(sy, out SectionData? s))
        {
            // 新段沿用区块的默认写法；不能落回 Name，否则 26.x 的区块会被塞进 {"Name":...}。
            s = new SectionData { Y = sy, PaletteIds = new[] { AirId }, Blocks = new ushort[4096], Style = Style, Dirty = true };
            Sections.Add(sy, s);
        }

        int index = ((ly & 15) << 8) | ((lz & 15) << 4) | (lx & 15);
        int old = s.Blocks[index];
        if (old < s.PaletteIds.Length && s.PaletteIds[old] == id) return;

        int pi = Array.IndexOf(s.PaletteIds, id);
        if (pi < 0)
        {
            if (s.PaletteIds.Length >= ushort.MaxValue)
            {
                throw new InvalidOperationException("section " + sy + " 的 palette 超过 65535 项");
            }
            Array.Resize(ref s.PaletteIds, s.PaletteIds.Length + 1);
            s.PaletteIds[^1] = id;
            pi = s.PaletteIds.Length - 1;
        }
        s.Blocks[index] = (ushort)pi;
        s.Dirty = true;
        _written.Add(BlockEntityKey(lx & 15, ly, lz & 15));
    }

    private readonly HashSet<long> _written = new HashSet<long>();

    /// <summary>SetBlock 真正改动过的格子数（写后修补据此安排流体刻）。</summary>
    public int WrittenCount => _written.Count;

    /// <summary>改动过的格子（区块内 x/z 0..15、绝对 y）。</summary>
    public IEnumerable<(int X, int Y, int Z)> WrittenPositions()
    {
        foreach (long key in _written)
        {
            int x = (int)((key >> 38) & 511);
            int z = (int)((key >> 26) & 511);
            int y = (int)((key >> 12) & 4095);
            if (y >= 2048) y -= 4096;
            yield return (x, y, z);
        }
    }

    /// <summary>读方块实体 NBT（无压缩大端）；x/y/z 是绝对坐标。</summary>
    public byte[]? GetBlockEntity(int x, int y, int z)
        => BlockEntities.TryGetValue(BlockEntityKey(x, y, z), out byte[]? be) ? (byte[])be.Clone() : null;
}

/// <summary>palette 条目的三种写法：1.18–1.21 的 {Name,Properties}、26.x 的 {"":"name"} / {id,properties}、以及纯字符串。</summary>
public enum PaletteStyle
{
    Name = 0,
    Id = 1,
    String = 2,
}

public static class ChunkCodec
{
    /// <summary>1.18+ section 的位宽：max(4, ceil(log2(palette 项数)))；1 项时没有 data。</summary>
    public static int BitsFor(int paletteCount)
    {
        if (paletteCount <= 1) return 0;
        return Math.Max(4, 32 - BitOperations.LeadingZeroCount((uint)(paletteCount - 1)));
    }

    /// <summary>把 palette 下标数组打成 long[] 的大端字节（每个 long 装 floor(64/bits) 个值，不跨 long）。</summary>
    public static byte[] PackStates(int[] paletteIds, ushort[] blocks)
    {
        if (paletteIds == null) throw new ArgumentNullException(nameof(paletteIds));
        if (blocks == null) throw new ArgumentNullException(nameof(blocks));
        if (paletteIds.Length == 0) throw new ArgumentException("palette 不能为空", nameof(paletteIds));
        if (blocks.Length != 4096) throw new ArgumentException("blocks 必须 4096 项", nameof(blocks));

        long[] data = PackLongs(paletteIds.Length, blocks);
        byte[] bytes = new byte[data.Length * 8];
        for (int i = 0; i < data.Length; i++)
        {
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(i * 8, 8), data[i]);
        }
        return bytes;
    }

    /// <summary>解析 1.18+ 区块 NBT；不认识的 section（缺 block_states）跳过。</summary>
    public static DecodedChunk Decode(NbtCompound root, BlockStateTable table)
    {
        if (root == null) throw new ArgumentNullException(nameof(root));
        if (table == null) throw new ArgumentNullException(nameof(table));
        // 1.18 之前（根下套 Level）：1.13–1.17 palette 与 1.2–1.12 数字 ID 走旧格式编解码
        if (LegacyChunkCodec.IsLegacy(root)) return LegacyChunkCodec.Decode(root, table);

        DecodedChunk chunk = new DecodedChunk { Root = root, Table = table };
        chunk.DataVersion = root.GetInt("DataVersion");
        chunk.Status = root.GetString("Status");

        NbtList? sections = root.GetList("sections");
        if (sections != null)
        {
            bool sawString = false;
            bool sawName = false;
            bool sawId = false;
            foreach (NbtTag t in sections.Items)
            {
                if (t is not NbtCompound sec) continue;
                int y = SectionY(sec);
                NbtCompound? states = sec.GetCompound("block_states");
                if (states == null) continue;
                NbtList? palette = states.GetList("palette");
                if (palette == null || palette.Count == 0) continue;

                int[] ids = new int[palette.Count];
                bool brokenString = false;
                for (int i = 0; i < palette.Count; i++)
                {
                    ids[i] = table.Intern(StateOf(palette[i]));
                    // 旧实现写坏的段：字符串条目里带属性（26.3 读成空气），解码后标脏，下次写回顺手修成复合写法。
                    if (palette[i] is NbtString ps && ps.Value.IndexOf('[') >= 0) brokenString = true;
                }

                ushort[] blocks = UnpackLongs(states.GetLongArray("data"), ids.Length);
                PaletteStyle style = SectionStyleOf(palette[0]);
                chunk.Sections[y] = new SectionData { Y = y, PaletteIds = ids, Blocks = blocks, Style = style, Dirty = brokenString };
                sawString |= style == PaletteStyle.String;
                sawName |= style == PaletteStyle.Name;
                sawId |= style == PaletteStyle.Id;
            }
            // 区块默认写法只给新建 section 用：有复合条目就跟着复合（旧版 Name / 26.x Id），
            // 全字符串才用 String；最后一段不参与判断（空气段天生就是字符串）。
            chunk.Style = sawName ? PaletteStyle.Name : sawId ? PaletteStyle.Id : sawString ? PaletteStyle.String : PaletteStyle.Name;
        }

        NbtList? entities = root.GetList("block_entities");
        if (entities != null)
        {
            foreach (NbtTag t in entities.Items)
            {
                if (t is not NbtCompound be) continue;
                int x = be.GetInt("x");
                int y = be.GetInt("y");
                int z = be.GetInt("z");
                chunk.BlockEntities[DecodedChunk.BlockEntityKey(x, y, z)] = NbtIo.Write(be);
            }
        }
        return chunk;
    }

    /// <summary>
    /// 把 Sections 写回区块 NBT：只重写改动过（<see cref="SectionData.Dirty"/>）的段的 block_states，
    /// 未改动的段连同认不出的 palette 条目原样保留；其余键（biomes / BlockLight / SkyLight …）都不动。
    /// 新建的段从相邻段（或同区块任意段）复制 biomes，避免游戏按平原补。
    /// </summary>
    public static NbtCompound Encode(DecodedChunk chunk, BlockStateTable table)
    {
        if (chunk == null) throw new ArgumentNullException(nameof(chunk));
        if (table == null) throw new ArgumentNullException(nameof(table));
        if (chunk.Format != ChunkFormat.Modern) return LegacyChunkCodec.Encode(chunk, table);

        NbtCompound root = chunk.Root;
        NbtList? sections = root.GetList("sections");
        if (sections == null)
        {
            if (chunk.Sections.Count == 0) return root;
            sections = new NbtList(NbtTagType.Compound);
            root.Set("sections", sections);
        }
        if (sections.Count == 0 && sections.ElementType == NbtTagType.End) sections.ElementType = NbtTagType.Compound;

        Dictionary<int, NbtCompound> existing = new Dictionary<int, NbtCompound>();
        foreach (NbtTag t in sections.Items)
        {
            if (t is not NbtCompound sec) continue;
            int y = SectionY(sec);
            existing[y] = sec;
            if (!chunk.Sections.TryGetValue(y, out SectionData? data) || !data.Dirty) continue;
            NbtCompound states = sec.GetCompound("block_states") ?? new NbtCompound();
            // 按段写回：同一区块里复合段与字符串段可以共存（26.3 就是如此）。
            WriteStates(states, data, table, data.Style);
            sec.Set("block_states", states);
        }

        List<int> added = new List<int>();
        foreach (KeyValuePair<int, SectionData> kv in chunk.Sections)
        {
            if (!existing.ContainsKey(kv.Key)) added.Add(kv.Key);
        }
        added.Sort();
        foreach (int y in added)
        {
            SectionData data = chunk.Sections[y];
            if (y < sbyte.MinValue || y > sbyte.MaxValue)
            {
                throw new InvalidDataException("section Y 超出 byte 范围: " + y);
            }
            NbtCompound sec = new NbtCompound();
            sec.Set("Y", new NbtByte((sbyte)y));
            NbtCompound states = new NbtCompound();
            WriteStates(states, data, table, data.Style);
            sec.Set("block_states", states);
            NbtCompound? biomes = NearestBiomes(existing, y);
            if (biomes != null) sec.Set("biomes", biomes.Clone());
            sections.Add(sec);
            existing[y] = sec;
        }
        return root;
    }

    /// <summary>离 y 最近的、带 biomes 的段（同距离取下面那段）；都没有返回 null。</summary>
    private static NbtCompound? NearestBiomes(Dictionary<int, NbtCompound> sections, int y)
    {
        NbtCompound? best = null;
        int bestDistance = int.MaxValue;
        foreach (KeyValuePair<int, NbtCompound> kv in sections)
        {
            if (kv.Value.GetCompound("biomes") is not NbtCompound biomes) continue;
            if (biomes.GetList("palette") is not NbtList palette || palette.Count == 0) continue;
            int distance = Math.Abs(kv.Key - y) * 2 + (kv.Key > y ? 1 : 0);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = biomes;
            }
        }
        return best;
    }

    // ————— 内部 —————

    internal static long[] PackLongs(int paletteCount, ushort[] blocks)
    {
        int bits = BitsFor(paletteCount);
        if (bits == 0) return Array.Empty<long>();

        int perLong = 64 / bits;
        uint mask = (1u << bits) - 1;
        long[] data = new long[(blocks.Length + perLong - 1) / perLong];
        for (int i = 0; i < blocks.Length; i++)
        {
            if (blocks[i] >= paletteCount)
            {
                throw new InvalidDataException("方块索引 " + blocks[i] + " 超出 palette 项数 " + paletteCount);
            }
            data[i / perLong] |= (long)(((ulong)blocks[i] & mask) << ((i % perLong) * bits));
        }
        return data;
    }

    internal static ushort[] UnpackLongs(long[]? data, int paletteCount)
    {
        ushort[] blocks = new ushort[4096];
        int bits = BitsFor(paletteCount);
        if (bits == 0) return blocks;
        if (data == null) throw new InvalidDataException("section 缺少 block_states.data");

        int perLong = 64 / bits;
        int need = (4096 + perLong - 1) / perLong;
        if (data.Length < need)
        {
            throw new InvalidDataException("block_states.data 长度 " + data.Length + "，至少需要 " + need);
        }
        uint mask = (1u << bits) - 1;
        for (int i = 0; i < 4096; i++)
        {
            uint v = (uint)((ulong)data[i / perLong] >> ((i % perLong) * bits)) & mask;
            if (v >= paletteCount)
            {
                throw new InvalidDataException("block_states.data 里的索引 " + v + " 超出 palette 项数 " + paletteCount);
            }
            blocks[i] = (ushort)v;
        }
        return blocks;
    }

    private static void WriteStates(NbtCompound states, SectionData data, BlockStateTable table, PaletteStyle style = PaletteStyle.Name)
    {
        if (data.PaletteIds == null || data.PaletteIds.Length == 0)
        {
            throw new InvalidDataException("section " + data.Y + " 的 palette 为空");
        }
        if (data.Blocks == null || data.Blocks.Length != 4096)
        {
            throw new InvalidDataException("section " + data.Y + " 的 Blocks 必须 4096 项");
        }

        Dictionary<int, int> lookup = new Dictionary<int, int>();
        List<int> paletteIds = new List<int>();
        ushort[] indices = new ushort[4096];
        for (int i = 0; i < 4096; i++)
        {
            int pi = data.Blocks[i];
            if (pi >= data.PaletteIds.Length)
            {
                throw new InvalidDataException("section " + data.Y + " 的方块索引越界");
            }
            int id = data.PaletteIds[pi];
            if (!lookup.TryGetValue(id, out int idx))
            {
                idx = paletteIds.Count;
                lookup.Add(id, idx);
                paletteIds.Add(id);
            }
            indices[i] = (ushort)idx;
        }

        // 字符串条目在 26.3 里按「资源名」解析，带属性的规范串（minecraft:wheat[age=7]）不是合法
        // 资源名，整格会被当成空气。真实存档踩过：回滚只改金块，却把同段小麦写成字符串后全成了空气。
        // 所以字符串段里只要出现带属性的状态，就改用复合写法（{"":name} / {id,properties}）。
        PaletteStyle actual = style;
        if (actual == PaletteStyle.String && HasProperties(paletteIds, table)) actual = PaletteStyle.Id;

        NbtList palette = new NbtList(actual == PaletteStyle.String ? NbtTagType.String : NbtTagType.Compound);
        foreach (int id in paletteIds)
        {
            if (id < 0 || id >= table.Count)
            {
                throw new InvalidDataException("方块状态 id " + id + " 不在 intern 表里");
            }
            string canonical = table.Get(id);
            if (canonical == UnrecognizedState) throw UnrecognizedEntry(data.Y);
            palette.Add(actual switch
            {
                PaletteStyle.String => (NbtTag)new NbtString(canonical),
                PaletteStyle.Id => StateToIdNbt(canonical),
                _ => StateToNbt(canonical),
            });
        }
        states.Set("palette", palette);

        if (paletteIds.Count == 1)
        {
            states.Remove("data");
        }
        else
        {
            states.Set("data", new NbtLongArray(PackLongs(paletteIds.Count, indices)));
        }
    }

    /// <summary>按 palette 第一项判断这一段的写法；与 StateOf 支持的三套语义一一对应。</summary>
    private static PaletteStyle SectionStyleOf(NbtTag first)
    {
        if (first is NbtString) return PaletteStyle.String;
        if (first is NbtCompound c && !c.Has("Name") && (c.Has("id") || c.Has(""))) return PaletteStyle.Id;
        return PaletteStyle.Name;
    }

    private static bool HasProperties(IEnumerable<int> ids, BlockStateTable table)
    {
        foreach (int id in ids)
        {
            if (table.Get(id).IndexOf('[') >= 0) return true;
        }
        return false;
    }

    /// <summary>
    /// 认不出的 palette 条目（既没有 Name / "" / id）解码成这个占位状态，不再兜底成空气：
    /// 没改动的段原样保留它；要改写的段里还留着它就拒绝写回（见 <see cref="UnrecognizedEntry"/>）。
    /// </summary>
    public const string UnrecognizedState = "tipcl:unrecognized_palette_entry";

    internal static InvalidDataException UnrecognizedEntry(int sectionY)
        => new InvalidDataException(I18nCore.Tr("区块第 {y} 段里有认不出的方块条目，为免写成空气，拒绝改写这一段")
            .Replace("{y}", sectionY.ToString(CultureInfo.InvariantCulture)));

    private static string StateOf(NbtTag tag)
    {
        if (tag is NbtString str) return str.Value.Length == 0 ? UnrecognizedState : str.Value;
        if (tag is not NbtCompound c) return UnrecognizedState;
        string name = c.GetString("Name", "");
        if (name.Length == 0 && c.Get("") is NbtString bare) name = bare.Value;
        if (name.Length == 0) name = c.GetString("id", "");
        if (name.Length == 0) return UnrecognizedState;
        List<KeyValuePair<string, string>>? props = null;
        if ((c.GetCompound("Properties") ?? c.GetCompound("properties")) is NbtCompound pc && pc.Count > 0)
        {
            props = new List<KeyValuePair<string, string>>(pc.Count);
            foreach (KeyValuePair<string, NbtTag> kv in pc)
            {
                string? text = ScalarText(kv.Value);
                // 值不是标量、或含规范串的分隔符：还原不回去，当认不出的条目（不改写就原样保留）。
                if (text == null || HasDelimiter(kv.Key) || HasDelimiter(text)) return UnrecognizedState;
                props.Add(new KeyValuePair<string, string>(kv.Key, text));
            }
        }
        if (HasDelimiter(name)) return UnrecognizedState;
        return BlockStateTable.Canonical(name, props);
    }

    private static bool HasDelimiter(string s)
        => s.IndexOf('[') >= 0 || s.IndexOf(']') >= 0 || s.IndexOf(',') >= 0 || s.IndexOf('=') >= 0;

    /// <summary>属性值理论上都是字符串；遇到数字类型也按本文形式接住；其它类型返回 null。</summary>
    private static string? ScalarText(NbtTag tag)
    {
        switch (tag)
        {
            case NbtString s: return s.Value;
            case NbtByte b: return b.Value.ToString(CultureInfo.InvariantCulture);
            case NbtShort s: return s.Value.ToString(CultureInfo.InvariantCulture);
            case NbtInt i: return i.Value.ToString(CultureInfo.InvariantCulture);
            case NbtLong l: return l.Value.ToString(CultureInfo.InvariantCulture);
            case NbtFloat f: return f.Value.ToString("R", CultureInfo.InvariantCulture);
            case NbtDouble d: return d.Value.ToString("R", CultureInfo.InvariantCulture);
            default: return null;
        }
    }

    /// <summary>26.x 的写法：无属性用 {"":"name"}，有属性用 {"id":name,"properties":{...}}。</summary>
    private static NbtCompound StateToIdNbt(string canonical)
    {
        int br = canonical.IndexOf('[');
        string name = br < 0 ? canonical : canonical.Substring(0, br);
        NbtCompound c = new NbtCompound();
        if (br < 0)
        {
            c.Set("", new NbtString(name));
            return c;
        }
        c.Set("id", new NbtString(name));
        NbtCompound props = new NbtCompound();
        string inner = canonical.Substring(br + 1).TrimEnd(']');
        foreach (string pair in inner.Split(','))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            props.Set(pair.Substring(0, eq), new NbtString(pair.Substring(eq + 1)));
        }
        c.Set("properties", props);
        return c;
    }

    private static NbtCompound StateToNbt(string canonical)
    {
        if (string.IsNullOrEmpty(canonical)) canonical = "minecraft:air";
        NbtCompound c = new NbtCompound();
        int bracket = canonical.IndexOf('[');
        string name = bracket < 0 ? canonical : canonical.Substring(0, bracket);
        c.Set("Name", new NbtString(name));
        if (bracket >= 0 && canonical.EndsWith("]", StringComparison.Ordinal))
        {
            string inner = canonical.Substring(bracket + 1, canonical.Length - bracket - 2);
            if (inner.Length > 0)
            {
                NbtCompound props = new NbtCompound();
                foreach (string pair in inner.Split(','))
                {
                    int eq = pair.IndexOf('=');
                    if (eq <= 0) continue;
                    props.Set(pair.Substring(0, eq), new NbtString(pair.Substring(eq + 1)));
                }
                if (props.Count > 0) c.Set("Properties", props);
            }
        }
        return c;
    }

    private static int SectionY(NbtCompound sec)
    {
        switch (sec.Get("Y"))
        {
            case NbtByte b: return b.Value;
            case NbtShort s: return s.Value;
            case NbtInt i: return i.Value;
            case NbtLong l: return (int)l.Value;
            default: return 0;
        }
    }
}
