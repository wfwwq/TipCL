// LZ4 区块回归：裸 block 编解码 / lz4-java 块流容器 / region 读写全链 / diff 参与。
// 已知向量由独立实现生成（python-lz4 4.3.x：lz4.block.compress(store_size=False)，
// python-xxhash：xxh32(seed=0x9747b28c)），不用本实现自证。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public sealed class Lz4Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tipcl-lz4-" + Guid.NewGuid().ToString("N"));

    public Lz4Tests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ————— 裸 LZ4 block：已知向量 —————

    [Fact]
    public void Lz4_Raw_Decompress_KnownVectors()
    {
        byte[] fox = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 8)));
        AssertRawVector(
            "ff1e54686520717569636b2062726f776e20666f78206a756d7073206f76657220746865206c617a7920646f672e202d00ff2450646f672e20",
            fox);

        byte[] runs = Encoding.UTF8.GetBytes("XYZ" + new string('A', 1000) + "tail");
        AssertRawVector("4f58595a410100ffffffd650417461696c", runs);

        byte[] literal = Convert.FromHexString(
            "b97f69f75edf35c71fdad37066eae91d14f6ea01456b341770b835e942f549f1d1ee73f0bdb597ced9dd0c95d4ebf0089295ebab5c2d6eb1c6f97c15ed2f3219");
        AssertRawVector(
            "f031b97f69f75edf35c71fdad37066eae91d14f6ea01456b341770b835e942f549f1d1ee73f0bdb597ced9dd0c95d4ebf0089295ebab5c2d6eb1c6f97c15ed2f3219",
            literal);
    }

    private static void AssertRawVector(string compressedHex, byte[] expected)
    {
        byte[] compressed = Convert.FromHexString(compressedHex);
        Assert.Equal(expected, Lz4Block.DecompressRaw(compressed));
        // 不以 "LZ4Block" 开头的载荷，Decompress 应自动按裸块走。
        Assert.Equal(expected, Lz4Block.Decompress(compressed));
    }

    [Fact]
    public void Lz4_XxHash32_KnownVectors()
    {
        Assert.Equal(0x8d3b42d8u, Lz4Block.XxHash32(ReadOnlySpan<byte>.Empty));
        Assert.Equal(0x12b7e114u, Lz4Block.XxHash32(Encoding.UTF8.GetBytes("a")));
        Assert.Equal(0x4d4cb222u, Lz4Block.XxHash32(Encoding.UTF8.GetBytes("abc")));
        Assert.Equal(0xa38d0404u, Lz4Block.XxHash32(Encoding.UTF8.GetBytes("Hello LZ4Block stream!")));

        byte[] b16 = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        byte[] b17 = Enumerable.Range(0, 17).Select(i => (byte)i).ToArray();
        Assert.Equal(0x91507297u, Lz4Block.XxHash32(b16));
        Assert.Equal(0x568606e1u, Lz4Block.XxHash32(b17));
    }

    // ————— 裸 LZ4 block：往返与独立解码器 —————

    public static IEnumerable<object[]> RoundTripCases()
    {
        yield return new object[] { "empty", Array.Empty<byte>() };
        yield return new object[] { "one", new byte[] { 42 } };
        yield return new object[] { "random-13", RandomBytes(13, 1) };
        yield return new object[] { "random-4096", RandomBytes(4096, 2) };
        yield return new object[] { "random-65536", RandomBytes(65536, 3) };
        yield return new object[] { "zeros-200k", new byte[200_000] };
        yield return new object[] { "runs-200k", RunsBytes(200_000) };
        yield return new object[] { "text-300k", TextBytes(300_000) };
    }

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void Lz4_Raw_RoundTrip_AndIndependentDecoder(string name, byte[] data)
    {
        byte[] compressed = Lz4Block.CompressRaw(data);
        Assert.True(compressed.Length <= data.Length + data.Length / 255 + 16,
            name + ": 压缩结果超出 LZ4 最坏上界 " + compressed.Length);
        Assert.Equal(data, Lz4Block.DecompressRaw(compressed));
        Assert.Equal(data, NaiveRawDecompress(compressed));
    }

    [Fact]
    public void Lz4_Raw_RepetitiveData_CompressesWell()
    {
        byte[] zeros = new byte[200_000];
        byte[] compressed = Lz4Block.CompressRaw(zeros);
        Assert.True(compressed.Length < zeros.Length / 100,
            "20 万字节全零应压到 1% 以下，实际 " + compressed.Length);
        Assert.Equal(zeros, Lz4Block.DecompressRaw(compressed));
    }

    [Fact]
    public void Lz4_Raw_RejectsCorruptPayload()
    {
        Assert.Throws<InvalidDataException>(() => Lz4Block.DecompressRaw(new byte[] { 0x10, 0x01, 0x00 }));
        Assert.Throws<InvalidDataException>(() => Lz4Block.DecompressRaw(new byte[] { 0x50, 0x41 }));
        Assert.Throws<InvalidDataException>(() => Lz4Block.DecompressRaw(new byte[] { 0x1F, 0x41, 0x00, 0x00 }));
    }

    // ————— lz4-java 块流容器 —————

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void Lz4_BlockStream_RoundTrip(string name, byte[] data)
    {
        byte[] payload = Lz4Block.Compress(data);
        Assert.Equal(data, Lz4Block.Decompress(payload));

        (int blocks, _, _, int originalBytes, bool terminated) = WalkContainer(payload);
        Assert.True(terminated, name + ": 缺少收尾空块");
        Assert.Equal(data.Length, originalBytes);
        Assert.Equal(data.Length == 0 ? 0 : (data.Length + 65535) / 65536, blocks);
    }

    [Fact]
    public void Lz4_BlockStream_UsesLz4BlocksForCompressibleData()
    {
        byte[] payload = Lz4Block.Compress(new byte[200_000]);
        (int blocks, int lz4Blocks, int rawBlocks, int originalBytes, bool terminated) = WalkContainer(payload);

        Assert.Equal(4, blocks);
        Assert.True(lz4Blocks > 0);
        Assert.Equal(0, rawBlocks);
        Assert.Equal(200_000, originalBytes);
        Assert.True(terminated);
        Assert.True(payload.Length < 2000, "重复数据应压到 1% 以下，实际 " + payload.Length);
        Assert.Equal((byte)0x26, payload[8]);
    }

    [Fact]
    public void Lz4_BlockStream_EmptyDataIsOnlyTerminator()
    {
        byte[] payload = Lz4Block.Compress(Array.Empty<byte>());
        Assert.Equal(21, payload.Length);
        Assert.Equal("LZ4Block", Encoding.ASCII.GetString(payload, 0, 8));
        Assert.Equal((byte)0x16, payload[8]);
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(9, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(13, 4)));
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(17, 4)));
        Assert.Empty(Lz4Block.Decompress(payload));
    }

    [Fact]
    public void Lz4_BlockStream_RejectsChecksumMismatch()
    {
        byte[] payload = Lz4Block.Compress(Encoding.UTF8.GetBytes("checksum me, please"));
        payload[17] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => Lz4Block.Decompress(payload));
    }

    // ————— RegionFile：LZ4 读写 —————

    [Fact]
    public void RegionFile_Lz4_ReadModifyWrite_KeepsCompression()
    {
        string path = Path.Combine(_dir, "r.0.0.mca");
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int dirt = table.Intern("minecraft:dirt");
        byte[] before = BuildChunkNbt(table, 3, -7, stone);

        using (RegionFile rf = RegionFile.Open(path))
        {
            rf.SetChunk(3, 25, before, 4);
            rf.Save();
            Assert.Equal((byte)4, rf.CompressionType(3, 25));
            Assert.Equal(before, rf.ReadChunkRaw(3, 25));
        }

        AssertOnDiskLz4(path, 3, 25, before);

        using (RegionFile rf = RegionFile.Open(path))
        {
            byte compression = rf.CompressionType(3, 25);
            Assert.Equal((byte)4, compression);
            DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(rf.ReadChunkRaw(3, 25)!), table);
            Assert.Equal(stone, chunk.GetBlock(1, 70, 2));
            chunk.SetBlock(1, 70, 2, dirt);
            rf.SetChunk(3, 25, NbtIo.Write(ChunkCodec.Encode(chunk, table)), compression);
            rf.Save();
        }

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.Equal((byte)4, rf.CompressionType(3, 25));
            DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(rf.ReadChunkRaw(3, 25)!), table);
            Assert.Equal(dirt, chunk.GetBlock(1, 70, 2));
            Assert.Equal(table.Air, chunk.GetBlock(1, 69, 2));
        }
    }

    [Fact]
    public void RegionFile_Lz4External_WriteRead()
    {
        string path = Path.Combine(_dir, "r.1.2.mca");
        BlockStateTable table = new BlockStateTable();
        byte[] nbt = BuildChunkNbt(table, 33, 66, table.Intern("minecraft:stone"));

        using (RegionFile rf = RegionFile.Open(path))
        {
            rf.SetChunk(1, 2, nbt, 0x84);
            rf.Save();
            Assert.Equal((byte)0x84, rf.CompressionType(1, 2));
            Assert.Equal(nbt, rf.ReadChunkRaw(1, 2));
        }

        string mcc = Path.Combine(_dir, "c.33.66.mcc");
        Assert.True(File.Exists(mcc));
        byte[] payload = File.ReadAllBytes(mcc);
        Assert.Equal("LZ4Block", Encoding.ASCII.GetString(payload, 0, 8));
        Assert.Equal(nbt, Lz4Block.Decompress(payload));

        byte[] file = File.ReadAllBytes(path);
        int loc = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan((1 + 2 * 32) * 4, 4));
        Assert.Equal(1, loc & 0xFF);
        long pos = (long)((loc >> 8) & 0xFFFFFF) * RegionFile.SectorSize;
        Assert.Equal(1, BinaryPrimitives.ReadInt32BigEndian(file.AsSpan((int)pos, 4)));
        Assert.Equal((byte)0x84, file[pos + 4]);

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.Equal((byte)0x84, rf.CompressionType(1, 2));
            Assert.Equal(nbt, rf.ReadChunkRaw(1, 2));
        }
    }

    [Fact]
    public void RollbackApplier_KeepsLz4Compression()
    {
        string worldDir = Path.Combine(_dir, "apply", "saves", "w");
        string regionDir = Path.Combine(worldDir, "region");
        Directory.CreateDirectory(regionDir);
        string path = Path.Combine(regionDir, "r.0.0.mca");

        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int dirt = table.Intern("minecraft:dirt");
        using (RegionFile rf = RegionFile.Open(path))
        {
            rf.SetChunk(0, 0, BuildChunkNbt(table, 0, 0, dirt), 4);
            rf.Save();
        }

        RollbackPlan plan = new RollbackPlan();
        plan.Writes.Add(new PlannedWrite
        {
            Change = new BlockChange
            {
                Dimension = Dimensions.Overworld,
                X = 1,
                Y = 70,
                Z = 2,
                Before = stone,
                After = dirt,
            },
            HeadState = dirt,
        });

        RollbackApplyResult result = RollbackApplier.Apply(plan, worldDir, table);
        Assert.True(result.Ok, string.Join("; ", result.Errors));
        Assert.Equal(1, result.BlocksWritten);
        Assert.Equal(1, result.RegionsTouched);

        using (RegionFile rf = RegionFile.Open(path))
        {
            Assert.Equal((byte)4, rf.CompressionType(0, 0));
            DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(rf.ReadChunkRaw(0, 0)!), table);
            Assert.Equal(stone, chunk.GetBlock(1, 70, 2));
        }
    }

    [Fact]
    public void WorldDiff_Lz4Chunks_ProduceBlockChanges()
    {
        string root = Path.Combine(_dir, "diff");
        string instanceDir = Path.Combine(root, "instance");
        string worldDir = Path.Combine(instanceDir, "saves", "w");
        Directory.CreateDirectory(Path.Combine(worldDir, "region"));

        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int dirt = table.Intern("minecraft:dirt");

        string baseRegion = Path.Combine(_dir, "base-r.0.0.mca");
        using (RegionFile rf = RegionFile.Open(baseRegion))
        {
            rf.SetChunk(0, 0, BuildChunkNbt(table, 0, 0, stone), 4);
            rf.Save();
        }
        string headPath = Path.Combine(worldDir, "region", "r.0.0.mca");
        using (RegionFile rf = RegionFile.Open(headPath))
        {
            rf.SetChunk(0, 0, BuildChunkNbt(table, 0, 0, dirt), 4);
            rf.Save();
        }

        SnapshotStore store = new SnapshotStore(instanceDir, "w", worldDir);
        string sha = SnapshotStore.Sha256File(baseRegion);
        string objectPath = store.ResolveObjectPath(sha);
        Directory.CreateDirectory(Path.GetDirectoryName(objectPath)!);
        File.Copy(baseRegion, objectPath, true);
        SnapshotManifest manifest = new SnapshotManifest
        {
            Id = "s1",
            WorldName = "w",
            WorldPath = worldDir,
            Files = { ["region/r.0.0.mca"] = new SnapshotFile { Sha = sha, Size = new FileInfo(baseRegion).Length } },
        };

        DiffResult diff = WorldDiff.Diff(manifest, store, worldDir, table);
        Assert.Empty(diff.Warnings);
        Assert.Equal(1, diff.ComparedChunks);
        Assert.Equal(1, diff.ChangedChunks);
        BlockChange change = Assert.Single(diff.Changes);
        Assert.Equal(stone, change.Before);
        Assert.Equal(dirt, change.After);
        Assert.Equal(1, change.X);
        Assert.Equal(70, change.Y);
        Assert.Equal(2, change.Z);
    }

    // ————— 工具 —————

    private static byte[] BuildChunkNbt(BlockStateTable table, int cx, int cz, int block)
    {
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(3955));
        root.Set("Status", new NbtString("minecraft:full"));
        root.Set("xPos", new NbtInt(cx));
        root.Set("zPos", new NbtInt(cz));
        root.Set("sections", new NbtList(NbtTagType.Compound));

        DecodedChunk chunk = new DecodedChunk { Root = root, Table = table, DataVersion = 3955, Status = "minecraft:full" };
        chunk.SetBlock(1, 70, 2, block);
        return NbtIo.Write(ChunkCodec.Encode(chunk, table));
    }

    private static void AssertOnDiskLz4(string path, int lx, int lz, byte[] expectedNbt)
    {
        byte[] file = File.ReadAllBytes(path);
        int index = lx + lz * 32;
        int loc = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(index * 4, 4));
        int offset = (loc >> 8) & 0xFFFFFF;
        int sectors = loc & 0xFF;
        long pos = (long)offset * RegionFile.SectorSize;
        int length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan((int)pos, 4));
        Assert.Equal((byte)4, file[pos + 4]);

        byte[] payload = file.AsSpan((int)pos + 5, length - 1).ToArray();
        Assert.Equal("LZ4Block", Encoding.ASCII.GetString(payload, 0, 8));
        Assert.Equal((payload.Length + 5 + RegionFile.SectorSize - 1) / RegionFile.SectorSize, sectors);
        Assert.Equal(0, file.Length % RegionFile.SectorSize);
        Assert.Equal(expectedNbt, Lz4Block.Decompress(payload));
    }

    private static (int Blocks, int Lz4Blocks, int RawBlocks, int OriginalBytes, bool Terminated) WalkContainer(byte[] payload)
    {
        int pos = 0;
        int blocks = 0, lz4Blocks = 0, rawBlocks = 0, originalBytes = 0;
        bool terminated = false;
        while (pos < payload.Length)
        {
            Assert.True(payload.Length - pos >= 21, "块头被截断");
            Assert.Equal("LZ4Block", Encoding.ASCII.GetString(payload, pos, 8));
            int token = payload[pos + 8];
            int method = token & 0xF0;
            Assert.Equal(6, token & 0x0F);
            int compressedLength = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(pos + 9, 4));
            int originalLength = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(pos + 13, 4));
            int checksum = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(pos + 17, 4));
            pos += 21;

            if (originalLength == 0)
            {
                Assert.Equal(0, compressedLength);
                Assert.Equal(0, checksum);
                terminated = true;
                break;
            }

            Assert.True(method == 0x10 || method == 0x20, "未知块算法 " + method);
            Assert.InRange(originalLength, 1, 65536);
            if (method == 0x10)
            {
                Assert.Equal(originalLength, compressedLength);
                rawBlocks++;
            }
            else
            {
                Assert.True(compressedLength < originalLength);
                lz4Blocks++;
            }
            Assert.InRange(compressedLength, 1, payload.Length - pos);
            pos += compressedLength;
            blocks++;
            originalBytes += originalLength;
        }
        Assert.True(terminated, "缺少收尾空块");
        Assert.Equal(payload.Length, pos);
        return (blocks, lz4Blocks, rawBlocks, originalBytes, terminated);
    }

    /// <summary>测试侧独立实现：与 Lz4Block 的写法不同，专门抓 token / 扩展长度的顺序错误。</summary>
    private static byte[] NaiveRawDecompress(byte[] source)
    {
        List<byte> output = new List<byte>();
        int i = 0;
        while (i < source.Length)
        {
            int token = source[i++];
            int literals = token >> 4;
            if (literals == 15)
            {
                int more;
                do
                {
                    more = source[i++];
                    literals += more;
                } while (more == 255);
            }
            for (int k = 0; k < literals; k++) output.Add(source[i++]);

            if (i == source.Length) break;

            int offset = source[i] | (source[i + 1] << 8);
            i += 2;
            int match = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                int more;
                do
                {
                    more = source[i++];
                    match += more;
                } while (more == 255);
            }
            int start = output.Count - offset;
            for (int k = 0; k < match; k++) output.Add(output[start + k]);
        }
        return output.ToArray();
    }

    private static byte[] RandomBytes(int length, int seed)
    {
        byte[] data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static byte[] RunsBytes(int length)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)((i % 97) < 40 ? 7 : i % 23);
        return data;
    }

    private static byte[] TextBytes(int length)
    {
        byte[] unit = Encoding.UTF8.GetBytes("the quick brown fox jumps over the lazy dog; ");
        byte[] data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = unit[i % unit.Length];
        return data;
    }
}
