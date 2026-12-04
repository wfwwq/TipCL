// 1.18 之前的区块格式与存档格式探测（LegacyChunkCodec / WorldFormat）。
// 样本全部在代码里构造（几 KB），不读任何真实 .minecraft。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

[Collection(GlobalStateCollection.Name)]
public class LegacyFormatTests
{
    // ————— 样本构造 —————

    private static int Idx(int x, int y, int z) => ((y & 15) << 8) | ((z & 15) << 4) | (x & 15);

    private static void SetNibble(byte[] arr, int i, int v)
    {
        if ((i & 1) == 0) arr[i >> 1] = (byte)((arr[i >> 1] & 0xF0) | v);
        else arr[i >> 1] = (byte)((arr[i >> 1] & 0x0F) | (v << 4));
    }

    private static int Nibble(byte[] arr, int i) => (i & 1) == 0 ? arr[i >> 1] & 15 : arr[i >> 1] >> 4;

    /// <summary>1.12.2 区块：section 4（y 64..79）里放石头、红色羊毛（35:14）、模组方块 300（走 Add）。</summary>
    private static NbtCompound NumericChunk(bool populated = true, int? dataVersion = 1343)
    {
        byte[] blocks = new byte[4096];
        byte[] data = new byte[2048];
        byte[] add = new byte[2048];
        blocks[Idx(0, 64, 0)] = 1;
        blocks[Idx(1, 64, 0)] = 35;
        SetNibble(data, Idx(1, 64, 0), 14);
        blocks[Idx(2, 64, 0)] = 300 & 0xFF;
        SetNibble(add, Idx(2, 64, 0), 300 >> 8);

        NbtCompound sec = new NbtCompound();
        sec.Set("Y", new NbtByte(4));
        sec.Set("Blocks", new NbtByteArray(blocks));
        sec.Set("Data", new NbtByteArray(data));
        sec.Set("Add", new NbtByteArray(add));
        sec.Set("BlockLight", new NbtByteArray(new byte[2048]));
        sec.Set("SkyLight", new NbtByteArray(new byte[2048]));
        NbtList sections = new NbtList(NbtTagType.Compound);
        sections.Add(sec);

        NbtCompound chest = new NbtCompound();
        chest.Set("id", new NbtString("minecraft:chest"));
        chest.Set("x", new NbtInt(5));
        chest.Set("y", new NbtInt(64));
        chest.Set("z", new NbtInt(5));
        NbtList tes = new NbtList(NbtTagType.Compound);
        tes.Add(chest);

        NbtCompound level = new NbtCompound();
        level.Set("xPos", new NbtInt(0));
        level.Set("zPos", new NbtInt(0));
        level.Set("TerrainPopulated", new NbtByte((sbyte)(populated ? 1 : 0)));
        level.Set("LightPopulated", new NbtByte(1));
        level.Set("HeightMap", new NbtIntArray(new int[256]));
        level.Set("Sections", sections);
        level.Set("TileEntities", tes);
        level.Set("Entities", new NbtList(NbtTagType.Compound));

        NbtCompound root = new NbtCompound();
        if (dataVersion.HasValue) root.Set("DataVersion", new NbtInt(dataVersion.Value));
        root.Set("Level", level);
        return root;
    }

