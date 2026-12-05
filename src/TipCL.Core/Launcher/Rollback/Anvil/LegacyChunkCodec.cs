// 1.18 之前的区块格式（根下套一层 Level）。ChunkCodec.Decode/Encode 见到 Level 就转到这里。
//
//   * Numeric   ：1.2.1–1.12.2 Anvil 数字 ID。Level.Sections[] = { Y, Blocks byte[4096], Data nibble[2048], Add nibble[2048]? }；
//                 DataVersion < 1451（17w47a，扁平化）或干脆没有 DataVersion（1.8 及更早）。
//   * Flattened ：1.13–1.17.1。Level.Sections[] = { Y, Palette [{Name,Properties}], BlockStates long[] }；
//                 DataVersion < 2529（20w17a，1.16 快照）时 BlockStates **跨 long 紧密打包**，之后不跨 long。
//                 位宽 = max(4, ceil(log2(palette 项数)))，与 1.18+ 不同：只有 1 项也照样带 BlockStates（4 位）。
//
// 方块索引与 1.18+ 相同：(y&15)*256 + z*16 + x。
// 数字 ID 的规范串：minecraft:<1.12 名字>[data=<meta>]（meta=0 不带方括号），认不出的 ID 写成 legacy:id_<n>；
// 这样 diff / 聚类照常工作，写回时再反解成 Blocks/Data/Add，不会和 1.13+ 的状态串混在一起。
//
// 不在本类处理（见 WorldFormat）：Beta 的 McRegion（.mcr）、Alpha 的分目录区块、基岩版 LevelDB——只能整档快照/回档。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>区块的存储格式。数字值不落盘，可以随意加。</summary>
public enum ChunkFormat
{
    /// <summary>1.18+：根级 sections / block_states。</summary>
    Modern = 0,

    /// <summary>1.13–1.17：Level.Sections[].Palette + BlockStates。</summary>
    Flattened = 1,

    /// <summary>1.2.1–1.12.2：Level.Sections[].Blocks/Data/Add 数字 ID。</summary>
    Numeric = 2,
}

public static class LegacyChunkCodec
{
    /// <summary>17w47a：扁平化（Palette + BlockStates）。</summary>
    public const int FlatteningDataVersion = 1451;

    /// <summary>1.14：isLightOn + 光照引擎重写；之前的版本不认 isLightOn。</summary>
    public const int LightEngineDataVersion = 1952;

    /// <summary>20w17a：BlockStates / Heightmaps 改成不跨 long 打包。</summary>
    public const int NoSpanningDataVersion = 2529;

    /// <summary>20w45a：实体挪到 entities/*.mca。</summary>
    public const int EntitiesSplitDataVersion = 2681;

    /// <summary>21w43a：去掉 Level 外壳，sections / block_states（1.18）。</summary>
    public const int ModernDataVersion = 2844;

    /// <summary>根下有 Level 且没有 1.18 的 sections，就是旧格式。</summary>
    public static bool IsLegacy(NbtCompound root)
    {
        if (root == null) return false;
        if (root.Has("sections")) return false;
        return root.GetCompound("Level") != null;
    }

    // ————— 解码 —————

