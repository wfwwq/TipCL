// .mca 区域文件读写（Anvil 格式，§4 Anvil/RegionFile.cs）。
// 布局：前 4 KiB = 1024 个位置项（3 字节大端扇区偏移 + 1 字节扇区数），
// 接着 4 KiB = 1024 个时间戳（int32 大端，Unix 秒），扇区固定 4096 字节。
// 区块载荷 = int32 大端长度（含后面的压缩类型字节）+ 1 字节压缩类型 + 数据。
// 压缩类型低 7 位：1=gzip、2=zlib、3=未压缩、4=LZ4（本层只识别、不实现）；
// 0x80 位置位表示数据外置在 c.<chunkX>.<chunkZ>.mcc（chunkX = regionX*32 + localX）。
// 每个实例只服务一个线程，内部不加锁；Dispose 不自动保存。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace TipCL.Core.Launcher.Rollback.Anvil;

public sealed class RegionFile : IDisposable
{
    /// <summary>扇区大小。</summary>
    public const int SectorSize = 4096;

    private const int HeaderSectors = 2;
    private const int ChunkCount = 1024;

    private readonly int[] _offsets = new int[ChunkCount];
    private readonly byte[] _sectorCounts = new byte[ChunkCount];
    private readonly int[] _timestamps = new int[ChunkCount];
    private readonly PendingChunk?[] _pending = new PendingChunk?[ChunkCount];

    private string _path = "";
    private int _regionX;
    private int _regionZ;
    private FileStream? _stream;
    private bool _disposed;

    private sealed class PendingChunk
    {
        public byte[] Nbt = Array.Empty<byte>();
        public byte Compression;
        public int Timestamp;
    }

    private sealed class SaveEntry
    {
        public int Index;
        public byte[] Payload = Array.Empty<byte>();
        public byte Type;
        public int Timestamp;
        public bool External;
        public int OffsetSectors;
        public int SectorCount;
    }

    /// <summary>当前文件路径（Save 到别的路径后会更新）。</summary>
    public string Path => _path;

    /// <summary>打开区域文件；不存在时建一个只有空头的文件。</summary>
    public static RegionFile Open(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new ArgumentException("区域文件路径不能为空", nameof(path));
        RegionFile f = new RegionFile();
        f._path = System.IO.Path.GetFullPath(path);
        ParseRegionCoords(f._path, out f._regionX, out f._regionZ);
        f.Load();
        return f;
    }

    /// <summary>该位置是否有区块（不校验数据是否可解压）。</summary>
    public bool HasChunk(int localX, int localZ)
    {
        ThrowIfDisposed();
        int i = Index(localX, localZ);
        return _pending[i] != null || _offsets[i] != 0;
    }

    /// <summary>压缩类型原样返回（含 0x80 外置位）；没有区块返回 0。</summary>
    public byte CompressionType(int localX, int localZ)
    {
        ThrowIfDisposed();
        int i = Index(localX, localZ);
        PendingChunk? p = _pending[i];
        if (p != null) return p.Compression;
        if (_offsets[i] == 0) return 0;
        EnsureStream();
        byte[] one = new byte[1];
        ReadAt(_stream!, (long)_offsets[i] * SectorSize + 4, one);
        return one[0];
    }

    /// <summary>整个文件里是否出现 LZ4 区块（供整档判断，不做解压）。</summary>
    public bool HasLz4
    {
        get
        {
            ThrowIfDisposed();
            for (int i = 0; i < ChunkCount; i++)
            {
                byte type;
                if (_pending[i] != null)
                {
                    type = _pending[i]!.Compression;
                }
                else if (_offsets[i] != 0)
                {
                    EnsureStream();
                    byte[] one = new byte[1];
                    ReadAt(_stream!, (long)_offsets[i] * SectorSize + 4, one);
                    type = one[0];
                }
                else
                {
                    continue;
                }
                if ((type & 0x7F) == 4) return true;
            }
            return false;
        }
    }

