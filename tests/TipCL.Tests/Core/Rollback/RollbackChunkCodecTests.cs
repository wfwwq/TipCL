// 时光机 Wave 1 · 区块 palette/data 编解码测试（设计稿 §5.2、§16.1「palette 编解码」）。
// 文件末尾的 RollbackTestChunks 是合成区块的小工具，RegionFile 测试也用它。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.Rollback;

public class RollbackChunkCodecTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(33)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(4096)]
    public void PaletteSizes_EncodeDecodeRoundTrip(int distinct)
    {
        int[] ids = RollbackTestChunks.RandomSection(distinct, seed: distinct);
        NbtCompound blockStates = new NbtCompound();
        ChunkCodec.EncodeInto(blockStates, ids);

        NbtList palette = blockStates.Get<NbtList>("palette")!;
        Assert.Equal(distinct, palette.Count);
        if (distinct == 1)
        {
            Assert.False(blockStates.ContainsKey("data"));
        }
        else
        {
            int bits = Math.Max(4, (int)Math.Ceiling(Math.Log2(distinct)));
            Assert.Equal(bits, ChunkCodec.BitsFor(distinct));
            int perLong = 64 / bits;
            Assert.Equal((4096 + perLong - 1) / perLong, blockStates.Get<NbtLongArray>("data")!.Value.Length);
        }
        Assert.Equal(ids, ChunkCodec.DecodeBlockStates(blockStates));

        NbtCompound reread = NbtReader.ReadCompound(NbtWriter.Write(blockStates));
        Assert.Equal(ids, ChunkCodec.DecodeBlockStates(reread));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 4)]
    [InlineData(16, 4)]
    [InlineData(17, 5)]
    [InlineData(32, 5)]
    [InlineData(33, 6)]
    [InlineData(256, 8)]
    [InlineData(257, 9)]
    [InlineData(4096, 12)]
    public void BitsFor_MatchesMinecraftRule(int paletteCount, int bits)
    {
        Assert.Equal(bits, ChunkCodec.BitsFor(paletteCount));
    }

    [Fact]
    public void Values_DoNotSpanLongs_HighBitsStayZero()
    {
        int[] ids = RollbackTestChunks.RandomSection(17, seed: 7);
        NbtCompound blockStates = new NbtCompound();
        ChunkCodec.EncodeInto(blockStates, ids);
        long[] data = blockStates.Get<NbtLongArray>("data")!.Value;
        Assert.Equal(342, data.Length);
        foreach (long word in data)
        {
            Assert.Equal(0UL, (ulong)word >> 60);
        }
        int lastCount = 4096 - 341 * 12;
        Assert.Equal(0UL, (ulong)data[341] >> (lastCount * 5));
    }

    [Fact]
    public void Decode_HandcraftedData_UsesLowBitsFirst()
    {
        NbtCompound blockStates = new NbtCompound();
        NbtList palette = new NbtList(NbtType.Compound);
        palette.Add(BlockState.ToNbt("minecraft:air"));
        palette.Add(BlockState.ToNbt("minecraft:stone"));
        blockStates["palette"] = palette;
        long[] data = new long[256];
        data[0] = 0x1L | (0x1L << 60);
        data[255] = 0x1L << 60;
        blockStates["data"] = new NbtLongArray(data);

        int[] cells = ChunkCodec.DecodeBlockStates(blockStates);
        int stone = BlockStateTable.GetId("minecraft:stone");
        Assert.Equal(stone, cells[0]);
        Assert.Equal(stone, cells[15]);
        Assert.Equal(stone, cells[4095]);
        Assert.Equal(3, cells.Count(c => c == stone));
        Assert.Equal(BlockStateTable.AirId, cells[1]);
    }

    [Fact]
    public void Index_FollowsYZXOrder_ForNegativeCoordinates()
    {
        Assert.Equal(2 * 256 + 3 * 16 + 1, ChunkCodec.Index(1, 2, 3));
        Assert.Equal(15 * 256 + 15 * 16 + 15, ChunkCodec.Index(-1, -1, -1));
        Assert.Equal(ChunkCodec.Index(5, 70, 9), ChunkCodec.Index(-11, -58, 25));
    }

    [Fact]
    public void WriteSection_ChangesOnlyBlockStates()
    {
        NbtCompound chunk = RollbackTestChunks.MakeChunk(0, 0, seed: 1);
        NbtCompound before = (NbtCompound)chunk.Clone();
        int[] cells = ChunkCodec.ReadSection(chunk, 4)!;
        int glass = BlockStateTable.GetId("minecraft:glass");
        cells[ChunkCodec.Index(3, 4, 5)] = glass;
        ChunkCodec.WriteSection(chunk, 4, cells);

        Assert.Equal(glass, ChunkCodec.ReadSection(chunk, 4)![ChunkCodec.Index(3, 4, 5)]);
        Assert.True(NbtTag.DeepEquals(before.Get<NbtCompound>("Heightmaps"), chunk.Get<NbtCompound>("Heightmaps")));
        Assert.True(NbtTag.DeepEquals(before.Get<NbtList>("block_entities"), chunk.Get<NbtList>("block_entities")));
        NbtCompound oldSection = ChunkCodec.FindSection(before, 4)!;
        NbtCompound newSection = ChunkCodec.FindSection(chunk, 4)!;
        Assert.True(NbtTag.DeepEquals(oldSection.Get<NbtCompound>("biomes"), newSection.Get<NbtCompound>("biomes")));
        Assert.True(NbtTag.DeepEquals(oldSection["BlockLight"], newSection["BlockLight"]));
        Assert.Equal(oldSection.Names.ToArray(), newSection.Names.ToArray());
        foreach (int y in ChunkCodec.SectionYs(before).Where(y => y != 4))
        {
            Assert.True(NbtTag.DeepEquals(ChunkCodec.FindSection(before, y), ChunkCodec.FindSection(chunk, y)));
        }
    }

    [Fact]
    public void WriteSection_UnchangedCells_ReusesOriginalPaletteEntries()
    {
        NbtCompound blockStates = new NbtCompound();
        NbtList palette = new NbtList(NbtType.Compound);
        NbtCompound stairs = new NbtCompound();
        stairs["Name"] = new NbtString("minecraft:oak_stairs");
        NbtCompound props = new NbtCompound();
        props["waterlogged"] = new NbtString("false");
        props["facing"] = new NbtString("north");
        stairs["Properties"] = props;
        palette.Add(BlockState.ToNbt("minecraft:air"));
        palette.Add(stairs);
        blockStates["palette"] = palette;
        long[] data = new long[256];
        data[0] = 1;
        blockStates["data"] = new NbtLongArray(data);

        int[] cells = ChunkCodec.DecodeBlockStates(blockStates);
        cells[1] = BlockStateTable.GetId("minecraft:gold_block");
        ChunkCodec.EncodeInto(blockStates, cells);

        NbtList rebuilt = blockStates.Get<NbtList>("palette")!;
        Assert.Equal(3, rebuilt.Count);
        NbtCompound kept = (NbtCompound)rebuilt[0];
        Assert.Equal("minecraft:oak_stairs", kept.GetString("Name"));
        Assert.Equal(new[] { "waterlogged", "facing" }, kept.Get<NbtCompound>("Properties")!.Names.ToArray());
        Assert.Equal(cells, ChunkCodec.DecodeBlockStates(blockStates));
    }

    [Fact]
    public void WriteSection_SingleValue_DropsData()
    {
        NbtCompound blockStates = new NbtCompound();
        ChunkCodec.EncodeInto(blockStates, RollbackTestChunks.RandomSection(40, seed: 3));
        Assert.True(blockStates.ContainsKey("data"));
        ChunkCodec.EncodeInto(blockStates, new int[4096]);
        Assert.False(blockStates.ContainsKey("data"));
        Assert.Single(blockStates.Get<NbtList>("palette")!);
        Assert.All(ChunkCodec.DecodeBlockStates(blockStates), c => Assert.Equal(BlockStateTable.AirId, c));
    }

    [Fact]
    public void WriteSection_CreatesMissingSectionInYOrder()
    {
        NbtCompound chunk = RollbackTestChunks.MakeChunk(0, 0, seed: 2, minY: 0, maxY: 3);
        ChunkCodec.FindSection(chunk, 1)!.Remove("block_states");
        chunk.Get<NbtList>("sections")!.RemoveAt(2);
        Assert.Null(ChunkCodec.ReadSection(chunk, 1));
        Assert.Null(ChunkCodec.ReadSection(chunk, 2));
        Assert.Equal(new[] { 0, 3 }, ChunkCodec.SectionYs(chunk).ToArray());

        int[] cells = RollbackTestChunks.RandomSection(3, seed: 9);
        ChunkCodec.WriteSection(chunk, 2, cells);
        ChunkCodec.WriteSection(chunk, 1, cells);
        Assert.Equal(cells, ChunkCodec.ReadSection(chunk, 2));
        Assert.Equal(cells, ChunkCodec.ReadSection(chunk, 1));
        long[] order = chunk.Get<NbtList>("sections")!.Select(s => ((NbtCompound)s).GetInteger("Y")).ToArray();
        Assert.Equal(new long[] { 0, 1, 2, 3 }, order);
        Assert.Equal(NbtType.Byte, ChunkCodec.FindSection(chunk, 2)!["Y"]!.Type);
    }

    [Fact]
    public void ReadBlockEntities_ReturnsWorldCoordinates()
    {
        NbtCompound chunk = RollbackTestChunks.MakeChunk(3, -2, seed: 4);
        List<ChunkBlockEntity> list = ChunkCodec.ReadBlockEntities(chunk);
        ChunkBlockEntity chest = Assert.Single(list);
        Assert.Equal((3 * 16 + 1, 64, -2 * 16 + 2), (chest.X, chest.Y, chest.Z));
        Assert.Equal("minecraft:chest", chest.Nbt.GetString("id"));

        chunk.Get<NbtList>("block_entities")!.Add(new NbtCompound());
        Assert.Throws<InvalidDataException>(() => ChunkCodec.ReadBlockEntities(chunk));
        Assert.Empty(ChunkCodec.ReadBlockEntities(new NbtCompound()));
    }

    [Fact]
    public void CorruptBlockStates_ThrowInvalidData()
    {
        NbtCompound blockStates = new NbtCompound();
        ChunkCodec.EncodeInto(blockStates, RollbackTestChunks.RandomSection(5, seed: 5));
        long[] data = blockStates.Get<NbtLongArray>("data")!.Value;

        blockStates["data"] = new NbtLongArray(data.Take(data.Length - 1).ToArray());
        Assert.Contains("长度", Assert.Throws<InvalidDataException>(() => ChunkCodec.DecodeBlockStates(blockStates)).Message);

        long[] bad = (long[])data.Clone();
        bad[0] = 0xF;
        blockStates["data"] = new NbtLongArray(bad);
        Assert.Throws<InvalidDataException>(() => ChunkCodec.DecodeBlockStates(blockStates));

        blockStates.Remove("data");
        Assert.Throws<InvalidDataException>(() => ChunkCodec.DecodeBlockStates(blockStates));
        Assert.Throws<InvalidDataException>(() => ChunkCodec.DecodeBlockStates(new NbtCompound()));
    }

    [Fact]
    public void ChunkMetadata_StatusAndDataVersion()
    {
        NbtCompound chunk = RollbackTestChunks.MakeChunk(0, 0, seed: 6);
        Assert.True(ChunkCodec.IsFull(chunk));
        Assert.Equal(3465, ChunkCodec.DataVersion(chunk));
        chunk["Status"] = new NbtString("full");
        Assert.True(ChunkCodec.IsFull(chunk));
        chunk["Status"] = new NbtString("minecraft:features");
        Assert.False(ChunkCodec.IsFull(chunk));
    }

    [Fact]
    public void DecodeWholeChunk_1000Times_Under2Seconds()
    {
        byte[] bytes = NbtWriter.Write(RollbackTestChunks.MakeChunk(0, 0, seed: 8));
        long checksum = 0;
        Stopwatch sw = Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++)
        {
            NbtCompound chunk = NbtReader.ReadCompound(bytes);
            foreach (int y in ChunkCodec.SectionYs(chunk))
            {
                checksum += ChunkCodec.ReadSection(chunk, y)![i % 4096];
            }
        }
        sw.Stop();
        Assert.True(checksum >= 0);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), "单区块解码 1000 次耗时 " + sw.ElapsedMilliseconds + " ms");
    }
}