    public static DecodedChunk Decode(NbtCompound root, BlockStateTable table)
    {
        if (root == null) throw new ArgumentNullException(nameof(root));
        if (table == null) throw new ArgumentNullException(nameof(table));
        NbtCompound level = root.GetCompound("Level") ?? throw new InvalidDataException("区块缺少 Level");

        int dv = root.GetInt("DataVersion", 0);
        bool flattened = dv >= FlatteningDataVersion || (dv == 0 && HasPalette(level));
        DecodedChunk chunk = new DecodedChunk
        {
            Root = root,
            Table = table,
            DataVersion = dv,
            Format = flattened ? ChunkFormat.Flattened : ChunkFormat.Numeric,
            Style = PaletteStyle.Name,
        };
        chunk.Status = NormalizeStatus(level, flattened);

        NbtList? sections = level.GetList("Sections");
        if (sections != null)
        {
            foreach (NbtTag t in sections.Items)
            {
                if (!(t is NbtCompound sec)) continue;
                int y = SectionY(sec);
                SectionData? data = flattened ? DecodeFlattened(sec, y, dv, table) : DecodeNumeric(sec, y, table);
                if (data != null) chunk.Sections[y] = data;
            }
        }

        NbtList? bes = level.GetList("TileEntities");
        if (bes != null)
        {
            foreach (NbtTag t in bes.Items)
            {
                if (!(t is NbtCompound be)) continue;
                chunk.BlockEntities[DecodedChunk.BlockEntityKey(be.GetInt("x"), be.GetInt("y"), be.GetInt("z"))] = NbtIo.Write(be);
            }
        }
        return chunk;
    }

    private static bool HasPalette(NbtCompound level)
    {
        NbtList? sections = level.GetList("Sections");
        if (sections == null) return false;
        foreach (NbtTag t in sections.Items)
        {
            if (t is NbtCompound sec && sec.Has("Palette")) return true;
        }
        return false;
    }

    /// <summary>把各版本的「已生成完」统一成 minecraft:full，WorldDiff 只比完整区块。</summary>
    public static string NormalizeStatus(NbtCompound level, bool flattened)
    {
        if (flattened)
        {
            string s = level.GetString("Status", "");
            string bare = s.StartsWith("minecraft:", StringComparison.Ordinal) ? s.Substring("minecraft:".Length) : s;
            // 1.13 用 postprocessed / fullchunk，1.14+ 用 full
            if (bare == "full" || bare == "postprocessed" || bare == "fullchunk") return "minecraft:full";
            return s;
        }
        // 1.12 及更早没有 Status：TerrainPopulated=1 即已装饰完
        return level.Get("TerrainPopulated") is NbtByte b && b.Value != 0 ? "minecraft:full" : "terrain";
    }

    private static SectionData? DecodeFlattened(NbtCompound sec, int y, int dv, BlockStateTable table)
    {
        NbtList? palette = sec.GetList("Palette");
        if (palette == null || palette.Count == 0) return null; // 只有光照的空段（Y=-1 / 16）
        int[] ids = new int[palette.Count];
        for (int i = 0; i < palette.Count; i++)
        {
            ids[i] = table.Intern(StateOf(palette[i]));
        }
        int bits = FlattenedBits(ids.Length);
        long[]? data = sec.GetLongArray("BlockStates");
        ushort[] blocks;
        if (data == null || data.Length == 0)
        {
            if (ids.Length > 1) throw new InvalidDataException("section " + y + " 缺少 BlockStates");
            blocks = new ushort[4096];
        }
        else
        {
            blocks = Unpack(data, bits, dv < NoSpanningDataVersion, ids.Length);
        }
        return new SectionData { Y = y, PaletteIds = ids, Blocks = blocks, Style = PaletteStyle.Name };
    }

    private static SectionData? DecodeNumeric(NbtCompound sec, int y, BlockStateTable table)
    {
        byte[]? blocks = (sec.Get("Blocks") as NbtByteArray)?.Value;
        if (blocks == null || blocks.Length < 4096) return null;
        byte[]? meta = (sec.Get("Data") as NbtByteArray)?.Value;
        byte[]? add = (sec.Get("Add") as NbtByteArray)?.Value;

        Dictionary<int, int> lookup = new Dictionary<int, int>();
        List<int> ids = new List<int>();
        ushort[] indices = new ushort[4096];
        for (int i = 0; i < 4096; i++)
        {
            int id = blocks[i] & 0xFF;
            if (add != null && add.Length >= 2048) id |= Nibble(add, i) << 8;
            int m = meta != null && meta.Length >= 2048 ? Nibble(meta, i) : 0;
            int key = (id << 4) | m;
            if (!lookup.TryGetValue(key, out int pi))
            {
                pi = ids.Count;
                lookup.Add(key, pi);
                ids.Add(table.Intern(NumericState(id, m)));
            }
            indices[i] = (ushort)pi;
        }
        return new SectionData { Y = y, PaletteIds = ids.ToArray(), Blocks = indices, Style = PaletteStyle.Name };
    }

