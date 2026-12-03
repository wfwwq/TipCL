// 时光机 Wave 1 · region 文件读写测试（设计稿 §5.1、§12 第 4 步、§16.1「RegionFile：读写往返；外置 .mcc 区块」）。
using System;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.Rollback;

public class RollbackRegionFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tipcl-rollback-region-" + Guid.NewGuid().ToString("N"));

    public RollbackRegionFileTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception)
        {
        }
    }

    private string RegionPath(int rx = 0, int rz = 0) => Path.Combine(_dir, "r." + rx + "." + rz + ".mca");

    /// <summary>手工拼一个 region 文件：每项是 (槽位, 起始扇区, 扇区数, 压缩类型字节, 压缩数据, 时间戳)。</summary>
    private static byte[] BuildRegion(params (int Slot, int Sector, int Count, byte Type, byte[] Payload, int Timestamp)[] chunks)
    {
        int sectors = Math.Max(2, chunks.Length == 0 ? 2 : chunks.Max(c => c.Sector + c.Count));
        byte[] file = new byte[sectors * 4096];
        foreach ((int slot, int sector, int count, byte type, byte[] payload, int ts) in chunks)
        {
            Put(file, slot * 4, (sector << 8) | count);
            Put(file, 4096 + slot * 4, ts);
            Put(file, sector * 4096, payload.Length + 1);
            file[sector * 4096 + 4] = type;
            Buffer.BlockCopy(payload, 0, file, sector * 4096 + 5, payload.Length);
        }
        return file;
    }

    private static void Put(byte[] d, int p, int v)
    {
        d[p] = (byte)(v >> 24);
        d[p + 1] = (byte)(v >> 16);
        d[p + 2] = (byte)(v >> 8);
        d[p + 3] = (byte)v;
    }

    private static int Get(byte[] d, int p) => (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];

    [Fact]
    public void RoundTrip_AllCompressionTypes_KeepTypeAndTimestamp()
    {
        string path = RegionPath(-1, 2);
        byte[] types = { RegionFile.CompressionGzip, RegionFile.CompressionZlib, RegionFile.CompressionNone };
        var entries = new (int Slot, int Sector, int Count, byte Type, byte[] Payload, int Timestamp)[types.Length];
        int sector = 2;
        for (int i = 0; i < types.Length; i++)
        {
            byte[] raw = RegionFile.Compress(types[i], NbtWriter.Write(RollbackTestChunks.MakeChunk(i, 0, seed: 100 + i)));
            int count = (raw.Length + 5 + 4095) / 4096;
            entries[i] = (i, sector, count, types[i], raw, 1);
            sector += count;
        }
        File.WriteAllBytes(path, BuildRegion(entries));

        RegionFile region = RegionFile.Load(path);
        Assert.Equal((-1, 2), (region.RegionX, region.RegionZ));
        for (int i = 0; i < types.Length; i++)
        {
            Assert.Equal(types[i], region.GetCompression(i, 0));
            Assert.True(NbtTag.DeepEquals(RollbackTestChunks.MakeChunk(i, 0, seed: 100 + i), region.ReadChunk(i, 0)));
            region.WriteChunk(i, 0, RollbackTestChunks.MakeChunk(i, 0, seed: i), timestamp: 1000 + i);
        }
        region.WriteChunk(31, 31, RollbackTestChunks.MakeChunk(31, 31, seed: 9), timestamp: 77);
        region.Save();

        RegionFile back = RegionFile.Load(path);
        Assert.Equal(4, back.Count);
        for (int i = 0; i < types.Length; i++)
        {
            Assert.Equal(types[i], back.GetCompression(i, 0));
            Assert.Equal(1000 + i, back.GetTimestamp(i, 0));
            Assert.True(NbtTag.DeepEquals(RollbackTestChunks.MakeChunk(i, 0, seed: i), back.ReadChunk(i, 0)));
        }
        Assert.Equal(RegionFile.CompressionZlib, back.GetCompression(31, 31));
        Assert.Equal(77, back.GetTimestamp(-1, -1));
        Assert.False(back.HasChunk(5, 5));
        Assert.Null(back.ReadChunk(5, 5));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void ChunkNbt_RoundTripsByteIdentical_ThroughRegion()
    {
        string path = RegionPath();
        byte[] nbt = NbtWriter.Write(RollbackTestChunks.MakeChunk(0, 0, seed: 3));
        RegionFile region = RegionFile.CreateEmpty(path);
        region.WriteChunkBytes(4, 7, nbt, timestamp: 5);
        region.Save();
        RegionFile back = RegionFile.Load(path);
        byte[] read = back.ReadChunkBytes(4, 7)!;
        Assert.Equal(nbt, read);
        Assert.Equal(nbt, NbtWriter.Write(NbtReader.ReadCompound(read)));
    }

    [Fact]
    public void LoadThenSave_WithoutChanges_IsByteIdentical()
    {
        string path = RegionPath();
        RegionFile region = RegionFile.CreateEmpty(path);
        for (int i = 0; i < 6; i++)
        {
            region.WriteChunk(i * 5, i, RollbackTestChunks.MakeChunk(i * 5, i, seed: i), timestamp: 100 + i);
        }
        region.Save();
        byte[] first = File.ReadAllBytes(path);
        RegionFile.Load(path).Save();
        Assert.Equal(first, File.ReadAllBytes(path));
        Assert.Equal(0, first.Length % 4096);
    }

    [Fact]
    public void UntouchedChunks_AreNotRecompressed()
    {
        byte[] gz = RegionFile.Compress(RegionFile.CompressionGzip, NbtWriter.Write(RollbackTestChunks.MakeChunk(0, 0, seed: 1)));
        byte[] gzWithJunkHeader = (byte[])gz.Clone();
        gzWithJunkHeader[4] = 0x12;
        byte[] zl = RegionFile.Compress(RegionFile.CompressionZlib, NbtWriter.Write(RollbackTestChunks.MakeChunk(1, 0, seed: 2)));
        string path = RegionPath();
        int gzSectors = (gz.Length + 5 + 4095) / 4096;
        File.WriteAllBytes(path, BuildRegion(
            (0, 2, gzSectors, RegionFile.CompressionGzip, gzWithJunkHeader, 10),
            (1, 2 + gzSectors + 3, (zl.Length + 5 + 4095) / 4096, RegionFile.CompressionZlib, zl, 11)));

        RegionFile region = RegionFile.Load(path);
        NbtCompound c1 = region.ReadChunk(1, 0)!;
        c1["LastUpdate"] = new NbtLong(999);
        region.WriteChunk(1, 0, c1, timestamp: 12);
        region.Save();

        RegionFile back = RegionFile.Load(path);
        Assert.Equal(gzWithJunkHeader, back.GetRawPayload(0, 0));
        Assert.Equal(10, back.GetTimestamp(0, 0));
        Assert.Equal(12, back.GetTimestamp(1, 0));
        Assert.Equal(999, back.ReadChunk(1, 0)!.GetInteger("LastUpdate"));
    }

    [Fact]
    public void Save_PacksSectorsCompactlyInSlotOrder()
    {
        byte[] a = Encoding.ASCII.GetBytes(new string('a', 5000));
        byte[] b = Encoding.ASCII.GetBytes(new string('b', 100));
        string path = RegionPath();
        File.WriteAllBytes(path, BuildRegion(
            (900, 3, 1, RegionFile.CompressionNone, b, 1),
            (7, 20, 4, RegionFile.CompressionNone, a, 2)));
        Assert.Equal(24 * 4096, new FileInfo(path).Length);

        RegionFile.Load(path).Save();
        byte[] file = File.ReadAllBytes(path);
        Assert.Equal((2 << 8) | 2, Get(file, 7 * 4));
        Assert.Equal((4 << 8) | 1, Get(file, 900 * 4));
        Assert.Equal(5 * 4096, file.Length);
        RegionFile back = RegionFile.Load(path);
        Assert.Equal(a, back.GetRawPayload(7, 0));
        Assert.Equal(b, back.GetRawPayload(900 & 31, 900 >> 5));
    }

    [Fact]
    public void OversizedChunk_IsWrittenToMcc_AndReadBack()
    {
        string path = RegionPath(1, -1);
        byte[] noise = new byte[1_200_000];
        new Random(1).NextBytes(noise);
        NbtCompound big = RollbackTestChunks.MakeChunk(32 + 3, -32 + 4, seed: 4);
        big["tipcl_noise"] = new NbtByteArray(noise);

        RegionFile region = RegionFile.CreateEmpty(path);
        region.WriteChunk(3, 4, big, timestamp: 50);
        region.WriteChunk(0, 0, RollbackTestChunks.MakeChunk(32, -32, seed: 5), timestamp: 51);
        region.Save();

        string mcc = Path.Combine(_dir, "c.35.-28.mcc");
        Assert.True(File.Exists(mcc));
        byte[] file = File.ReadAllBytes(path);
        int entry = Get(file, (3 + 4 * 32) * 4);
        Assert.Equal(1, entry & 0xFF);
        int start = (entry >> 8) * 4096;
        Assert.Equal(1, Get(file, start));
        Assert.Equal(RegionFile.CompressionZlib | RegionFile.ExternalFlag, file[start + 4]);
        Assert.True(file.Length < 64 * 4096);

        RegionFile back = RegionFile.Load(path);
        Assert.True(back.IsExternal(3, 4));
        Assert.Equal(File.ReadAllBytes(mcc), back.GetRawPayload(3, 4));
        Assert.True(NbtTag.DeepEquals(big, back.ReadChunk(3, 4)));
        Assert.False(back.IsExternal(0, 0));
    }

    [Fact]
    public void ExternalChunk_ShrinksBackInline_DeletesMcc()
    {
        string path = RegionPath();
        byte[] noise = new byte[1_100_000];
        new Random(2).NextBytes(noise);
        NbtCompound big = new NbtCompound();
        big["noise"] = new NbtByteArray(noise);
        RegionFile region = RegionFile.CreateEmpty(path);
        region.WriteChunk(1, 2, big);
        region.Save();
        string mcc = Path.Combine(_dir, "c.1.2.mcc");
        Assert.True(File.Exists(mcc));

        RegionFile loaded = RegionFile.Load(path);
        NbtCompound small = loaded.ReadChunk(1, 2)!;
        small["noise"] = new NbtByteArray(new byte[10]);
        loaded.WriteChunk(1, 2, small);
        loaded.Save();
        Assert.False(File.Exists(mcc));
        RegionFile back = RegionFile.Load(path);
        Assert.False(back.IsExternal(1, 2));
        Assert.Equal(10, back.ReadChunk(1, 2)!.Get<NbtByteArray>("noise")!.Value.Length);
    }

    [Fact]
    public void HandcraftedExternalChunk_IsLoadedFromMcc_AndKeptOnSave()
    {
        byte[] payload = RegionFile.Compress(RegionFile.CompressionGzip, NbtWriter.Write(RollbackTestChunks.MakeChunk(-31, -32, seed: 6)));
        string path = RegionPath(-1, -1);
        string mcc = Path.Combine(_dir, "c.-31.-32.mcc");
        File.WriteAllBytes(mcc, payload);
        File.WriteAllBytes(path, BuildRegion((1, 2, 1, (byte)(RegionFile.CompressionGzip | RegionFile.ExternalFlag), Array.Empty<byte>(), 3)));

        RegionFile region = RegionFile.Load(path);
        Assert.True(region.IsExternal(1, 0));
        Assert.Equal(RegionFile.CompressionGzip, region.GetCompression(1, 0));
        Assert.True(NbtTag.DeepEquals(RollbackTestChunks.MakeChunk(-31, -32, seed: 6), region.ReadChunk(1, 0)));

        region.Save();
        Assert.Equal(payload, File.ReadAllBytes(mcc));
        Assert.Equal(payload, RegionFile.Load(path).GetRawPayload(1, 0));

        string otherDir = Path.Combine(_dir, "copy");
        region.Save(Path.Combine(otherDir, "r.-1.-1.mca"));
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(otherDir, "c.-31.-32.mcc")));
    }

    [Fact]
    public void MissingMcc_ThrowsInvalidData()
    {
        string path = RegionPath();
        File.WriteAllBytes(path, BuildRegion((33, 2, 1, (byte)(RegionFile.CompressionZlib | RegionFile.ExternalFlag), Array.Empty<byte>(), 0)));
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => RegionFile.Load(path));
        Assert.Contains("c.1.1.mcc", ex.Message);
    }

    [Fact]
    public void CorruptHeader_ThrowsInvalidDataWithLocation()
    {
        string path = RegionPath();
        byte[] file = BuildRegion((5, 2, 1, RegionFile.CompressionNone, new byte[] { 1, 2, 3 }, 0));
        Put(file, 5 * 4, (40 << 8) | 1);
        File.WriteAllBytes(path, file);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => RegionFile.Load(path));
        Assert.Contains("(5, 0)", ex.Message);
        Assert.Contains("超出文件末尾", ex.Message);

        Put(file, 5 * 4, (1 << 8) | 1);
        File.WriteAllBytes(path, file);
        Assert.Contains("头表", Assert.Throws<InvalidDataException>(() => RegionFile.Load(path)).Message);

        Put(file, 5 * 4, (2 << 8) | 1);
        Put(file, 2 * 4096, 5000);
        File.WriteAllBytes(path, file);
        Assert.Throws<InvalidDataException>(() => RegionFile.Load(path));
    }

    [Fact]
    public void TruncatedHeaderAndUnknownCompression_ThrowInvalidData()
    {
        string path = RegionPath();
        File.WriteAllBytes(path, new byte[5000]);
        Assert.Contains("头表", Assert.Throws<InvalidDataException>(() => RegionFile.Load(path)).Message);

        File.WriteAllBytes(path, BuildRegion((0, 2, 1, 9, new byte[] { 1 }, 0)));
        Assert.Contains("压缩类型", Assert.Throws<InvalidDataException>(() => RegionFile.Load(path)).Message);
    }

    [Fact]
    public void CorruptCompressedData_ThrowsInvalidDataOnRead()
    {
        string path = RegionPath();
        File.WriteAllBytes(path, BuildRegion((0, 2, 1, RegionFile.CompressionZlib, new byte[] { 0x78, 0x9C, 0xFF, 0xFF, 0x00 }, 0)));
        RegionFile region = RegionFile.Load(path);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => region.ReadChunk(0, 0));
        Assert.Contains("(0, 0)", ex.Message);

        File.WriteAllBytes(path, BuildRegion((0, 2, 1, RegionFile.CompressionNone, new byte[] { 10, 0, 0, 1 }, 0)));
        Assert.Throws<InvalidDataException>(() => RegionFile.Load(path).ReadChunk(0, 0));
    }

    [Fact]
    public void Lz4Chunk_IsPreservedButNotDecoded()
    {
        byte[] lz4 = { 0x4C, 0x5A, 0x34, 0x42, 0x6C, 0x6F, 0x63, 0x6B, 1, 2, 3 };
        string path = RegionPath();
        File.WriteAllBytes(path, BuildRegion((0, 2, 1, RegionFile.CompressionLz4, lz4, 8)));
        RegionFile region = RegionFile.Load(path);
        Assert.Contains("LZ4", Assert.Throws<NotSupportedException>(() => region.ReadChunk(0, 0)).Message);
        region.WriteChunk(1, 0, RollbackTestChunks.MakeChunk(1, 0, seed: 1));
        region.Save();
        RegionFile back = RegionFile.Load(path);
        Assert.Equal(lz4, back.GetRawPayload(0, 0));
        Assert.Equal(RegionFile.CompressionLz4, back.GetCompression(0, 0));
    }

    [Fact]
    public void EmptyFile_LoadsAsEmptyRegion_AndRemoveChunkWorks()
    {
        string path = RegionPath();
        File.WriteAllBytes(path, Array.Empty<byte>());
        RegionFile region = RegionFile.Load(path);
        Assert.Equal(0, region.Count);
        region.WriteChunk(2, 3, RollbackTestChunks.MakeChunk(2, 3, seed: 1));
        region.WriteChunk(4, 5, RollbackTestChunks.MakeChunk(4, 5, seed: 2));
        region.Save();
        Assert.Equal(2, RegionFile.Load(path).Count);

        RegionFile again = RegionFile.Load(path);
        Assert.True(again.RemoveChunk(2, 3));
        Assert.False(again.RemoveChunk(2, 3));
        again.Save();
        RegionFile back = RegionFile.Load(path);
        Assert.Equal(new[] { (4, 5) }, back.Chunks().ToArray());
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }
}