    /// <summary>读区块并解压；没有区块返回 null。LZ4 抛 NotSupportedException("LZ4")。</summary>
    public byte[]? ReadChunkRaw(int localX, int localZ)
    {
        ThrowIfDisposed();
        int i = Index(localX, localZ);
        PendingChunk? p = _pending[i];
        if (p != null) return (byte[])p.Nbt.Clone();
        if (_offsets[i] == 0) return null;

        EnsureStream();
        long pos = (long)_offsets[i] * SectorSize;
        if (_offsets[i] + _sectorCounts[i] > _stream!.Length / SectorSize)
        {
            throw new InvalidDataException("区域文件位置项越界");
        }
        byte[] head = new byte[5];
        ReadAt(_stream, pos, head);
        int length = BinaryPrimitives.ReadInt32BigEndian(head);
        byte type = head[4];
        if (length < 1) throw new InvalidDataException("区块长度非法: " + length);
        if (length > _sectorCounts[i] * SectorSize - 4) throw new InvalidDataException("区块长度超出扇区数");

        int compression = type & 0x7F;
        if ((type & 0x80) != 0)
        {
            string ext = ExternalPath(_regionX * 32 + localX, _regionZ * 32 + localZ);
            if (!File.Exists(ext)) throw new InvalidDataException("外置区块文件不存在: " + ext);
            return Decompress(compression, File.ReadAllBytes(ext));
        }
        byte[] payload = new byte[length - 1];
        ReadAt(_stream, pos + 5, payload);
        return Decompress(compression, payload);
    }

    /// <summary>写一个区块；nbt 是未压缩的大端 NBT，compressionType 可带 0x80 表示外置。</summary>
    public void SetChunk(int localX, int localZ, byte[] nbt, byte compressionType = 2)
    {
        ThrowIfDisposed();
        if (nbt == null) throw new ArgumentNullException(nameof(nbt));
        int i = Index(localX, localZ);
        int compression = compressionType & 0x7F;
        if (compression == 4) throw new NotSupportedException("LZ4");
        if (compression != 1 && compression != 2 && compression != 3)
        {
            throw new NotSupportedException("压缩类型 " + compression);
        }
        _pending[i] = new PendingChunk
        {
            Nbt = (byte[])nbt.Clone(),
            Compression = compressionType,
            Timestamp = NowSeconds(),
        };
    }