    // ————— 编码 —————

    /// <summary>把 Sections 写回 Level.Sections：只改方块数组，光照、生物群系等其余键原样保留。</summary>
    public static NbtCompound Encode(DecodedChunk chunk, BlockStateTable table)
    {
        if (chunk == null) throw new ArgumentNullException(nameof(chunk));
        if (table == null) throw new ArgumentNullException(nameof(table));
        NbtCompound root = chunk.Root;
        NbtCompound? level = root.GetCompound("Level");
        if (level == null)
        {
            level = new NbtCompound();
            root.Set("Level", level);
        }
        NbtList? sections = level.GetList("Sections");
        if (sections == null)
        {
            if (chunk.Sections.Count == 0) return root;
            sections = new NbtList(NbtTagType.Compound);
            level.Set("Sections", sections);
        }

        Dictionary<int, NbtCompound> byY = new Dictionary<int, NbtCompound>();
        foreach (NbtTag t in sections.Items)
        {
            if (t is NbtCompound sec) byY[SectionY(sec)] = sec;
        }

        List<int> ys = new List<int>(chunk.Sections.Keys);
        ys.Sort();
        foreach (int y in ys)
        {
            SectionData data = chunk.Sections[y];
            if (!byY.TryGetValue(y, out NbtCompound? sec))
            {
                if (y < sbyte.MinValue || y > sbyte.MaxValue) throw new InvalidDataException("section Y 超出 byte 范围: " + y);
                sec = new NbtCompound();
                sec.Set("Y", new NbtByte((sbyte)y));
                if (chunk.Format == ChunkFormat.Numeric || chunk.DataVersion < LightEngineDataVersion)
                {
                    // 1.13 及更早读 section 时直接 new NibbleArray(BlockLight)，缺了会越界，所以新段补上全暗/全亮。
                    byte[] sky = new byte[2048];
                    for (int i = 0; i < sky.Length; i++) sky[i] = 0xFF;
                    sec.Set("BlockLight", new NbtByteArray(new byte[2048]));
                    sec.Set("SkyLight", new NbtByteArray(sky));
                }
                sections.Add(sec);
                byY[y] = sec;
            }
            if (chunk.Format == ChunkFormat.Numeric) WriteNumeric(sec, data, table);
            else WriteFlattened(sec, data, table, chunk.DataVersion);
        }

        NbtList? bes = level.GetList("TileEntities");
        if (bes != null && bes.Count == 0 && bes.ElementType == NbtTagType.End) bes.ElementType = NbtTagType.Compound;
        return root;
    }

    private static void WriteFlattened(NbtCompound sec, SectionData data, BlockStateTable table, int dv)
    {
        Compact(data, out List<int> paletteIds, out ushort[] indices);
        NbtList palette = new NbtList(NbtTagType.Compound);
        foreach (int id in paletteIds)
        {
            if (id < 0 || id >= table.Count) throw new InvalidDataException("方块状态 id " + id + " 不在 intern 表里");
            palette.Add(StateToNbt(table.Get(id)));
        }
        sec.Set("Palette", palette);
        sec.Set("BlockStates", new NbtLongArray(Pack(indices, FlattenedBits(paletteIds.Count), dv < NoSpanningDataVersion)));
    }