/// <summary>合成 1.18+ 区块的测试工具。</summary>
internal static class RollbackTestChunks
{
    /// <summary>随机 4096 格，正好用到 distinct 种状态。</summary>
    public static int[] RandomSection(int distinct, int seed)
    {
        Random rnd = new Random(seed);
        int[] states = Enumerable.Range(0, distinct)
            .Select(i => i == 0 ? BlockStateTable.AirId : BlockStateTable.GetId("tipcl_test:block_" + i + "[level=" + (i % 4) + ",axis=y]"))
            .ToArray();
        int[] cells = new int[4096];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = i < distinct ? states[i] : states[rnd.Next(distinct)];
        }
        for (int i = cells.Length - 1; i > 0; i--)
        {
            int j = rnd.Next(i + 1);
            (cells[i], cells[j]) = (cells[j], cells[i]);
        }
        return cells;
    }

    /// <summary>
    /// 一个像样的 1.20 区块：Y 在 [minY, maxY] 的 section，低处石头、中间混合方块、高处空气；
    /// 每个 section 带 biomes 与 BlockLight；根上有 Heightmaps、block_entities（一个箱子）等字段。
    /// </summary>
    public static NbtCompound MakeChunk(int chunkX, int chunkZ, int seed, int minY = -4, int maxY = 19)
    {
        NbtCompound chunk = new NbtCompound();
        chunk["DataVersion"] = new NbtInt(3465);
        chunk["xPos"] = new NbtInt(chunkX);
        chunk["zPos"] = new NbtInt(chunkZ);
        chunk["yPos"] = new NbtInt(minY);
        chunk["Status"] = new NbtString("minecraft:full");
        chunk["LastUpdate"] = new NbtLong(123456);
        NbtList sections = new NbtList(NbtType.Compound);
        string[] mixed = { "minecraft:stone", "minecraft:dirt", "minecraft:grass_block[snowy=false]", "minecraft:oak_log[axis=y]", "minecraft:water[level=0]", "minecraft:air", "minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]", "minecraft:coal_ore", "minecraft:iron_ore" };
        Random rnd = new Random(seed);
        for (int y = minY; y <= maxY; y++)
        {
            NbtCompound section = new NbtCompound();
            section["Y"] = new NbtByte((sbyte)y);
            int[] cells = new int[4096];
            if (y < 0)
            {
                int deep = BlockStateTable.GetId("minecraft:deepslate[axis=y]");
                Array.Fill(cells, deep);
            }
            else if (y <= 8)
            {
                int[] pool = mixed.Select(BlockStateTable.GetId).ToArray();
                for (int i = 0; i < cells.Length; i++)
                {
                    cells[i] = pool[rnd.Next(pool.Length)];
                }
            }
            NbtCompound blockStates = new NbtCompound();
            ChunkCodec.EncodeInto(blockStates, cells);
            section["block_states"] = blockStates;
            NbtCompound biomes = new NbtCompound();
            NbtList biomePalette = new NbtList(NbtType.String);
            biomePalette.Add(new NbtString("minecraft:plains"));
            biomePalette.Add(new NbtString("minecraft:river"));
            biomes["palette"] = biomePalette;
            biomes["data"] = new NbtLongArray(new[] { 0x5555_5555_5555_5555L });
            section["biomes"] = biomes;
            byte[] light = new byte[2048];
            rnd.NextBytes(light);
            section["BlockLight"] = new NbtByteArray(light);
            sections.Add(section);
        }
        chunk["sections"] = sections;
        NbtCompound heightmaps = new NbtCompound();
        heightmaps["MOTION_BLOCKING"] = new NbtLongArray(Enumerable.Range(0, 37).Select(i => (long)i * 0x0101_0101L).ToArray());
        heightmaps["WORLD_SURFACE"] = new NbtLongArray(new long[37]);
        chunk["Heightmaps"] = heightmaps;
        NbtList blockEntities = new NbtList(NbtType.Compound);
        NbtCompound chest = new NbtCompound();
        chest["id"] = new NbtString("minecraft:chest");
        chest["x"] = new NbtInt(chunkX * 16 + 1);
        chest["y"] = new NbtInt(64);
        chest["z"] = new NbtInt(chunkZ * 16 + 2);
        chest["Items"] = new NbtList(NbtType.End);
        chest["keepPacked"] = new NbtByte(0);
        blockEntities.Add(chest);
        chunk["block_entities"] = blockEntities;
        chunk["isLightOn"] = new NbtByte(1);
        chunk["structures"] = new NbtCompound();
        return chunk;
    }
}
