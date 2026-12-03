// 时光机 · Anvil region 文件（.mca）读写（设计稿 §5.1、§4「Anvil/RegionFile.cs」、§12 第 4 步写回）。
//
// 格式：
//   * 前 4 KiB：1024 个位置项（槽位 = (x & 31) + (z & 31) * 32），每项 3 字节扇区偏移 + 1 字节扇区数，扇区 4 KiB；
//   * 接着 4 KiB：1024 个最后修改时间戳（Unix 秒，大端）；
//   * 区块数据：4 字节长度（大端，含压缩类型字节）+ 1 字节压缩类型 + 压缩后的 NBT；
//     压缩类型 1 = gzip、2 = zlib、3 = 不压缩；4 = LZ4、127 = 自定义算法暂不支持解码（原样保留）；
//     最高位 0x80 表示区块过大，压缩数据外置在同目录的 c.<区块X>.<区块Z>.mcc（文件里只有压缩数据）。
// 行为：
//   * Load 把整个文件读进内存，逐个区块切出「压缩类型 + 原始压缩字节」；结构损坏（头表越界、长度不合法、
//     未知压缩类型、.mcc 缺失）抛 InvalidDataException 并说清是哪个文件哪个区块，不静默截断；
//   * 读区块时才解压；没改过的区块写回时用原始压缩字节，不重新压缩；
//   * 改过的区块用原压缩类型重新压缩（LZ4/自定义或新区块用 zlib），需要 256 个及以上扇区就外置到 .mcc
//     （改小了就收回 region 内并删旧 .mcc）；没改过的区块保持原来的内联/外置方式；
//   * Save 按槽位顺序紧凑排扇区（从第 2 扇区开始，无空洞），写到 .mca.tmp → Flush(true) → 原子替换；
//     .mcc 同样先写临时文件再替换，不再外置的区块在 region 替换成功后删掉旧 .mcc。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>一个 .mca 文件在内存里的表示。非线程安全：同一实例不要并发读写。</summary>
public sealed class RegionFile
{
    public const int SectorSize = 4096;
    public const int ChunkCount = 1024;
    public const byte CompressionGzip = 1;
    public const byte CompressionZlib = 2;
    public const byte CompressionNone = 3;
    public const byte CompressionLz4 = 4;
    public const byte CompressionCustom = 127;
    public const byte ExternalFlag = 0x80;

    /// <summary>区块占用扇区数达到这个值就外置（头表里扇区数只有 1 字节）。</summary>
    private const int MaxInlineSectors = 256;

    private readonly Slot?[] _slots = new Slot?[ChunkCount];

    private RegionFile(string path, int regionX, int regionZ, bool hasCoords)
    {
        Path = path;
        RegionX = regionX;
        RegionZ = regionZ;
        HasRegionCoords = hasCoords;
    }

    /// <summary>文件路径（Save() 不带参数时写回这里）。</summary>
    public string Path { get; private set; }

    /// <summary>从文件名 r.&lt;x&gt;.&lt;z&gt;.mca 解析出的 region 坐标；解析不出时为 0，且 HasRegionCoords = false。</summary>
    public int RegionX { get; }
    public int RegionZ { get; }
    public bool HasRegionCoords { get; }

    /// <summary>一个区块槽位：压缩类型（不含 0x80）、是否外置、原始压缩字节、时间戳、是否改过。</summary>
    private sealed class Slot
    {
        public byte Compression;
        public bool External;
        public byte[] Payload = Array.Empty<byte>();
        public int Timestamp;
        public bool Dirty;
    }

    /// <summary>新建一个空 region（不落盘，Save 时才写）。</summary>
    public static RegionFile CreateEmpty(string path)
    {
        (int rx, int rz, bool ok) = ParseName(path);
        return new RegionFile(path, rx, rz, ok);
    }