    private static void WriteNumeric(NbtCompound sec, SectionData data, BlockStateTable table)
    {
        byte[] blocks = new byte[4096];
        byte[] meta = new byte[2048];
        byte[] add = new byte[2048];
        bool needAdd = false;

        int[] ids = new int[data.PaletteIds.Length];
        int[] metas = new int[data.PaletteIds.Length];
        for (int p = 0; p < data.PaletteIds.Length; p++)
        {
            int sid = data.PaletteIds[p];
            if (sid < 0 || sid >= table.Count) throw new InvalidDataException("方块状态 id " + sid + " 不在 intern 表里");
            ParseNumericState(table.Get(sid), out ids[p], out metas[p]);
        }
        for (int i = 0; i < 4096; i++)
        {
            int pi = data.Blocks[i];
            if (pi >= ids.Length) throw new InvalidDataException("section " + data.Y + " 的方块索引越界");
            int id = ids[pi];
            blocks[i] = (byte)(id & 0xFF);
            SetNibble(meta, i, metas[pi]);
            int hi = (id >> 8) & 0xF;
            if (hi != 0)
            {
                needAdd = true;
                SetNibble(add, i, hi);
            }
        }
        sec.Set("Blocks", new NbtByteArray(blocks));
        sec.Set("Data", new NbtByteArray(meta));
        if (needAdd) sec.Set("Add", new NbtByteArray(add));
        else sec.Remove("Add");
    }

    private static void Compact(SectionData data, out List<int> paletteIds, out ushort[] indices)
    {
        if (data.PaletteIds == null || data.PaletteIds.Length == 0) throw new InvalidDataException("section " + data.Y + " 的 palette 为空");
        if (data.Blocks == null || data.Blocks.Length != 4096) throw new InvalidDataException("section " + data.Y + " 的 Blocks 必须 4096 项");
        Dictionary<int, int> lookup = new Dictionary<int, int>();
        paletteIds = new List<int>();
        indices = new ushort[4096];
        for (int i = 0; i < 4096; i++)
        {
            int pi = data.Blocks[i];
            if (pi >= data.PaletteIds.Length) throw new InvalidDataException("section " + data.Y + " 的方块索引越界");
            int id = data.PaletteIds[pi];
            if (!lookup.TryGetValue(id, out int idx))
            {
                idx = paletteIds.Count;
                lookup.Add(id, idx);
                paletteIds.Add(id);
            }
            indices[i] = (ushort)idx;
        }
    }

    // ————— 写后修补 —————

    /// <summary>
    /// 旧格式的写后修补（ChunkPostWrite.Prepare 转过来）：
    ///   * 1.14–1.17：isLightOn=0，游戏加载时丢弃存档光照重算（光照数组保留，旧版本缺了会越界）；
    ///   * 1.13 及 1.12-：LightPopulated=0，触发重新打光；
    ///   * 高度图：1.13–1.17 重算已有的 Heightmaps 四种（9 位，按版本跨/不跨 long），1.12- 重算 HeightMap int[256]。
    /// </summary>
    public static void PostWrite(DecodedChunk chunk)
    {
        if (chunk == null) throw new ArgumentNullException(nameof(chunk));
        NbtCompound? level = chunk.Root.GetCompound("Level");
        if (level == null) return;
        BlockStateTable table = chunk.Table ?? BlockStateTable.Shared;

        int[] surface = NewColumns(), motion = NewColumns(), noLeaves = NewColumns(), ocean = NewColumns(), opaque = NewColumns();
        foreach (SectionData section in chunk.Sections.Values)
        {
            int baseY = section.Y * 16;
            string[] names = new string[section.PaletteIds.Length];
            for (int p = 0; p < names.Length; p++) names[p] = BaseName(table.NameOf(section.PaletteIds[p]));
            for (int i = 0; i < 4096 && i < section.Blocks.Length; i++)
            {
                int pi = section.Blocks[i];
                if (pi >= names.Length) continue;
                string name = names[pi];
                if (BlockShapes.IsAir(name)) continue;
                int col = (i & 15) | (((i >> 4) & 15) << 4);
                int y = baseY + (i >> 8);
                if (y > surface[col]) surface[col] = y;
                bool blocks = BlockShapes.BlocksMotion(name);
                bool fluid = BlockShapes.IsFluid(name) || IsLegacyFluid(name);
                if (blocks || fluid)
                {
                    if (y > motion[col]) motion[col] = y;
                    if (!BlockShapes.IsLeaves(name) && !name.EndsWith(":leaves2", StringComparison.Ordinal) && y > noLeaves[col]) noLeaves[col] = y;
                    if (y > opaque[col]) opaque[col] = y;
                }
                if (blocks && y > ocean[col]) ocean[col] = y;
            }
        }

        if (chunk.Format == ChunkFormat.Numeric)
        {
            level.Set("LightPopulated", new NbtByte(0));
            int[] hm = new int[256];
            for (int c = 0; c < 256; c++) hm[c] = opaque[c] == int.MinValue ? 0 : opaque[c] + 1;
            level.Set("HeightMap", new NbtIntArray(hm));
            return;
        }

        level.Set("isLightOn", new NbtByte(0));
        if (chunk.DataVersion < LightEngineDataVersion) level.Set("LightPopulated", new NbtByte(0));
        NbtCompound? heightmaps = level.GetCompound("Heightmaps");
        if (heightmaps == null) return; // 没有就不造：游戏会按状态补齐缺的高度图
        bool spanning = chunk.DataVersion < NoSpanningDataVersion;
        Replace(heightmaps, "WORLD_SURFACE", surface, spanning);
        Replace(heightmaps, "MOTION_BLOCKING", motion, spanning);
        Replace(heightmaps, "MOTION_BLOCKING_NO_LEAVES", noLeaves, spanning);
        Replace(heightmaps, "OCEAN_FLOOR", ocean, spanning);
    }

