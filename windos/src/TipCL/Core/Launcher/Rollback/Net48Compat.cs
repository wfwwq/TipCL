// net48 垫片：源实现（net8.0）用到、.NET Framework 4.8 没有的 BCL API。
// 只放等价实现，不放业务逻辑：
//   * Zlib     —— System.IO.Compression.ZLibStream（.NET 6+）的 RFC1950 读写；
//   * BitOps   —— System.Numerics.BitOperations.LeadingZeroCount（.NET Core 3.0+）；
//   * Hash     —— System.HashCode.Combine（.NET Core 2.1+，net48 只有 Microsoft.Bcl.HashCode 包）；
//   * BitCast  —— BitConverter.Int32BitsToSingle / SingleToInt32Bits（.NET Core 2.0+）；
//   * StreamSpan.Write —— Stream.Write(ReadOnlySpan<byte>)（netstandard2.1）；
//   * Files.MoveOverwrite —— File.Move(src, dst, overwrite)（.NET Core 3.0+）。
using System;
using System.IO;
using System.IO.Compression;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>RFC1950 zlib：2 字节头（CMF/FLG）+ raw deflate + 大端 Adler-32。</summary>
internal static class Zlib
{
    private const byte CMF = 0x78;
    private const byte FLG = 0x9C;

    /// <summary>压缩成标准 zlib 流（游戏与源实现的 ZLibStream 都能直接读）。</summary>
    public static byte[] Compress(byte[] data)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        using MemoryStream ms = new MemoryStream(data.Length + 64);
        ms.WriteByte(CMF);
        ms.WriteByte(FLG);
        using (DeflateStream deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data, 0, data.Length);
        }
        uint adler = Adler32(data, 0, data.Length);
        ms.WriteByte((byte)(adler >> 24));
        ms.WriteByte((byte)(adler >> 16));
        ms.WriteByte((byte)(adler >> 8));
        ms.WriteByte((byte)adler);
        return ms.ToArray();
    }

    /// <summary>解压 zlib 流；头/校验不合法抛 InvalidDataException。</summary>
    public static byte[] Decompress(byte[] payload)
    {
        if (payload == null) throw new ArgumentNullException(nameof(payload));
        return Decompress(payload, 0, payload.Length);
    }

    public static byte[] Decompress(byte[] payload, int offset, int count)
    {
        if (payload == null) throw new ArgumentNullException(nameof(payload));
        if (offset < 0 || count < 0 || offset + count > payload.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count < 6) throw new InvalidDataException("zlib: 数据过短");
        int cmf = payload[offset];
        int flg = payload[offset + 1];
        if ((cmf & 0x0F) != 8) throw new InvalidDataException("zlib: 不支持的压缩方法 " + (cmf & 0x0F));
        if (((cmf << 8) | flg) % 31 != 0) throw new InvalidDataException("zlib: 头部校验失败");
        if ((flg & 0x20) != 0) throw new InvalidDataException("zlib: 不支持预置字典");

        byte[] output;
        using (MemoryStream input = new MemoryStream(payload, offset + 2, count - 2, writable: false))
        using (DeflateStream deflate = new DeflateStream(input, CompressionMode.Decompress))
        using (MemoryStream ms = new MemoryStream(Math.Max(256, count * 4)))
        {
            deflate.CopyTo(ms);
            output = ms.ToArray();
        }

        int trailer = offset + count - 4;
        uint expected = ((uint)payload[trailer] << 24) | ((uint)payload[trailer + 1] << 16)
            | ((uint)payload[trailer + 2] << 8) | payload[trailer + 3];
        uint actual = Adler32(output, 0, output.Length);
        if (expected != actual) throw new InvalidDataException("zlib: Adler-32 校验失败");
        return output;
    }

    public static uint Adler32(byte[] data, int offset, int count)
    {
        uint a = 1, b = 0;
        int end = offset + count;
        for (int i = offset; i < end; i++)
        {
            a = (a + data[i]) % 65521;
            b = (b + a) % 65521;
        }
        return (b << 16) | a;
    }
}

internal static class BitOps
{
    /// <summary>uint 的前导零位数，等价于 BitOperations.LeadingZeroCount。</summary>
    public static int LeadingZeroCount(uint value)
    {
        if (value == 0) return 32;
        int n = 0;
        if ((value & 0xFFFF0000u) == 0) { n += 16; value <<= 16; }
        if ((value & 0xFF000000u) == 0) { n += 8; value <<= 8; }
        if ((value & 0xF0000000u) == 0) { n += 4; value <<= 4; }
        if ((value & 0xC0000000u) == 0) { n += 2; value <<= 2; }
        if ((value & 0x80000000u) == 0) { n += 1; }
        return n;
    }
}

internal static class Hash
{
    public static int Combine(int a, int b, int c, int d)
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + a;
            h = h * 31 + b;
            h = h * 31 + c;
            h = h * 31 + d;
            return h;
        }
    }

    public static int Combine(string a, int b, int c, int d)
    {
        unchecked
        {
            int h = 17;
            h = h * 31 + (a == null ? 0 : a.GetHashCode());
            h = h * 31 + b;
            h = h * 31 + c;
            h = h * 31 + d;
            return h;
        }
    }
}

internal static class BitCast
{
    public static float Int32BitsToSingle(int value) => BitConverter.ToSingle(BitConverter.GetBytes(value), 0);

    public static int SingleToInt32Bits(float value) => BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
}

internal static class StreamExtensions
{
    /// <summary>等价于 netstandard2.1 的 Stream.Write(ReadOnlySpan&lt;byte&gt;)。</summary>
    public static void Write(this Stream stream, ReadOnlySpan<byte> data)
    {
        byte[] buffer = new byte[data.Length];
        data.CopyTo(buffer);
        stream.Write(buffer, 0, buffer.Length);
    }
}

internal static class Files
{
    /// <summary>等价于 File.Move(src, dst, overwrite: true)。</summary>
    public static void MoveOverwrite(string source, string destination)
    {
        if (File.Exists(destination)) File.Replace(source, destination, null);
        else File.Move(source, destination);
    }
}