    /// <summary>读取 .mca。0 字节文件视为空 region（Minecraft 也这么处理）。</summary>
    public static RegionFile Load(string path)
    {
        (int rx, int rz, bool ok) = ParseName(path);
        RegionFile region = new RegionFile(path, rx, rz, ok);
        byte[] file = File.ReadAllBytes(path);
        if (file.Length == 0)
        {
            return region;
        }
        if (file.Length < SectorSize * 2)
        {
            throw new InvalidDataException(Fmt("region 文件 {0} 只有 {1} 字节，不足 8192 字节的头表", path, file.Length));
        }
        for (int i = 0; i < ChunkCount; i++)
        {
            int entry = ReadI32(file, i * 4);
            if (entry == 0)
            {
                continue;
            }
            int sector = (int)((uint)entry >> 8);
            int count = entry & 0xFF;
            string where = Fmt("region 文件 {0} 的区块槽位 ({1}, {2})", path, i & 31, i >> 5);
            if (sector < 2)
            {
                throw new InvalidDataException(Fmt("{0} 扇区偏移 {1} 与头表重叠", where, sector));
            }
            if (count == 0)
            {
                throw new InvalidDataException(Fmt("{0} 扇区数为 0", where));
            }
            long start = (long)sector * SectorSize;
            if (start + 5 > file.Length)
            {
                throw new InvalidDataException(Fmt("{0} 扇区 {1} 超出文件末尾（文件 {2} 字节）", where, sector, file.Length));
            }
            int length = ReadI32(file, (int)start);
            if (length <= 0)
            {
                throw new InvalidDataException(Fmt("{0} 数据长度为 {1}", where, length));
            }
            if (length + 4L > (long)count * SectorSize || start + 4 + length > file.Length)
            {
                throw new InvalidDataException(Fmt("{0} 数据长度 {1} 超出它的 {2} 个扇区或文件末尾", where, length, count));
            }
            byte type = file[start + 4];
            bool external = (type & ExternalFlag) != 0;
            byte compression = (byte)(type & ~ExternalFlag);
            if (!IsKnownCompression(compression))
            {
                throw new InvalidDataException(Fmt("{0} 压缩类型 {1} 未知", where, type));
            }
            Slot slot = new Slot
            {
                Compression = compression,
                External = external,
                Timestamp = ReadI32(file, SectorSize + i * 4),
            };
            if (external)
            {
                string mcc = region.ExternalPath(i);
                if (!File.Exists(mcc))
                {
                    throw new InvalidDataException(Fmt("{0} 标记为外置，但找不到 {1}", where, mcc));
                }
                slot.Payload = File.ReadAllBytes(mcc);
            }
            else
            {
                slot.Payload = new byte[length - 1];
                Buffer.BlockCopy(file, (int)start + 5, slot.Payload, 0, length - 1);
            }
            region._slots[i] = slot;
        }
        return region;
    }

    private static bool IsKnownCompression(byte c)
        => c == CompressionGzip || c == CompressionZlib || c == CompressionNone || c == CompressionLz4 || c == CompressionCustom;

    /// <summary>槽位下标；接受 0..31 的本地坐标，也接受世界区块坐标（取低 5 位）。</summary>
    public static int SlotIndex(int chunkX, int chunkZ) => (chunkX & 31) + (chunkZ & 31) * 32;

    public bool HasChunk(int chunkX, int chunkZ) => _slots[SlotIndex(chunkX, chunkZ)] != null;

    /// <summary>已有区块数。</summary>
    public int Count
    {
        get
        {
            int n = 0;
            foreach (Slot? s in _slots)
            {
                if (s != null)
                {
                    n++;
                }
            }
            return n;
        }
    }

    /// <summary>所有已有区块的本地坐标（按槽位顺序）。</summary>
    public IEnumerable<(int X, int Z)> Chunks()
    {
        for (int i = 0; i < ChunkCount; i++)
        {
            if (_slots[i] != null)
            {
                yield return (i & 31, i >> 5);
            }
        }
    }

    /// <summary>压缩类型（不含 0x80 外置位）；区块不存在返回 0。</summary>
    public int GetCompression(int chunkX, int chunkZ) => _slots[SlotIndex(chunkX, chunkZ)]?.Compression ?? 0;

    public bool IsExternal(int chunkX, int chunkZ) => _slots[SlotIndex(chunkX, chunkZ)]?.External ?? false;

    /// <summary>最后修改时间戳（Unix 秒）；区块不存在返回 0。</summary>
    public int GetTimestamp(int chunkX, int chunkZ) => _slots[SlotIndex(chunkX, chunkZ)]?.Timestamp ?? 0;

    /// <summary>原始压缩字节（外置区块为 .mcc 的内容），供 diff 判断「完全相同就跳过」。不要修改返回的数组。</summary>
    public byte[]? GetRawPayload(int chunkX, int chunkZ) => _slots[SlotIndex(chunkX, chunkZ)]?.Payload;

    /// <summary>解压后的区块 NBT 字节；区块不存在返回 null。LZ4/自定义压缩抛 NotSupportedException。</summary>
    public byte[]? ReadChunkBytes(int chunkX, int chunkZ)
    {
        int i = SlotIndex(chunkX, chunkZ);
        Slot? slot = _slots[i];
        if (slot == null)
        {
            return null;
        }
        try
        {
            return Decompress(slot.Compression, slot.Payload);
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is IOException)
        {
            throw new InvalidDataException(Fmt("region 文件 {0} 的区块 ({1}, {2}) 解压失败：{3}", Path, i & 31, i >> 5, ex.Message), ex);
        }
    }