    private static void Replace(NbtCompound heightmaps, string key, int[] tops, bool spanning)
    {
        if (!heightmaps.Has(key)) return;
        ushort[] values = new ushort[256];
        for (int c = 0; c < 256; c++) values[c] = (ushort)(tops[c] == int.MinValue ? 0 : Math.Min(511, tops[c] + 1));
        heightmaps.Set(key, new NbtLongArray(PackAny(values, 9, spanning)));
    }

    private static bool IsLegacyFluid(string name)
        => name == "minecraft:flowing_water" || name == "minecraft:flowing_lava";

    private static string BaseName(string name)
    {
        int i = name.IndexOf('[');
        return i < 0 ? name : name.Substring(0, i);
    }

    private static int[] NewColumns()
    {
        int[] v = new int[256];
        for (int i = 0; i < v.Length; i++) v[i] = int.MinValue;
        return v;
    }

    // ————— 方块实体容器 —————

    /// <summary>区块的方块实体列表：1.18+ 根级 block_entities，旧格式 Level.TileEntities。</summary>
    public static NbtList? BlockEntityList(NbtCompound root)
    {
        NbtList? modern = root.GetList("block_entities");
        if (modern != null) return modern;
        return IsLegacy(root) ? root.GetCompound("Level")!.GetList("TileEntities") : null;
    }

    public static void SetBlockEntityList(NbtCompound root, NbtList list)
    {
        if (IsLegacy(root)) root.GetCompound("Level")!.Set("TileEntities", list);
        else root.Set("block_entities", list);
    }

    // ————— 位打包 —————

    /// <summary>1.13–1.17 的 BlockStates 位宽：至少 4 位（只有 1 项也是 4）。</summary>
    public static int FlattenedBits(int paletteCount)
    {
        int bits = 4;
        while ((1 << bits) < paletteCount) bits++;
        return bits;
    }

    /// <summary>4096 个下标打包；spanning=true 时按 1.13–1.15 的紧密写法（值可以跨两个 long）。</summary>
    public static long[] Pack(ushort[] indices, int bits, bool spanning)
    {
        if (indices == null) throw new ArgumentNullException(nameof(indices));
        if (indices.Length != 4096) throw new ArgumentException("必须 4096 项", nameof(indices));
        return PackAny(indices, bits, spanning);
    }

