// 时光机二进制层回归：NBT 编解码 / .mca 区域文件 / 区块 NBT ⇄ 方块状态。
// 真实 level.dat 只在机器上存在时读（E:\.minecraft\probe\saves\tmtest\level.dat），
// 不存在就自动略过，用例不依赖游戏安装。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public sealed class NbtAnvilTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tipcl-tm-" + Guid.NewGuid().ToString("N"));

    public NbtAnvilTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ————— NBT —————

    [Fact]
    public void Nbt_RoundTrip_AllTagTypes_ByteStable()
    {
        NbtCompound root = BuildAllTypes();

        byte[] first = NbtIo.Write(root);
        byte[] second = NbtIo.Write(root);
        Assert.Equal(first, second);

        NbtCompound back = Assert.IsType<NbtCompound>(NbtIo.Read(first));
        Assert.Equal(first, NbtIo.Write(back));

        Assert.Equal((sbyte)-7, ((NbtByte)back.Get("byte")!).Value);
        Assert.Equal((short)12345, ((NbtShort)back.Get("short")!).Value);
        Assert.Equal(-123456, ((NbtInt)back.Get("int")!).Value);
        Assert.Equal(1234567890123L, ((NbtLong)back.Get("long")!).Value);
        Assert.Equal(3.5f, ((NbtFloat)back.Get("float")!).Value);
        Assert.Equal(-2.25, ((NbtDouble)back.Get("double")!).Value);
        Assert.Equal(new byte[] { 0, 1, 2, 255 }, ((NbtByteArray)back.Get("bytes")!).Value);
        Assert.Equal("中文😀\0end", ((NbtString)back.Get("string")!).Value);

        NbtList empty = Assert.IsType<NbtList>(back.Get("emptyList"));
        Assert.Equal(0, empty.Count);
        Assert.Equal(NbtTagType.Int, empty.ElementType);

        NbtList list = Assert.IsType<NbtList>(back.Get("list"));
        Assert.Equal(NbtTagType.String, list.ElementType);
        Assert.Equal(new[] { "a", "b" }, new[] { ((NbtString)list[0]).Value, ((NbtString)list[1]).Value });

        NbtCompound nested = Assert.IsType<NbtCompound>(back.Get("nested"));
        Assert.Equal(42, nested.GetInt("x"));
        Assert.Equal("深", nested.GetCompound("deep")!.GetString("s"));

        Assert.Equal(new[] { 1, -2, 3 }, ((NbtIntArray)back.Get("ints")!).Value);
        Assert.Equal(new[] { long.MinValue, 0L, long.MaxValue }, ((NbtLongArray)back.Get("longs")!).Value);
        Assert.True(float.IsNaN(((NbtFloat)back.Get("nan")!).Value));
        Assert.Equal(0, ((NbtCompound)back.Get("emptyCompound")!).Count);
    }

    [Fact]
    public void Nbt_RootMustBeCompound_AndTrailingBytesAreIgnored()
    {
        Assert.Throws<InvalidDataException>(() => NbtIo.Read(new byte[] { 3, 0, 0, 0, 0, 0, 1 }));
        Assert.Throws<ArgumentException>(() => NbtIo.Write(new NbtInt(1)));

        NbtCompound root = new NbtCompound();
        root.Set("a", new NbtInt(1));
        byte[] bytes = NbtIo.Write(root);
        byte[] padded = new byte[bytes.Length + 4];
        Buffer.BlockCopy(bytes, 0, padded, 0, bytes.Length);
        padded[^1] = 0xFF;
        Assert.Equal(1, ((NbtCompound)NbtIo.Read(padded)).GetInt("a"));
    }

    [Fact]
    public void Nbt_Gzip_Zlib_AndRealLevelDat_RoundTrip()
    {
        NbtCompound root = BuildAllTypes();
        Assert.Equal(NbtIo.Write(root), NbtIo.Write(NbtIo.ReadGzip(NbtIo.WriteGzip(root))));
        Assert.Equal(NbtIo.Write(root), NbtIo.Write(NbtIo.ReadZlib(NbtIo.WriteZlib(root))));

        const string level = @"E:\.minecraft\probe\saves\tmtest\level.dat";
        if (!File.Exists(level)) return;

        byte[] raw = Gunzip(File.ReadAllBytes(level));
        NbtCompound parsed = Assert.IsType<NbtCompound>(NbtIo.Read(raw));
        Assert.Equal(raw, NbtIo.Write(parsed));
        Assert.Equal(raw, NbtIo.Write(NbtIo.ReadGzip(File.ReadAllBytes(level))));
    }

    // ————— RegionFile —————

    [Fact]
    public void RegionFile_WriteReadReopen_AndCompaction()
    {
        string path = Path.Combine(_dir, "r.0.0.mca");
        byte[] a = Patterned(5000, 1);
        byte[] b = Patterned(100, 2);
        byte[] c = Patterned(9000, 3);
        byte[] d = Patterned(12000, 4);

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.False(rf.HasChunk(0, 0));
            Assert.Null(rf.ReadChunkRaw(0, 0));

            rf.SetChunk(0, 0, a);
            rf.SetChunk(1, 2, b, 1);
            rf.SetChunk(3, 4, c, 3);

            Assert.True(rf.HasChunk(0, 0));
            Assert.Equal(a, rf.ReadChunkRaw(0, 0));
            Assert.Equal((byte)2, rf.CompressionType(0, 0));

            rf.Save();
            Assert.Equal(a, rf.ReadChunkRaw(0, 0));
        }

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.Equal(a, rf.ReadChunkRaw(0, 0));
            Assert.Equal(b, rf.ReadChunkRaw(1, 2));
            Assert.Equal(c, rf.ReadChunkRaw(3, 4));
            Assert.Null(rf.ReadChunkRaw(5, 5));
            Assert.Equal((byte)1, rf.CompressionType(1, 2));
            Assert.Equal((byte)3, rf.CompressionType(3, 4));
            Assert.False(rf.HasLz4);

            rf.SetChunk(4, 4, d);
            rf.Save();
            Assert.Equal(a, rf.ReadChunkRaw(0, 0));
            Assert.Equal(d, rf.ReadChunkRaw(4, 4));
        }

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.Equal(a, rf.ReadChunkRaw(0, 0));
            Assert.Equal(b, rf.ReadChunkRaw(1, 2));
            Assert.Equal(c, rf.ReadChunkRaw(3, 4));
            Assert.Equal(d, rf.ReadChunkRaw(4, 4));
        }
    }

    [Theory]
    [InlineData(4091, 1)]
    [InlineData(4092, 2)]
    [InlineData(8187, 2)]
    [InlineData(8188, 3)]
    public void RegionFile_SectorCount_AtSectorBoundaries(int payloadLength, int expectedSectors)
    {
        string path = Path.Combine(_dir, "r.1.0.mca");
        byte[] data = Patterned(payloadLength, payloadLength);

        using (RegionFile rf = RegionFile.Open(path))
        {
            rf.SetChunk(0, 0, data, 3);
            rf.Save();
            Assert.Equal(data, rf.ReadChunkRaw(0, 0));
        }

        long sectors = new FileInfo(path).Length / RegionFile.SectorSize;
        Assert.Equal(2 + expectedSectors, sectors);
        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.Equal(data, rf.ReadChunkRaw(0, 0));
        }
    }

    [Fact]
    public void RegionFile_ExternalChunk_WriteRead()
    {
        string path = Path.Combine(_dir, "r.0.0.mca");
        byte[] ext = Patterned(3000, 9);

        using (RegionFile rf = RegionFile.Open(path))
        {
            rf.SetChunk(2, 3, ext, 0x82);
            rf.Save();
            Assert.Equal(ext, rf.ReadChunkRaw(2, 3));
            Assert.Equal((byte)0x82, rf.CompressionType(2, 3));
        }

        string mcc = Path.Combine(_dir, "c.2.3.mcc");
        Assert.True(File.Exists(mcc));

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.Equal((byte)0x82, rf.CompressionType(2, 3));
            Assert.Equal(ext, rf.ReadChunkRaw(2, 3));
            Assert.False(rf.HasLz4);
        }
    }

    [Fact]
    public void RegionFile_Lz4_IsReportedButNotDecoded()
    {
        string path = Path.Combine(_dir, "r.0.0.mca");
        using (RegionFile rf = RegionFile.Open(path))
        {
            rf.SetChunk(0, 0, Patterned(400, 5), 3);
            rf.Save();
        }

        byte[] bytes = File.ReadAllBytes(path);
        int loc = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(0, 4));
        int offset = (loc >> 8) & 0xFFFFFF;
        bytes[(long)offset * RegionFile.SectorSize + 4] = 4;
        File.WriteAllBytes(path, bytes);

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.True(rf.HasLz4);
            NotSupportedException ex = Assert.Throws<NotSupportedException>(() => rf.ReadChunkRaw(0, 0));
            Assert.Equal("LZ4", ex.Message);
        }
    }

    // ————— ChunkCodec —————

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 4)]
    [InlineData(3, 4)]
    [InlineData(16, 4)]
    [InlineData(17, 5)]
    [InlineData(32, 5)]
    [InlineData(33, 6)]
    [InlineData(256, 8)]
    [InlineData(257, 9)]
    [InlineData(4096, 12)]
    public void ChunkCodec_BitWidth_Boundaries(int paletteCount, int expected)
    {
        Assert.Equal(expected, ChunkCodec.BitsFor(paletteCount));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(32)]
    [InlineData(256)]
    [InlineData(3000)]
    [InlineData(4096)]
    public void ChunkCodec_Decode_MatchesIndependentPacking(int paletteCount)
    {
        BlockStateTable table = new BlockStateTable();
        NbtCompound root = BuildChunk(table, paletteCount, paletteCount * 7 + 1,
            out int[] expectedIds, out ushort[] indices);

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.True(chunk.Sections.TryGetValue(0, out SectionData? sec));
        Assert.Equal(expectedIds, sec!.PaletteIds);
        Assert.Equal(indices, sec.Blocks);

        for (int i = 0; i < 4096; i += 97)
        {
            int x = i & 15;
            int z = (i >> 4) & 15;
            int y = (i >> 8) & 15;
            Assert.Equal(expectedIds[indices[i]], chunk.GetBlock(x, y, z));
        }

        if (paletteCount == 1)
        {
            Assert.Empty(ChunkCodec.PackStates(expectedIds, indices));
        }
        else
        {
            byte[] packed = ChunkCodec.PackStates(expectedIds, indices);
            long[] reference = IndependentPack(indices, paletteCount);
            Assert.Equal(reference.Length * 8, packed.Length);
            for (int i = 0; i < reference.Length; i++)
            {
                Assert.Equal(reference[i], BinaryPrimitives.ReadInt64BigEndian(packed.AsSpan(i * 8, 8)));
            }
        }
    }

    [Fact]
    public void ChunkCodec_EncodeDecode_RandomBlocks_AndPreservesOtherKeys()
    {
        BlockStateTable table = new BlockStateTable();
        NbtCompound root = BuildChunk(table, 24, 12345, out int[] ids, out _);
        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(3953, chunk.DataVersion);
        Assert.Equal("minecraft:full", chunk.Status);

        int[] extra = new int[4];
        for (int i = 0; i < extra.Length; i++) extra[i] = table.Intern("test:extra_" + i);

        Random rnd = new Random(777);
        for (int y = 0; y < 16; y++)
        {
            for (int z = 0; z < 16; z++)
            {
                for (int x = 0; x < 16; x++)
                {
                    int id = rnd.Next(2) == 0 ? ids[rnd.Next(ids.Length)] : extra[rnd.Next(extra.Length)];
                    chunk.SetBlock(x, y, z, id);
                }
            }
        }

        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtCompound sec = FindSection(encoded, 0);
        NbtCompound states = Assert.IsType<NbtCompound>(sec.Get("block_states"));
        Assert.IsType<NbtLongArray>(states.Get("data"));
        Assert.True(sec.Has("biomes"));
        Assert.True(sec.Has("BlockLight"));
        Assert.True(sec.Has("SkyLight"));
        NbtCompound biomes = Assert.IsType<NbtCompound>(sec.Get("biomes"));
        Assert.Equal(NbtTagType.String, Assert.IsType<NbtList>(biomes.Get("palette")).ElementType);
        Assert.Equal(new byte[2048], ((NbtByteArray)sec.Get("BlockLight")!).Value);

        DecodedChunk back = ChunkCodec.Decode(encoded, table);
        int bad = 0;
        for (int y = 0; y < 16; y++)
        {
            for (int z = 0; z < 16; z++)
            {
                for (int x = 0; x < 16; x++)
                {
                    if (chunk.GetBlock(x, y, z) != back.GetBlock(x, y, z)) bad++;
                }
            }
        }
        Assert.Equal(0, bad);
        Assert.True(encoded.GetList("sections")!.Count >= 1);
    }

    [Fact]
    public void ChunkCodec_SetBlock_CreatesMissingSection()
    {
        BlockStateTable table = new BlockStateTable();
        NbtCompound root = BuildChunk(table, 3, 42, out _, out _);
        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        int air = table.Air;
        int stone = table.Intern("minecraft:stone");

        Assert.Equal(air, chunk.GetBlock(0, 100, 0));
        chunk.SetBlock(3, 100, 5, stone);
        Assert.True(chunk.Sections.ContainsKey(6));
        Assert.Equal(stone, chunk.GetBlock(3, 100, 5));
        Assert.Equal(air, chunk.GetBlock(3, 99, 5));

        chunk.SetBlock(1, -60, 2, stone);
        Assert.True(chunk.Sections.ContainsKey(-4));
        Assert.Equal(stone, chunk.GetBlock(1, -60, 2));

        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        DecodedChunk back = ChunkCodec.Decode(encoded, table);
        Assert.Equal(stone, back.GetBlock(3, 100, 5));
        Assert.Equal(air, back.GetBlock(4, 100, 5));
        Assert.Equal(air, back.GetBlock(3, 100, 6));
        Assert.Equal(stone, back.GetBlock(1, -60, 2));
        Assert.Equal(air, back.GetBlock(1, -59, 2));
        Assert.Equal(chunk.GetBlock(1, 1, 1), back.GetBlock(1, 1, 1));
        Assert.Equal((sbyte)6, ((NbtByte)FindSection(encoded, 6).Get("Y")!).Value);
        Assert.Equal((sbyte)-4, ((NbtByte)FindSection(encoded, -4).Get("Y")!).Value);
    }

    [Fact]
    public void ChunkCodec_Encode_SinglePalette_RemovesData()
    {
        BlockStateTable table = new BlockStateTable();
        NbtCompound root = BuildChunk(table, 1, 1, out int[] ids, out _);
        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(ids, chunk.Sections[0].PaletteIds);

        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtCompound states = Assert.IsType<NbtCompound>(FindSection(encoded, 0).Get("block_states"));
        Assert.False(states.Has("data"));
        Assert.Equal(1, states.GetList("palette")!.Count);
    }

    [Fact]
    public void ChunkCodec_BlockEntities_RoundTrip()
    {
        BlockStateTable table = new BlockStateTable();
        NbtCompound root = BuildChunk(table, 1, 1, out _, out _);

        NbtCompound be = new NbtCompound();
        be.Set("id", new NbtString("minecraft:chest"));
        be.Set("x", new NbtInt(13));
        be.Set("y", new NbtInt(-60));
        be.Set("z", new NbtInt(-7));
        NbtList bes = new NbtList(NbtTagType.Compound);
        bes.Add(be);
        root.Set("block_entities", bes);

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        byte[]? bytes = chunk.GetBlockEntity(13, -60, -7);
        Assert.NotNull(bytes);
        NbtCompound read = Assert.IsType<NbtCompound>(NbtIo.Read(bytes!));
        Assert.Equal("minecraft:chest", read.GetString("id"));
        Assert.Null(chunk.GetBlockEntity(0, 0, 0));
        Assert.NotEqual(DecodedChunk.BlockEntityKey(13, -60, -7), DecodedChunk.BlockEntityKey(14, -60, -7));
    }

    // ————— 造数据 —————

    private static NbtCompound BuildAllTypes()
    {
        NbtCompound root = new NbtCompound();
        root.Set("byte", new NbtByte(-7));
        root.Set("short", new NbtShort(12345));
        root.Set("int", new NbtInt(-123456));
        root.Set("long", new NbtLong(1234567890123L));
        root.Set("float", new NbtFloat(3.5f));
        root.Set("double", new NbtDouble(-2.25));
        root.Set("bytes", new NbtByteArray(new byte[] { 0, 1, 2, 255 }));
        root.Set("string", new NbtString("中文😀\0end"));

        root.Set("emptyList", new NbtList(NbtTagType.Int));

        NbtList list = new NbtList(NbtTagType.String);
        list.Add(new NbtString("a"));
        list.Add(new NbtString("b"));
        root.Set("list", list);

        NbtCompound nested = new NbtCompound();
        nested.Set("x", new NbtInt(42));
        NbtCompound deep = new NbtCompound();
        deep.Set("s", new NbtString("深"));
        nested.Set("deep", deep);
        root.Set("nested", nested);

        root.Set("ints", new NbtIntArray(new[] { 1, -2, 3 }));
        root.Set("longs", new NbtLongArray(new[] { long.MinValue, 0L, long.MaxValue }));
        root.Set("nan", new NbtFloat(float.NaN));
        root.Set("emptyCompound", new NbtCompound());
        return root;
    }

    private static NbtCompound BuildChunk(BlockStateTable table, int paletteCount, int seed,
        out int[] ids, out ushort[] indices)
    {
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(3953));
        root.Set("Status", new NbtString("minecraft:full"));
        root.Set("xPos", new NbtInt(0));
        root.Set("zPos", new NbtInt(0));

        NbtList sections = new NbtList(NbtTagType.Compound);
        NbtCompound sec = new NbtCompound();
        sec.Set("Y", new NbtByte(0));

        NbtCompound biomes = new NbtCompound();
        NbtList biomePalette = new NbtList(NbtTagType.String);
        biomePalette.Add(new NbtString("minecraft:plains"));
        biomes.Set("palette", biomePalette);
        sec.Set("biomes", biomes);
        sec.Set("BlockLight", new NbtByteArray(new byte[2048]));
        sec.Set("SkyLight", new NbtByteArray(new byte[2048]));

        ids = new int[paletteCount];
        NbtList palette = new NbtList(NbtTagType.Compound);
        for (int i = 0; i < paletteCount; i++)
        {
            string name = "test:block_" + i;
            NbtCompound entry = new NbtCompound();
            entry.Set("Name", new NbtString(name));
            if (i % 2 == 0)
            {
                ids[i] = table.Intern(name);
            }
            else
            {
                NbtCompound props = new NbtCompound();
                // 故意乱序写入：解码要按名字排序后才能和 Canonical 对上。
                props.Set("level", new NbtString((i % 5).ToString(System.Globalization.CultureInfo.InvariantCulture)));
                props.Set("facing", new NbtString("south"));
                entry.Set("Properties", props);
                ids[i] = table.Intern(BlockStateTable.Canonical(name, new[]
                {
                    new KeyValuePair<string, string>("facing", "south"),
                    new KeyValuePair<string, string>("level",
                        (i % 5).ToString(System.Globalization.CultureInfo.InvariantCulture)),
                }));
            }
            palette.Add(entry);
        }

        indices = new ushort[4096];
        Random rnd = new Random(seed);
        for (int i = 0; i < indices.Length; i++) indices[i] = (ushort)rnd.Next(paletteCount);

        NbtCompound states = new NbtCompound();
        states.Set("palette", palette);
        if (paletteCount > 1)
        {
            states.Set("data", new NbtLongArray(IndependentPack(indices, paletteCount)));
        }
        sec.Set("block_states", states);
        sections.Add(sec);
        root.Set("sections", sections);
        return root;
    }

    /// <summary>测试侧的独立打包实现：不从 ChunkCodec 抄，用来验位宽/不跨 long。</summary>
    private static long[] IndependentPack(ushort[] blocks, int paletteCount)
    {
        if (paletteCount <= 1) return Array.Empty<long>();
        int bits = 4;
        while ((1 << bits) < paletteCount) bits++;
        int per = 64 / bits;
        long[] data = new long[(blocks.Length + per - 1) / per];
        for (int i = 0; i < blocks.Length; i++)
        {
            data[i / per] |= (long)((ulong)blocks[i] << ((i % per) * bits));
        }
        return data;
    }

    private static NbtCompound FindSection(NbtCompound root, int y)
    {
        NbtList sections = Assert.IsType<NbtList>(root.Get("sections"));
        foreach (NbtTag t in sections.Items)
        {
            if (t is not NbtCompound sec) continue;
            int sy = sec.Get("Y") switch
            {
                NbtByte b => b.Value,
                NbtInt i => i.Value,
                _ => 0,
            };
            if (sy == y) return sec;
        }
        throw new InvalidOperationException("找不到 section Y=" + y);
    }

    private static byte[] Patterned(int length, int seed)
    {
        byte[] b = new byte[length];
        new Random(seed).NextBytes(b);
        return b;
    }

    private static byte[] Gunzip(byte[] gz)
    {
        using MemoryStream input = new MemoryStream(gz, false);
        using GZipStream stream = new GZipStream(input, CompressionMode.Decompress);
        using MemoryStream output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }
}