    /// <summary>读区块根 Compound；区块不存在返回 null。</summary>
    public NbtCompound? ReadChunk(int chunkX, int chunkZ)
    {
        byte[]? bytes = ReadChunkBytes(chunkX, chunkZ);
        if (bytes == null)
        {
            return null;
        }
        try
        {
            return NbtReader.ReadCompound(bytes);
        }
        catch (InvalidDataException ex)
        {
            int i = SlotIndex(chunkX, chunkZ);
            throw new InvalidDataException(Fmt("region 文件 {0} 的区块 ({1}, {2}) NBT 损坏：{3}", Path, i & 31, i >> 5, ex.Message), ex);
        }
    }

    /// <summary>写入区块（根名为空串）。见 <see cref="WriteChunkBytes"/>。</summary>
    public void WriteChunk(int chunkX, int chunkZ, NbtCompound chunk, int? timestamp = null)
        => WriteChunkBytes(chunkX, chunkZ, NbtWriter.Write(chunk, ""), timestamp);

    /// <summary>
    /// 写入未压缩的区块 NBT 字节：沿用原压缩类型（1/2/3）重新压缩；原来是 LZ4/自定义或新区块用 zlib。
    /// timestamp 为 null 时取当前时间。只改内存，Save 时落盘。
    /// </summary>
    public void WriteChunkBytes(int chunkX, int chunkZ, byte[] nbt, int? timestamp = null)
    {
        int i = SlotIndex(chunkX, chunkZ);
        Slot? old = _slots[i];
        byte compression = old != null && (old.Compression == CompressionGzip || old.Compression == CompressionZlib || old.Compression == CompressionNone)
            ? old.Compression
            : CompressionZlib;
        _slots[i] = new Slot
        {
            Compression = compression,
            External = old?.External ?? false,
            Payload = Compress(compression, nbt),
            Timestamp = timestamp ?? (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Dirty = true,
        };
    }

    /// <summary>删除区块（Save 时同时删掉它的 .mcc）。</summary>
    public bool RemoveChunk(int chunkX, int chunkZ)
    {
        int i = SlotIndex(chunkX, chunkZ);
        if (_slots[i] == null)
        {
            return false;
        }
        _slots[i] = null;
        return true;
    }

    /// <summary>
    /// 写回磁盘：紧凑排扇区，临时文件 + Flush(true) + 原子替换。path 为 null 写回原路径；
    /// 写到别的路径时，外置区块的 .mcc 也一并写到新目录。
    /// </summary>
    public void Save(string? path = null)
    {
        string target = System.IO.Path.GetFullPath(path ?? Path);
        string? dir = System.IO.Path.GetDirectoryName(target);
        if (string.IsNullOrEmpty(dir))
        {
            throw new IOException("无法确定 region 文件所在目录：" + target);
        }
        Directory.CreateDirectory(dir);
        bool sameDir = string.Equals(dir, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)), StringComparison.Ordinal);
        (int rx, int rz, bool hasCoords) = ParseName(target);

        byte[] header = new byte[SectorSize * 2];
        List<byte[]> blobs = new List<byte[]>();
        List<string> staleMcc = new List<string>();
        bool[] externalAfter = new bool[ChunkCount];
        int nextSector = 2;
        for (int i = 0; i < ChunkCount; i++)
        {
            Slot? slot = _slots[i];
            string mcc = hasCoords ? ExternalPath(dir, rx, rz, i) : "";
            if (slot == null)
            {
                if (hasCoords && File.Exists(mcc))
                {
                    staleMcc.Add(mcc);
                }
                continue;
            }
            bool external = slot.Dirty ? (slot.Payload.Length + 5 + SectorSize - 1) / SectorSize >= MaxInlineSectors : slot.External;
            externalAfter[i] = external;
            byte[] blob;
            if (external)
            {
                if (!hasCoords)
                {
                    throw new InvalidDataException(Fmt("区块 ({0}, {1}) 需要外置到 .mcc，但文件名 {2} 不是 r.<x>.<z>.mca，算不出区块坐标", i & 31, i >> 5, target));
                }
                if (slot.Dirty || !slot.External || !sameDir || !File.Exists(mcc))
                {
                    WriteAtomic(mcc, slot.Payload);
                }
                blob = new byte[5];
                WriteI32(blob, 0, 1);
                blob[4] = (byte)(slot.Compression | ExternalFlag);
            }
            else
            {
                if (hasCoords && File.Exists(mcc))
                {
                    staleMcc.Add(mcc);
                }
                blob = new byte[slot.Payload.Length + 5];
                WriteI32(blob, 0, slot.Payload.Length + 1);
                blob[4] = slot.Compression;
                Buffer.BlockCopy(slot.Payload, 0, blob, 5, slot.Payload.Length);
            }
            int sectors = (blob.Length + SectorSize - 1) / SectorSize;
            WriteI32(header, i * 4, (nextSector << 8) | sectors);
            WriteI32(header, SectorSize + i * 4, slot.Timestamp);
            nextSector += sectors;
            blobs.Add(blob);
        }