    private static long[] PackAny(ushort[] values, int bits, bool spanning)
    {
        if (bits < 1 || bits > 16) throw new ArgumentOutOfRangeException(nameof(bits));
        ulong mask = (1UL << bits) - 1;
        if (spanning)
        {
            long[] data = new long[(values.Length * bits + 63) / 64];
            for (int i = 0; i < values.Length; i++)
            {
                ulong v = values[i];
                if (v > mask) throw new InvalidDataException("值 " + v + " 超出 " + bits + " 位");
                long bit = (long)i * bits;
                int w = (int)(bit >> 6);
                int off = (int)(bit & 63);
                data[w] = (long)((ulong)data[w] | (v << off));
                if (off + bits > 64) data[w + 1] = (long)((ulong)data[w + 1] | (v >> (64 - off)));
            }
            return data;
        }
        int perLong = 64 / bits;
        long[] packed = new long[(values.Length + perLong - 1) / perLong];
        for (int i = 0; i < values.Length; i++)
        {
            ulong v = values[i];
            if (v > mask) throw new InvalidDataException("值 " + v + " 超出 " + bits + " 位");
            packed[i / perLong] = (long)((ulong)packed[i / perLong] | (v << ((i % perLong) * bits)));
        }
        return packed;
    }

    public static ushort[] Unpack(long[] data, int bits, bool spanning, int paletteCount)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        ushort[] blocks = new ushort[4096];
        ulong mask = (1UL << bits) - 1;
        if (spanning)
        {
            int need = 4096 * bits / 64;
            if (data.Length < need) throw new InvalidDataException("BlockStates 长度 " + data.Length + "，至少需要 " + need);
            for (int i = 0; i < 4096; i++)
            {
                long bit = (long)i * bits;
                int w = (int)(bit >> 6);
                int off = (int)(bit & 63);
                ulong v = (ulong)data[w] >> off;
                if (off + bits > 64) v |= (ulong)data[w + 1] << (64 - off);
                blocks[i] = Check((uint)(v & mask), paletteCount);
            }
            return blocks;
        }
        int perLong = 64 / bits;
        int needLongs = (4096 + perLong - 1) / perLong;
        if (data.Length < needLongs) throw new InvalidDataException("BlockStates 长度 " + data.Length + "，至少需要 " + needLongs);
        for (int i = 0; i < 4096; i++)
        {
            ulong v = (ulong)data[i / perLong] >> ((i % perLong) * bits);
            blocks[i] = Check((uint)(v & mask), paletteCount);
        }
        return blocks;
    }

    private static ushort Check(uint v, int paletteCount)
    {
        if (v >= paletteCount) throw new InvalidDataException("BlockStates 里的索引 " + v + " 超出 palette 项数 " + paletteCount);
        return (ushort)v;
    }

    private static int Nibble(byte[] arr, int i)
        => (i & 1) == 0 ? arr[i >> 1] & 0x0F : (arr[i >> 1] >> 4) & 0x0F;

    private static void SetNibble(byte[] arr, int i, int v)
    {
        int b = i >> 1;
        if ((i & 1) == 0) arr[b] = (byte)((arr[b] & 0xF0) | (v & 0x0F));
        else arr[b] = (byte)((arr[b] & 0x0F) | ((v & 0x0F) << 4));
    }

    // ————— 状态串 —————

    private static string StateOf(NbtTag tag)
    {
        if (!(tag is NbtCompound c)) throw new InvalidDataException("Palette 项不是 Compound");
        string name = c.GetString("Name", "minecraft:air");
        List<KeyValuePair<string, string>>? props = null;
        if (c.GetCompound("Properties") is NbtCompound pc && pc.Count > 0)
        {
            props = new List<KeyValuePair<string, string>>(pc.Count);
            foreach (KeyValuePair<string, NbtTag> kv in pc)
            {
                props.Add(new KeyValuePair<string, string>(kv.Key, kv.Value is NbtString s ? s.Value : ""));
            }
        }
        return BlockStateTable.Canonical(name, props);
    }

    private static NbtCompound StateToNbt(string canonical)
    {
        NbtCompound c = new NbtCompound();
        int br = canonical.IndexOf('[');
        c.Set("Name", new NbtString(br < 0 ? canonical : canonical.Substring(0, br)));
        if (br >= 0 && canonical.EndsWith("]", StringComparison.Ordinal))
        {
            NbtCompound props = new NbtCompound();
            foreach (string pair in canonical.Substring(br + 1, canonical.Length - br - 2).Split(','))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0) props.Set(pair.Substring(0, eq), new NbtString(pair.Substring(eq + 1)));
            }
            if (props.Count > 0) c.Set("Properties", props);
        }
        return c;
    }

    /// <summary>数字 ID + meta → 规范串。</summary>
    public static string NumericState(int id, int meta)
    {
        string name = id >= 0 && id < NumericNames.Length && NumericNames[id] != null
            ? "minecraft:" + NumericNames[id]
            : "legacy:id_" + id.ToString(CultureInfo.InvariantCulture);
        return meta == 0 ? name : name + "[data=" + meta.ToString(CultureInfo.InvariantCulture) + "]";
    }

    /// <summary>规范串 → 数字 ID + meta；不是旧格式能表达的方块直接报错（不会悄悄写成空气）。</summary>
    public static void ParseNumericState(string canonical, out int id, out int meta)
    {
        int br = canonical.IndexOf('[');
        string name = br < 0 ? canonical : canonical.Substring(0, br);
        meta = 0;
        if (br >= 0)
        {
            foreach (string pair in canonical.Substring(br + 1).TrimEnd(']').Split(','))
            {
                if (pair.StartsWith("data=", StringComparison.Ordinal)
                    && int.TryParse(pair.Substring(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
                {
                    meta = m & 0xF;
                }
            }
        }
        if (name.StartsWith("legacy:id_", StringComparison.Ordinal)
            && int.TryParse(name.Substring("legacy:id_".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int raw))
        {
            id = raw;
            return;
        }
        if (ReverseNames.TryGetValue(name, out int known))
        {
            id = known;
            return;
        }
        throw new InvalidDataException("1.12 及更早的区块里没有方块 " + name + "，无法写回");
    }

    // 注意：静态字段按源码顺序初始化，ReverseNames 必须写在 NumericNames 之后（见文件末尾）。
    private static Dictionary<string, int> BuildReverse()
    {
        Dictionary<string, int> map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < NumericNames.Length; i++)
        {
            if (NumericNames[i] != null && !map.ContainsKey("minecraft:" + NumericNames[i])) map.Add("minecraft:" + NumericNames[i], i);
        }
        return map;
    }

    /// <summary>1.12.2 原版方块数字 ID → 注册名（0–255）。模组方块（&gt;255 或空位）落到 legacy:id_N。</summary>
    public static readonly string?[] NumericNames = BuildNames();

    private static readonly Dictionary<string, int> ReverseNames = BuildReverse();

    private static string?[] BuildNames()
    {
        string[] a =
        {
            "air", "stone", "grass", "dirt", "cobblestone", "planks", "sapling", "bedrock", "flowing_water", "water",
            "flowing_lava", "lava", "sand", "gravel", "gold_ore", "iron_ore", "coal_ore", "log", "leaves", "sponge",
            "glass", "lapis_ore", "lapis_block", "dispenser", "sandstone", "noteblock", "bed", "golden_rail", "detector_rail", "sticky_piston",
            "web", "tallgrass", "deadbush", "piston", "piston_head", "wool", "piston_extension", "yellow_flower", "red_flower", "brown_mushroom",
            "red_mushroom", "gold_block", "iron_block", "double_stone_slab", "stone_slab", "brick_block", "tnt", "bookshelf", "mossy_cobblestone", "obsidian",
            "torch", "fire", "mob_spawner", "oak_stairs", "chest", "redstone_wire", "diamond_ore", "diamond_block", "crafting_table", "wheat",
            "farmland", "furnace", "lit_furnace", "standing_sign", "wooden_door", "ladder", "rail", "stone_stairs", "wall_sign", "lever",
            "stone_pressure_plate", "iron_door", "wooden_pressure_plate", "redstone_ore", "lit_redstone_ore", "unlit_redstone_torch", "redstone_torch", "stone_button", "snow_layer", "ice",
            "snow", "cactus", "clay", "reeds", "jukebox", "fence", "pumpkin", "netherrack", "soul_sand", "glowstone",
            "portal", "lit_pumpkin", "cake", "unpowered_repeater", "powered_repeater", "stained_glass", "trapdoor", "monster_egg", "stonebrick", "brown_mushroom_block",
            "red_mushroom_block", "iron_bars", "glass_pane", "melon_block", "pumpkin_stem", "melon_stem", "vine", "fence_gate", "brick_stairs", "stone_brick_stairs",
            "mycelium", "waterlily", "nether_brick", "nether_brick_fence", "nether_brick_stairs", "nether_wart", "enchanting_table", "brewing_stand", "cauldron", "end_portal",
            "end_portal_frame", "end_stone", "dragon_egg", "redstone_lamp", "lit_redstone_lamp", "double_wooden_slab", "wooden_slab", "cocoa", "sandstone_stairs", "emerald_ore",
            "ender_chest", "tripwire_hook", "tripwire", "emerald_block", "spruce_stairs", "birch_stairs", "jungle_stairs", "command_block", "beacon", "cobblestone_wall",
            "flower_pot", "carrots", "potatoes", "wooden_button", "skull", "anvil", "trapped_chest", "light_weighted_pressure_plate", "heavy_weighted_pressure_plate", "unpowered_comparator",
            "powered_comparator", "daylight_detector", "redstone_block", "quartz_ore", "hopper", "quartz_block", "quartz_stairs", "activator_rail", "dropper", "stained_hardened_clay",
            "stained_glass_pane", "leaves2", "log2", "acacia_stairs", "dark_oak_stairs", "slime", "barrier", "iron_trapdoor", "prismarine", "sea_lantern",
            "hay_block", "carpet", "hardened_clay", "coal_block", "packed_ice", "double_plant", "standing_banner", "wall_banner", "daylight_detector_inverted", "red_sandstone",
            "red_sandstone_stairs", "double_stone_slab2", "stone_slab2", "spruce_fence_gate", "birch_fence_gate", "jungle_fence_gate", "dark_oak_fence_gate", "acacia_fence_gate", "spruce_fence", "birch_fence",
            "jungle_fence", "dark_oak_fence", "acacia_fence", "spruce_door", "birch_door", "jungle_door", "acacia_door", "dark_oak_door", "end_rod", "chorus_plant",
            "chorus_flower", "purpur_block", "purpur_pillar", "purpur_stairs", "purpur_double_slab", "purpur_slab", "end_bricks", "beetroots", "grass_path", "end_gateway",
            "repeating_command_block", "chain_command_block", "frosted_ice", "magma", "nether_wart_block", "red_nether_brick", "bone_block", "structure_void", "observer",
        };
        string?[] names = new string?[256];
        for (int i = 0; i < a.Length; i++) names[i] = a[i];
        string[] colors = { "white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray", "silver", "cyan", "purple", "blue", "brown", "green", "red", "black" };
        for (int i = 0; i < 16; i++)
        {
            names[219 + i] = colors[i] + "_shulker_box";
            names[235 + i] = colors[i] + "_glazed_terracotta";
        }
        names[251] = "concrete";
        names[252] = "concrete_powder";
        names[255] = "structure_block";
        return names;
    }

    private static int SectionY(NbtCompound sec)
    {
        switch (sec.Get("Y"))
        {
            case NbtByte b: return b.Value;
            case NbtShort s: return s.Value;
            case NbtInt i: return i.Value;
            default: return 0;
        }
    }
}