    /// <summary>整个文件重新紧凑排扇区并原子替换；targetPath 为空表示写回当前路径。</summary>
    public void Save(string? targetPath = null)
    {
        ThrowIfDisposed();
        string target = System.IO.Path.GetFullPath(string.IsNullOrEmpty(targetPath) ? _path : targetPath!);
        ParseRegionCoords(target, out int targetX, out int targetZ);

        List<SaveEntry> entries = new List<SaveEntry>();
        for (int i = 0; i < ChunkCount; i++)
        {
            PendingChunk? p = _pending[i];
            if (p != null)
            {
                entries.Add(new SaveEntry
                {
                    Index = i,
                    Payload = Compress(p.Compression, p.Nbt),
                    Type = p.Compression,
                    Timestamp = p.Timestamp,
                });
            }
            else if (_offsets[i] != 0)
            {
                entries.Add(LoadEntry(i));
            }
        }

        int sector = HeaderSectors;
        foreach (SaveEntry e in entries)
        {
            e.External = (e.Type & 0x80) != 0;
            e.OffsetSectors = sector;
            // 载荷 = 4 字节长度 + 1 字节压缩类型 + data，所以是 L+5 而不是 L+4。
            e.SectorCount = e.External ? 1 : (e.Payload.Length + 5 + SectorSize - 1) / SectorSize;
            if (e.SectorCount > 255)
            {
                throw new InvalidDataException("区块 " + e.Index + " 需要 " + e.SectorCount + " 个扇区，超过 255");
            }
            sector += e.SectorCount;
            if (sector > 0xFFFFFF) throw new InvalidDataException("区域文件超过 3 字节扇区偏移上限");
        }

        byte[] header = new byte[SectorSize * HeaderSectors];
        foreach (SaveEntry e in entries)
        {
            int loc = (e.OffsetSectors << 8) | e.SectorCount;
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(e.Index * 4, 4), loc);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(SectorSize + e.Index * 4, 4), e.Timestamp);
        }

        string? dir = System.IO.Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = target + ".tmp";
        byte[] zeros = new byte[SectorSize];
        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(header, 0, header.Length);
            foreach (SaveEntry e in entries)
            {
                long pos = (long)e.OffsetSectors * SectorSize;
                if (fs.Position > pos) throw new InvalidOperationException("区域文件扇区分配错误");
                Pad(fs, pos - fs.Position, zeros);

                byte[] head = new byte[5];
                BinaryPrimitives.WriteInt32BigEndian(head, e.External ? 1 : e.Payload.Length + 1);
                head[4] = e.Type;
                fs.Write(head, 0, head.Length);
                if (!e.External) fs.Write(e.Payload, 0, e.Payload.Length);
                Pad(fs, (long)e.SectorCount * SectorSize - 5 - (e.External ? 0 : e.Payload.Length), zeros);
            }
            fs.Flush(true);
        }

        // 外置文件先落盘，再替换主文件：新位置项必须能找到它们。
        foreach (SaveEntry e in entries)
        {
            if (!e.External) continue;
            int lx = e.Index & 31;
            int lz = e.Index >> 5;
            WriteAllBytesAtomic(ExternalPathFor(target, targetX * 32 + lx, targetZ * 32 + lz), e.Payload);
        }

        CloseStream();
        if (File.Exists(target)) File.Replace(tmp, target, null);
        else File.Move(tmp, target);

        _path = target;
        _regionX = targetX;
        _regionZ = targetZ;
        Load();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseStream();
    }

    // ————— 内部 —————

    private static int Index(int localX, int localZ)
    {
        if (localX < 0 || localX > 31) throw new ArgumentOutOfRangeException(nameof(localX));
        if (localZ < 0 || localZ > 31) throw new ArgumentOutOfRangeException(nameof(localZ));
        return localX + localZ * 32;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(RegionFile));
    }

    private void EnsureStream()
    {
        ThrowIfDisposed();
        _stream ??= new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    private void CloseStream()
    {
        _stream?.Dispose();
        _stream = null;
    }

    private void Load()
    {
        string? dir = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (!File.Exists(_path)) File.WriteAllBytes(_path, new byte[SectorSize * HeaderSectors]);

        CloseStream();
        _stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        byte[] header = new byte[SectorSize * HeaderSectors];
        int total = 0;
        while (total < header.Length)
        {
            int n = _stream.Read(header, total, header.Length - total);
            if (n <= 0) break;
            total += n;
        }

        Array.Clear(_offsets, 0, ChunkCount);
        Array.Clear(_sectorCounts, 0, ChunkCount);
        Array.Clear(_timestamps, 0, ChunkCount);
        Array.Clear(_pending, 0, ChunkCount);
        for (int i = 0; i < ChunkCount; i++)
        {
            int loc = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(i * 4, 4));
            int offset = (loc >> 8) & 0xFFFFFF;
            int sectors = loc & 0xFF;
            if (sectors == 0 || offset < HeaderSectors) continue;
            _offsets[i] = offset;
            _sectorCounts[i] = (byte)sectors;
            _timestamps[i] = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(SectorSize + i * 4, 4));
        }
    }

    /// <summary>把磁盘上一个区块的压缩载荷原样读出来（Save 搬家用）。</summary>
    private SaveEntry LoadEntry(int i)
    {
        EnsureStream();
        if (_offsets[i] + _sectorCounts[i] > _stream!.Length / SectorSize)
        {
            throw new InvalidDataException("区域文件位置项越界");
        }
        long pos = (long)_offsets[i] * SectorSize;
        byte[] head = new byte[5];
        ReadAt(_stream, pos, head);
        int length = BinaryPrimitives.ReadInt32BigEndian(head);
        byte type = head[4];
        if (length < 1) throw new InvalidDataException("区块长度非法: " + length);
        if (length > _sectorCounts[i] * SectorSize - 4) throw new InvalidDataException("区块长度超出扇区数");

        byte[] payload;
        if ((type & 0x80) != 0)
        {
            string ext = ExternalPath(_regionX * 32 + (i & 31), _regionZ * 32 + (i >> 5));
            if (!File.Exists(ext)) throw new InvalidDataException("外置区块文件不存在: " + ext);
            payload = File.ReadAllBytes(ext);
        }
        else
        {
            payload = new byte[length - 1];
            ReadAt(_stream, pos + 5, payload);
        }
        return new SaveEntry { Index = i, Type = type, Timestamp = _timestamps[i], Payload = payload };
    }

    private static byte[] Compress(byte rawType, byte[] nbt)
    {
        switch (rawType & 0x7F)
        {
            case 1:
            {
                using MemoryStream ms = new MemoryStream();
                using (GZipStream gz = new GZipStream(ms, CompressionLevel.Optimal, true))
                {
                    gz.Write(nbt, 0, nbt.Length);
                }
                return ms.ToArray();
            }
            case 2:
            {
                using MemoryStream ms = new MemoryStream();
                using (ZLibStream zl = new ZLibStream(ms, CompressionLevel.Optimal, true))
                {
                    zl.Write(nbt, 0, nbt.Length);
                }
                return ms.ToArray();
            }
            case 3:
                return (byte[])nbt.Clone();
            case 4:
                throw new NotSupportedException("LZ4");
            default:
                throw new NotSupportedException("压缩类型 " + (rawType & 0x7F));
        }
    }

    private static byte[] Decompress(int compression, byte[] payload)
    {
        switch (compression)
        {
            case 1:
            {
                using MemoryStream input = new MemoryStream(payload, false);
                using GZipStream gz = new GZipStream(input, CompressionMode.Decompress);
                using MemoryStream output = new MemoryStream();
                gz.CopyTo(output);
                return output.ToArray();
            }
            case 2:
            {
                using MemoryStream input = new MemoryStream(payload, false);
                using ZLibStream zl = new ZLibStream(input, CompressionMode.Decompress);
                using MemoryStream output = new MemoryStream();
                zl.CopyTo(output);
                return output.ToArray();
            }
            case 3:
                return payload;
            case 4:
                throw new NotSupportedException("LZ4");
            default:
                throw new InvalidDataException("未知压缩类型 " + compression);
        }
    }

    private string ExternalPath(int chunkX, int chunkZ)
        => ExternalPathFor(_path, chunkX, chunkZ);

    private static string ExternalPathFor(string regionPath, int chunkX, int chunkZ)
    {
        string? dir = System.IO.Path.GetDirectoryName(regionPath);
        string name = "c." + chunkX.ToString(CultureInfo.InvariantCulture) + "."
            + chunkZ.ToString(CultureInfo.InvariantCulture) + ".mcc";
        return string.IsNullOrEmpty(dir) ? name : System.IO.Path.Combine(dir, name);
    }

    private static void WriteAllBytesAtomic(string path, byte[] data)
    {
        string tmp = path + ".tmp";
        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data, 0, data.Length);
            fs.Flush(true);
        }
        if (File.Exists(path)) File.Replace(tmp, path, null);
        else File.Move(tmp, path);
    }

    private static void ReadAt(Stream s, long position, byte[] buffer)
    {
        s.Position = position;
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer, total, buffer.Length - total);
            if (n <= 0) throw new InvalidDataException("区域文件越界");
            total += n;
        }
    }

    private static void Pad(Stream s, long count, byte[] zeros)
    {
        while (count > 0)
        {
            int n = (int)Math.Min(count, zeros.Length);
            s.Write(zeros, 0, n);
            count -= n;
        }
    }

    private static int NowSeconds()
        => (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>从 r.&lt;regionX&gt;.&lt;regionZ&gt;.mca 解出区域坐标；认不出按 0,0 处理。</summary>
    private static void ParseRegionCoords(string path, out int regionX, out int regionZ)
    {
        regionX = 0;
        regionZ = 0;
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        string[] parts = name.Split('.');
        if (parts.Length == 3
            && parts[0] == "r"
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z))
        {
            regionX = x;
            regionZ = z;
        }
    }
}