        string tmp = target + ".tmp";
        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(header, 0, header.Length);
            foreach (byte[] blob in blobs)
            {
                fs.Write(blob, 0, blob.Length);
                int pad = (SectorSize - blob.Length % SectorSize) % SectorSize;
                if (pad > 0)
                {
                    fs.Write(new byte[pad], 0, pad);
                }
            }
            fs.Flush(true);
        }
        Utils.OsReplace(tmp, target);
        foreach (string stale in staleMcc)
        {
            File.Delete(stale);
        }
        for (int i = 0; i < ChunkCount; i++)
        {
            Slot? slot = _slots[i];
            if (slot == null)
            {
                continue;
            }
            slot.External = externalAfter[i];
            slot.Dirty = false;
        }
        Path = target;
    }

    /// <summary>按压缩类型解压。</summary>
    public static byte[] Decompress(byte compression, byte[] payload)
    {
        switch (compression)
        {
            case CompressionNone:
                return (byte[])payload.Clone();
            case CompressionGzip:
            {
                using MemoryStream ms = new MemoryStream();
                using (GZipStream gz = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress))
                {
                    gz.CopyTo(ms);
                }
                return ms.ToArray();
            }
            case CompressionZlib:
            {
                using MemoryStream ms = new MemoryStream();
                using (ZLibStream z = new ZLibStream(new MemoryStream(payload), CompressionMode.Decompress))
                {
                    z.CopyTo(ms);
                }
                return ms.ToArray();
            }
            case CompressionLz4:
                throw new NotSupportedException("区块使用 LZ4 压缩（类型 4），时光机暂不支持");
            case CompressionCustom:
                throw new NotSupportedException("区块使用自定义压缩算法（类型 127），时光机暂不支持");
            default:
                throw new InvalidDataException("未知的区块压缩类型 " + compression);
        }
    }

    /// <summary>按压缩类型压缩（只支持 1/2/3）。</summary>
    public static byte[] Compress(byte compression, byte[] nbt)
    {
        switch (compression)
        {
            case CompressionNone:
                return (byte[])nbt.Clone();
            case CompressionGzip:
            {
                using MemoryStream ms = new MemoryStream();
                using (GZipStream gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    gz.Write(nbt, 0, nbt.Length);
                }
                return ms.ToArray();
            }
            case CompressionZlib:
            {
                using MemoryStream ms = new MemoryStream();
                using (ZLibStream z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                {
                    z.Write(nbt, 0, nbt.Length);
                }
                return ms.ToArray();
            }
            default:
                throw new NotSupportedException("不支持写出压缩类型 " + compression);
        }
    }

    /// <summary>外置区块文件路径：同目录 c.&lt;区块X&gt;.&lt;区块Z&gt;.mcc。</summary>
    private string ExternalPath(int slot)
    {
        if (!HasRegionCoords)
        {
            throw new InvalidDataException(Fmt("region 文件 {0} 的区块 ({1}, {2}) 外置到 .mcc，但文件名不是 r.<x>.<z>.mca，算不出区块坐标", Path, slot & 31, slot >> 5));
        }
        string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) ?? ".";
        return ExternalPath(dir, RegionX, RegionZ, slot);
    }

    private static string ExternalPath(string dir, int rx, int rz, int slot)
    {
        int cx = rx * 32 + (slot & 31);
        int cz = rz * 32 + (slot >> 5);
        return System.IO.Path.Combine(dir, "c." + cx.ToString(CultureInfo.InvariantCulture) + "." + cz.ToString(CultureInfo.InvariantCulture) + ".mcc");
    }

    /// <summary>从 r.&lt;x&gt;.&lt;z&gt;.mca 解析 region 坐标。</summary>
    private static (int X, int Z, bool Ok) ParseName(string path)
    {
        string[] parts = System.IO.Path.GetFileName(path).Split('.');
        if (parts.Length == 4 && parts[0] == "r" && parts[3] == "mca"
            && int.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int z))
        {
            return (x, z, true);
        }
        return (0, 0, false);
    }

    private static void WriteAtomic(string path, byte[] data)
    {
        string tmp = path + ".tmp";
        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data, 0, data.Length);
            fs.Flush(true);
        }
        Utils.OsReplace(tmp, path);
    }

    private static int ReadI32(byte[] d, int p) => (d[p] << 24) | (d[p + 1] << 16) | (d[p + 2] << 8) | d[p + 3];

    private static void WriteI32(byte[] d, int p, int v)
    {
        d[p] = (byte)(v >> 24);
        d[p + 1] = (byte)(v >> 16);
        d[p + 2] = (byte)(v >> 8);
        d[p + 3] = (byte)v;
    }

    private static string Fmt(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}
