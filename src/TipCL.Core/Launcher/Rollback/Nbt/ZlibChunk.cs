// 区块 zlib（RFC1950）的严格解码，Linux / Windows 两份完全一致：
//   * 2 字节头校验（方法 8、FCHECK、不支持预置字典）；
//   * 必须读到 deflate 流结束并通过 Adler-32：截断一半的流不再静默返回部分数据（net8 的 ZLibStream
//     遇到截断会这样），而是当坏区块；
//   * 允许 deflate 流后面有填充（旧版 Windows 实现把载荷最后 4 字节当校验和，尾部多几个 0 就失败）；
//   * 输出总量上限，超了当坏区块。
// 快路径：普通解压后最后 4 字节就是输出的 Adler-32（游戏写的区块都是这样）。
// 慢路径（只在对不上时）：逐字节喂给解压器，得到 deflate 流真正结束的位置，再按那里的 4 字节校验；
// 流没结束（截断）就找不到合法位置，报错。
using System;
using System.IO;
using System.IO.Compression;


namespace TipCL.Core.Launcher.Rollback.Nbt;

internal static class ZlibChunk
{
    /// <summary>解压 zlib 流；头/校验不合法、流被截断、超过 <paramref name="maxOutput"/> 都抛 InvalidDataException。</summary>
    public static byte[] Decompress(byte[] payload, int offset, int count, int maxOutput = NbtIo.MaxDecodedBytes)
    {
        if (payload == null) throw new ArgumentNullException(nameof(payload));
        if (offset < 0 || count < 0 || (long)offset + count > payload.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count < 6) throw new InvalidDataException("zlib: 数据过短");
        int cmf = payload[offset];
        int flg = payload[offset + 1];
        if ((cmf & 0x0F) != 8) throw new InvalidDataException("zlib: 不支持的压缩方法 " + (cmf & 0x0F));
        if (((cmf << 8) | flg) % 31 != 0) throw new InvalidDataException("zlib: 头部校验失败");
        if ((flg & 0x20) != 0) throw new InvalidDataException("zlib: 不支持预置字典");

        byte[] output;
        using (MemoryStream input = new MemoryStream(payload, offset + 2, count - 2, writable: false))
        using (DeflateStream deflate = new DeflateStream(input, CompressionMode.Decompress))
        {
            output = NbtIo.ReadAllCapped(deflate, maxOutput);
        }

        uint actual = Adler32(output, 0, output.Length);
        if (ReadTrailer(payload, offset + count - 4) == actual) return output;

        int end = DeflateEnd(payload, offset + 2, count - 2, maxOutput);
        for (int d = -2; d <= 1; d++)
        {
            int at = offset + 2 + end + d;
            if (at < offset + 2 || at + 4 > offset + count) continue;
            if (ReadTrailer(payload, at) == actual) return output;
        }
        throw new InvalidDataException("zlib: Adler-32 校验失败或数据被截断"); // i18n:ignore(日志)
    }

    public static uint Adler32(byte[] data, int offset, int count)
    {
        // 每 5552 字节取一次模（zlib 的 NMAX），结果与逐字节取模相同。
        uint a = 1, b = 0;
        int i = offset;
        int end = offset + count;
        while (i < end)
        {
            int stop = Math.Min(end, i + 5552);
            for (; i < stop; i++)
            {
                a += data[i];
                b += a;
            }
            a %= 65521;
            b %= 65521;
        }
        return (b << 16) | a;
    }

    private static uint ReadTrailer(byte[] payload, int at)
        => ((uint)payload[at] << 24) | ((uint)payload[at + 1] << 16) | ((uint)payload[at + 2] << 8) | payload[at + 3];

    /// <summary>deflate 数据实际占用的字节数（相对 <paramref name="start"/>）；流没有结束时等于全部长度。</summary>
    private static int DeflateEnd(byte[] payload, int start, int length, int maxOutput)
    {
        TrickleStream trickle = new TrickleStream(payload, start, length);
        using (DeflateStream deflate = new DeflateStream(trickle, CompressionMode.Decompress, leaveOpen: true))
        {
            byte[] sink = new byte[1 << 16];
            long total = 0;
            while (true)
            {
                int n = deflate.Read(sink, 0, sink.Length);
                if (n <= 0) break;
                total += n;
                if (total > maxOutput) throw new InvalidDataException("zlib: 解压后数据超过上限"); // i18n:ignore(日志)
            }
        }
        return trickle.Consumed;
    }

    /// <summary>每次 Read 只给 1 字节：解压器读不过头，结束时消耗的字节数就是 deflate 流的长度。</summary>
    private sealed class TrickleStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _start;
        private readonly int _length;
        private int _pos;

        public TrickleStream(byte[] data, int start, int length)
        {
            _data = data;
            _start = start;
            _length = length;
        }

        public int Consumed => _pos;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;

        public override long Position
        {
            get => _pos;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0 || _pos >= _length) return 0;
            buffer[offset] = _data[_start + _pos];
            _pos++;
            return 1;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