    /// <summary>1.13–1.17 区块：一个 17 项 palette（5 位）的 section 0，外加一个单项 section 1。</summary>
    private static NbtCompound FlattenedChunk(int dataVersion, long[] states, string status = "full", bool withHeightmaps = true)
    {
        NbtList palette = new NbtList(NbtTagType.Compound);
        palette.Add(new NbtCompound().Set("Name", new NbtString("minecraft:air")));
        for (int i = 1; i < 16; i++) palette.Add(new NbtCompound().Set("Name", new NbtString("minecraft:block_" + i)));
        NbtCompound wheat = new NbtCompound().Set("Name", new NbtString("minecraft:wheat"));
        wheat.Set("Properties", new NbtCompound().Set("age", new NbtString("7")));
        palette.Add(wheat);

        NbtCompound sec0 = new NbtCompound();
        sec0.Set("Y", new NbtByte(0));
        sec0.Set("Palette", palette);
        sec0.Set("BlockStates", new NbtLongArray(states));

        NbtCompound sec1 = new NbtCompound();
        sec1.Set("Y", new NbtByte(1));
        sec1.Set("Palette", new NbtList(NbtTagType.Compound).Add(new NbtCompound().Set("Name", new NbtString("minecraft:stone"))));
        sec1.Set("BlockStates", new NbtLongArray(new long[256]));

        NbtCompound light = new NbtCompound();
        light.Set("Y", new NbtByte(-1));
        light.Set("SkyLight", new NbtByteArray(new byte[2048]));

        NbtList sections = new NbtList(NbtTagType.Compound);
        sections.Add(light);
        sections.Add(sec0);
        sections.Add(sec1);

        NbtCompound level = new NbtCompound();
        level.Set("Status", new NbtString(status));
        level.Set("Sections", sections);
        level.Set("TileEntities", new NbtList(NbtTagType.Compound));
        if (withHeightmaps)
        {
            NbtCompound hm = new NbtCompound();
            int len = dataVersion < LegacyChunkCodec.NoSpanningDataVersion ? 36 : 37;
            hm.Set("MOTION_BLOCKING", new NbtLongArray(new long[len]));
            hm.Set("WORLD_SURFACE", new NbtLongArray(new long[len]));
            level.Set("Heightmaps", hm);
        }
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(dataVersion));
        root.Set("Level", level);
        return root;
    }

    private static string TempDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), "tm-legacy-" + tag + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }

    // ————— 1.2.1–1.12.2 数字 ID —————

    [Fact]
    public void 数字ID_解码出注册名与meta和Add高位()
    {
        BlockStateTable table = new BlockStateTable();
        DecodedChunk chunk = ChunkCodec.Decode(NumericChunk(), table);

        Assert.Equal(ChunkFormat.Numeric, chunk.Format);
        Assert.Equal("minecraft:full", chunk.Status);
        Assert.Equal("minecraft:stone", table.Get(chunk.GetBlock(0, 64, 0)));
        Assert.Equal("minecraft:wool[data=14]", table.Get(chunk.GetBlock(1, 64, 0)));
        Assert.Equal("legacy:id_300", table.Get(chunk.GetBlock(2, 64, 0)));
        Assert.Equal("minecraft:air", table.Get(chunk.GetBlock(3, 64, 0)));
        // 没有的 section 当空气
        Assert.Equal(table.Air, chunk.GetBlock(0, 10, 0));
        // 方块实体在 Level.TileEntities
        Assert.NotNull(chunk.GetBlockEntity(5, 64, 5));
        Assert.Single(WorldDiff.ExtractBlockEntities(chunk.Root));
    }

    [Fact]
    public void 数字ID_改方块后写回仍是Blocks_Data_Add()
    {
        BlockStateTable table = new BlockStateTable();
        DecodedChunk chunk = ChunkCodec.Decode(NumericChunk(), table);
        chunk.SetBlock(0, 64, 0, table.Intern("minecraft:planks[data=2]"));
        chunk.SetBlock(2, 64, 0, table.Intern("minecraft:air"));
        chunk.SetBlock(4, 20, 4, table.Intern("minecraft:gold_block")); // 新 section 1

        NbtCompound root = ChunkCodec.Encode(chunk, table);
        NbtList sections = root.GetCompound("Level")!.GetList("Sections")!;
        NbtCompound sec4 = null!;
        NbtCompound sec1 = null!;
        foreach (NbtTag t in sections)
        {
            NbtCompound c = (NbtCompound)t;
            if (((NbtByte)c.Get("Y")!).Value == 4) sec4 = c;
            if (((NbtByte)c.Get("Y")!).Value == 1) sec1 = c;
        }
        byte[] blocks = ((NbtByteArray)sec4.Get("Blocks")!).Value;
        byte[] data = ((NbtByteArray)sec4.Get("Data")!).Value;
        Assert.Equal(5, blocks[Idx(0, 64, 0)]);
        Assert.Equal(2, Nibble(data, Idx(0, 64, 0)));
        Assert.Equal(35, blocks[Idx(1, 64, 0)]);
        Assert.Equal(14, Nibble(data, Idx(1, 64, 0)));
        Assert.False(sec4.Has("Add")); // 唯一的高位方块被改成空气，Add 去掉
        Assert.NotNull(sec1);
        Assert.Equal(41, ((NbtByteArray)sec1.Get("Blocks")!).Value[Idx(4, 20, 4)]);
        Assert.Equal(2048, ((NbtByteArray)sec1.Get("BlockLight")!).Value.Length); // 新段补光照数组，旧版不越界

        DecodedChunk again = ChunkCodec.Decode(NbtIo.Read(NbtIo.Write(root)) as NbtCompound ?? throw new Exception(), table);
        Assert.Equal("minecraft:planks[data=2]", table.Get(again.GetBlock(0, 64, 0)));
        Assert.Equal("minecraft:gold_block", table.Get(again.GetBlock(4, 20, 4)));
    }

    [Fact]
    public void 数字ID_模组高位ID往返且不认识的新版方块拒绝写回()
    {
        LegacyChunkCodec.ParseNumericState("legacy:id_300[data=3]", out int id, out int meta);
        Assert.Equal(300, id);
        Assert.Equal(3, meta);
        LegacyChunkCodec.ParseNumericState("minecraft:white_shulker_box", out id, out meta);
        Assert.Equal(219, id);
        Assert.Equal("minecraft:black_glazed_terracotta", LegacyChunkCodec.NumericState(250, 0));
        Assert.Throws<InvalidDataException>(() => LegacyChunkCodec.ParseNumericState("minecraft:deepslate", out _, out _));
    }

    [Fact]
    public void 数字ID_未装饰完的区块不算full_1点8无DataVersion也认()
    {
        BlockStateTable table = new BlockStateTable();
        Assert.NotEqual("minecraft:full", ChunkCodec.Decode(NumericChunk(populated: false), table).Status);
        DecodedChunk old = ChunkCodec.Decode(NumericChunk(dataVersion: null), table);
        Assert.Equal(ChunkFormat.Numeric, old.Format);
        Assert.Equal("minecraft:stone", table.Get(old.GetBlock(0, 64, 0)));
    }

    [Fact]
    public void 数字ID_写后修补_重算HeightMap并置LightPopulated0()
    {
        BlockStateTable table = new BlockStateTable();
        DecodedChunk chunk = ChunkCodec.Decode(NumericChunk(), table);
        ChunkPostWrite.Prepare(chunk);
        NbtCompound level = chunk.Root.GetCompound("Level")!;
        Assert.Equal(0, ((NbtByte)level.Get("LightPopulated")!).Value);
        int[] hm = level.GetIntArray("HeightMap")!;
        Assert.Equal(256, hm.Length);
        Assert.Equal(65, hm[0]); // (0,0) 列顶是 y=64 的石头
        Assert.Equal(0, hm[3 + 0 * 16]); // 空列
        Assert.False(level.Has("isLightOn"));
    }

    // ————— 1.13–1.17 palette —————

    [Fact]
    public void 扁平化_1点16之前跨long打包_手工位布局()
    {
        // 5 位一格、跨 long：第 12 格占 bit 60..64，低 4 位在 long0 高位，最高位在 long1 bit0
        long[] states = new long[4096 * 5 / 64];
        states[1] = 1; // 第 12 格 = 0b10000 = 16（wheat）
        BlockStateTable table = new BlockStateTable();
        DecodedChunk chunk = ChunkCodec.Decode(FlattenedChunk(1976, states), table);

        Assert.Equal(ChunkFormat.Flattened, chunk.Format);
        Assert.Equal("minecraft:full", chunk.Status);
        Assert.Equal("minecraft:wheat[age=7]", table.Get(chunk.GetBlock(12, 0, 0)));
        Assert.Equal("minecraft:air", table.Get(chunk.GetBlock(13, 0, 0)));
        Assert.Equal("minecraft:stone", table.Get(chunk.GetBlock(7, 20, 7))); // 单项 section 也带 4 位 BlockStates
        Assert.False(chunk.Sections.ContainsKey(-1)); // 只有光照的段不当方块段
    }

    [Fact]
    public void 扁平化_1点16起不跨long打包_手工位布局()
    {
        // 5 位、每 long 12 格：第 12 格在 long1 的 bit0..4
        long[] states = new long[(4096 + 11) / 12];
        states[1] = 16;
        BlockStateTable table = new BlockStateTable();
        DecodedChunk chunk = ChunkCodec.Decode(FlattenedChunk(2586, states), table);
        Assert.Equal("minecraft:wheat[age=7]", table.Get(chunk.GetBlock(12, 0, 0)));
        Assert.Equal("minecraft:air", table.Get(chunk.GetBlock(11, 0, 0)));
    }

    [Theory]
    [InlineData(1631)] // 1.13.2，跨 long
    [InlineData(2230)] // 1.15.2，跨 long
    [InlineData(2586)] // 1.16.5，不跨 long
    [InlineData(2730)] // 1.17.1，不跨 long
    public void 扁平化_写回按版本选打包并能读回(int dv)
    {
        bool spanning = dv < LegacyChunkCodec.NoSpanningDataVersion;
        ushort[] seed = new ushort[4096];
        for (int i = 0; i < 4096; i++) seed[i] = (ushort)(i % 17);
        BlockStateTable table = new BlockStateTable();
        DecodedChunk chunk = ChunkCodec.Decode(FlattenedChunk(dv, LegacyChunkCodec.Pack(seed, 5, spanning)), table);
        // 下标 16 = (x=0, z=1, y=0)
        Assert.Equal("minecraft:wheat[age=7]", table.Get(chunk.GetBlock(0, 0, 1)));
        Assert.Equal("minecraft:block_15", table.Get(chunk.GetBlock(15, 0, 0)));

        int gold = table.Intern("minecraft:gold_block");
        chunk.SetBlock(3, 2, 1, gold);
        NbtCompound root = (NbtCompound)NbtIo.Read(NbtIo.Write(ChunkCodec.Encode(chunk, table)));
        NbtCompound sec0 = null!;
        foreach (NbtTag t in root.GetCompound("Level")!.GetList("Sections")!)
        {
            if (t is NbtCompound c && ((NbtByte)c.Get("Y")!).Value == 0) sec0 = c;
        }
        Assert.Equal(18, sec0.GetList("Palette")!.Count); // 17 + 金块 → 5 位仍够
        int expectLongs = spanning ? 4096 * 5 / 64 : (4096 + 11) / 12;
        Assert.Equal(expectLongs, sec0.GetLongArray("BlockStates")!.Length);

        DecodedChunk again = ChunkCodec.Decode(root, table);
        Assert.Equal(gold, again.GetBlock(3, 2, 1));
        Assert.Equal("minecraft:wheat[age=7]", table.Get(again.GetBlock(0, 0, 1)));
        Assert.Equal("minecraft:stone", table.Get(again.GetBlock(0, 31, 0)));
    }

    [Fact]
    public void 扁平化_位宽至少4位_最多按palette增长()
    {
        Assert.Equal(4, LegacyChunkCodec.FlattenedBits(1));
        Assert.Equal(4, LegacyChunkCodec.FlattenedBits(16));
        Assert.Equal(5, LegacyChunkCodec.FlattenedBits(17));
        Assert.Equal(9, LegacyChunkCodec.FlattenedBits(300));
    }

    [Fact]
    public void 扁平化_1点13的状态名也算完整区块_未生成完的不算()
    {
        BlockStateTable table = new BlockStateTable();
        long[] states = new long[4096 * 5 / 64];
        Assert.Equal("minecraft:full", ChunkCodec.Decode(FlattenedChunk(1631, states, "postprocessed"), table).Status);
        Assert.NotEqual("minecraft:full", ChunkCodec.Decode(FlattenedChunk(2586, new long[342], "minecraft:features"), table).Status);
    }

    [Fact]
    public void 扁平化_写后修补_isLightOn0并按版本重算已有高度图()
    {
        BlockStateTable table = new BlockStateTable();
        DecodedChunk spanning = ChunkCodec.Decode(FlattenedChunk(1976, new long[320]), table);
        ChunkPostWrite.Prepare(spanning);
        NbtCompound level = spanning.Root.GetCompound("Level")!;
        Assert.Equal(0, ((NbtByte)level.Get("isLightOn")!).Value);
        NbtCompound hm = level.GetCompound("Heightmaps")!;
        long[] ws = hm.GetLongArray("WORLD_SURFACE")!;
        Assert.Equal(36, ws.Length); // 9 位跨 long
        Assert.Equal(32L, ws[0] & 511); // 整段 section 1 是石头 → 列顶 y=31，值 32
        Assert.False(hm.Has("OCEAN_FLOOR")); // 原来没有的不造
        Assert.NotNull(level.GetList("Sections")); // 光照数组保留（1.14–1.17 靠 isLightOn=0 重算）

        DecodedChunk noSpan = ChunkCodec.Decode(FlattenedChunk(2586, new long[342]), table);
        ChunkPostWrite.Prepare(noSpan);
        Assert.Equal(37, noSpan.Root.GetCompound("Level")!.GetCompound("Heightmaps")!.GetLongArray("MOTION_BLOCKING")!.Length);
    }

    // ————— 区域文件 + 压缩 —————

    [Theory]
    [InlineData((byte)1)] // gzip
    [InlineData((byte)2)] // zlib
    [InlineData((byte)3)] // 无压缩
    [InlineData((byte)4)] // LZ4
    public void 旧区块经区域文件各压缩类型都能被HeadWorld读到(byte compression)
    {
        string world = TempDir("region");
        try
        {
            string regionDir = Path.Combine(world, "region");
            Directory.CreateDirectory(regionDir);
            using (RegionFile region = RegionFile.Open(Path.Combine(regionDir, "r.0.0.mca")))
            {
                region.SetChunk(0, 0, NbtIo.Write(NumericChunk()), compression);
                region.Save();
            }
            BlockStateTable table = new BlockStateTable();
            using HeadWorld head = new HeadWorld(world, table);
            Assert.Equal("minecraft:wool[data=14]", table.Get(head.GetBlock(Dimensions.Overworld, 1, 64, 0)));
            Assert.NotNull(head.GetBlockEntity(Dimensions.Overworld, 5, 64, 5));
        }
        finally
        {
            TryDelete(world);
        }
    }

    [Fact]
    public void 自定义压缩127给出明确的不支持提示()
    {
        string dir = TempDir("c127");
        try
        {
            byte[] file = new byte[3 * 4096];
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(0, 4), (2 << 8) | 1); // 区块 0：扇区 2，占 1 扇区
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8192, 4), 2);
            file[8196] = 127;
            string path = Path.Combine(dir, "r.0.0.mca");
            File.WriteAllBytes(path, file);
            using RegionFile region = RegionFile.Open(path);
            Assert.Equal("custom", WorldFormat.CompressionName(region.CompressionType(0, 0)));
            NotSupportedException ex = Assert.Throws<NotSupportedException>(() => region.ReadChunkRaw(0, 0));
            Assert.Contains("127", ex.Message);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    // ————— 存档格式探测 —————

    private static string MakeWorld(int? dataVersion, int storage = 19133, string? versionName = null, bool region = true, string ext = ".mca")
    {
        string world = TempDir("probe");
        NbtCompound data = new NbtCompound();
        if (dataVersion.HasValue) data.Set("DataVersion", new NbtInt(dataVersion.Value));
        data.Set("version", new NbtInt(storage));
        if (versionName != null) data.Set("Version", new NbtCompound().Set("Name", new NbtString(versionName)));
        NbtCompound root = new NbtCompound().Set("Data", data);
        File.WriteAllBytes(Path.Combine(world, "level.dat"), NbtIo.WriteGzip(root));
        if (region)
        {
            string dir = Path.Combine(world, "region");
            Directory.CreateDirectory(dir);
            if (ext == ".mca")
            {
                using RegionFile rf = RegionFile.Open(Path.Combine(dir, "r.0.0.mca"));
                rf.SetChunk(0, 0, NbtIo.Write(NumericChunk()), 2);
                rf.Save();
            }
            else
            {
                File.WriteAllBytes(Path.Combine(dir, "r.0.0" + ext), new byte[8192]);
            }
        }
        return world;
    }

    [Theory]
    [InlineData(1343, "1.12.2", WorldEra.AnvilNumeric, TimeMachineSupport.Blocks)]
    [InlineData(1976, "1.14.4", WorldEra.Flattened, TimeMachineSupport.Blocks)]
    [InlineData(2586, "1.16.5", WorldEra.Flattened, TimeMachineSupport.Blocks)]
    [InlineData(2730, "1.17.1", WorldEra.Flattened, TimeMachineSupport.Full)]
    [InlineData(3120, "1.19.2", WorldEra.Modern, TimeMachineSupport.Full)]
    [InlineData(3955, "1.21.1", WorldEra.Modern, TimeMachineSupport.Full)]
    [InlineData(5023, "26.3", WorldEra.Modern, TimeMachineSupport.Full)]
    public void 探测_按DataVersion分级(int dv, string name, WorldEra era, TimeMachineSupport support)
    {
        string world = MakeWorld(dv, versionName: name);
        try
        {
            WorldFormatInfo info = WorldFormat.Probe(world);
            Assert.Equal(era, info.Era);
            Assert.Equal(support, info.Support);
            Assert.Equal(name, info.VersionName);
            Assert.Equal(dv, info.DataVersion);
            Assert.Equal("zlib", info.Compression);
            Assert.False(string.IsNullOrWhiteSpace(info.Note));
        }
        finally
        {
            TryDelete(world);
        }
    }

    [Fact]
    public void 探测_1点8及更早无DataVersion按数字ID()
    {
        string world = MakeWorld(null);
        try
        {
            WorldFormatInfo info = WorldFormat.Probe(world);
            Assert.Equal(WorldEra.AnvilNumeric, info.Era);
            Assert.True(info.SelectiveBlocks);
            Assert.False(info.SelectiveEntities);
            Assert.Equal("1.2.1 – 1.8.9", info.VersionName);
        }
        finally
        {
            TryDelete(world);
        }
    }

    [Fact]
    public void 探测_McRegion与基岩版只给整档快照并说明原因()
    {
        string beta = MakeWorld(null, storage: 19132, ext: ".mcr");
        string bedrock = TempDir("bedrock");
        try
        {
            WorldFormatInfo b = WorldFormat.Probe(beta);
            Assert.Equal(WorldEra.McRegion, b.Era);
            Assert.Equal(TimeMachineSupport.Snapshot, b.Support);
            Assert.Contains("McRegion", b.Note);

            Directory.CreateDirectory(Path.Combine(bedrock, "db"));
            File.WriteAllText(Path.Combine(bedrock, "levelname.txt"), "x");
            WorldFormatInfo br = WorldFormat.Probe(bedrock);
            Assert.Equal(WorldEra.Bedrock, br.Era);
            Assert.False(br.SelectiveBlocks);
        }
        finally
        {
            TryDelete(beta);
            TryDelete(bedrock);
        }
    }

    [Fact]
    public void 探测_坏level点dat不抛异常()
    {
        string world = TempDir("bad");
        try
        {
            File.WriteAllBytes(Path.Combine(world, "level.dat"), new byte[] { 0x1F, 0x8B, 1, 2, 3 });
            WorldFormatInfo info = WorldFormat.Probe(world);
            Assert.Equal(TimeMachineSupport.Snapshot, info.Support);
            Assert.False(string.IsNullOrWhiteSpace(info.Note));
        }
        finally
        {
            TryDelete(world);
        }
    }
}
