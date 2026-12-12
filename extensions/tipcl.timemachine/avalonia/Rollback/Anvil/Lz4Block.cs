// Minecraft 的 compression==4 落盘的是 lz4-java 的 LZ4BlockOutputStream 块流，不是 LZ4 Frame，
// 也不是裸单块：每块 21 字节头 = ASCII "LZ4Block" + token（高 4 位 0x10=原样 / 0x20=LZ4，
// 低 4 位块大小档位）+ 压缩长度 / 原始长度 / XXHash32(seed 0x9747b28c) 三个小端 int，
// 原始数据按 64 KiB 切块，末尾再补一个长度全 0 的空块收尾。只实现裸块解不开真实存档，
// 所以两层都放在这里：Compress/Decompress 是块流，RegionFile 走这一层；
// CompressRaw/DecompressRaw 是标准 LZ4 block（测试、排障和第三方裸块数据用）。
using System;
using System.Buffers.Binary;
using System.IO;

namespace TipCL.Core.Launcher.Rollback.Anvil;

public static class Lz4Block
{
    /// <summary>解压输出总量上限（裸块与整条块流都按它算，与 NbtIo.MaxDecodedBytes 一致）；超限当坏区块。</summary>
    public const int MaxOutputBytes = 64 << 20;

    private const int BlockSize = 1 << 16;
    private const int MagicLength = 8;
    private const int HeaderLength = 21;
    private const byte CompressionLevel = 6;
    private const int MethodRaw = 0x10;
    private const int MethodLz4 = 0x20;
    private const uint ChecksumSeed = 0x9747b28c;
    private const int MinMatch = 4;
    private const int LastLiterals = 5;
    private const int MatchFindLimit = 12;

    /// <summary>块头校验字段的有效位（见 DecompressBlockStream 里的说明）。</summary>
    private const uint ChecksumMask = 0x0FFFFFFF;

    private static readonly byte[] Magic = "LZ4Block"u8.ToArray();

    /// <summary>按 Minecraft 的块流格式压缩；空输入也带收尾空块，游戏端才认。</summary>
    public static byte[] Compress(ReadOnlySpan<byte> data)
    {
        using MemoryStream output = new MemoryStream(data.Length + 64);
        int offset = 0;
        while (offset < data.Length)
        {
            int length = Math.Min(BlockSize, data.Length - offset);
            ReadOnlySpan<byte> block = data.Slice(offset, length);
            byte[] compressed = CompressRaw(block);
            if (compressed.Length < length)
            {
                WriteBlockHeader(output, MethodLz4, compressed.Length, length, XxHash32(block));
                output.Write(compressed);
            }
            else
            {
                // 压不动就写原样块，lz4-java 也是这个取舍。
                WriteBlockHeader(output, MethodRaw, length, length, XxHash32(block));
                output.Write(block);
            }
            offset += length;
        }
        WriteBlockHeader(output, MethodRaw, 0, 0, 0);
        return output.ToArray();
    }

    /// <summary>解块流；不以 "LZ4Block" 开头的载荷按裸 block 处理，兼容第三方直接存裸块的实现。</summary>
    public static byte[] Decompress(ReadOnlySpan<byte> payload)
        => LooksLikeBlockStream(payload) ? DecompressBlockStream(payload) : DecodeRaw(payload, -1);

    /// <summary>标准 LZ4 block 压缩（不带任何容器头）。</summary>
    public static byte[] CompressRaw(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return new byte[] { 0 };
        if (data.Length > MaxOutputBytes) throw new ArgumentOutOfRangeException(nameof(data), "LZ4: 输入过长");

        byte[] output = new byte[data.Length + data.Length / 255 + 16];
        int[] table = new int[1 << 16];
        Array.Fill(table, -1);

        int op = 0;
        int anchor = 0;
        int pos = 0;
        int matchFindLimit = data.Length - MatchFindLimit;
        int matchLimit = data.Length - LastLiterals;

        while (pos < matchFindLimit)
        {
            uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4));
            int slot = (int)(sequence * 2654435761u >> 16);
            int candidate = table[slot];
            table[slot] = pos;
            if (candidate < 0
                || pos - candidate > 0xFFFF
                || BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(candidate, 4)) != sequence)
            {
                pos++;
                continue;
            }

            int matchLength = MinMatch;
            int maxLength = matchLimit - pos;
            // 允许自重叠：解码端按字节复制，重复串才能压得动。
            while (matchLength < maxLength && data[candidate + matchLength] == data[pos + matchLength])
            {
                matchLength++;
            }

            int literalLength = pos - anchor;
            int literalNibble = Math.Min(literalLength, 15);
            int matchNibble = Math.Min(matchLength - MinMatch, 15);
            output[op++] = (byte)((literalNibble << 4) | matchNibble);
            if (literalNibble == 15) op = WriteExtendedLength(output, op, literalLength - 15);
            data.Slice(anchor, literalLength).CopyTo(output.AsSpan(op));
            op += literalLength;

            int distance = pos - candidate;
            output[op++] = (byte)distance;
            output[op++] = (byte)(distance >> 8);
            if (matchNibble == 15) op = WriteExtendedLength(output, op, matchLength - MinMatch - 15);

            anchor = pos + matchLength;
            pos = anchor;
        }

        int lastLiterals = data.Length - anchor;
        int lastNibble = Math.Min(lastLiterals, 15);
        output[op++] = (byte)(lastNibble << 4);
        if (lastNibble == 15) op = WriteExtendedLength(output, op, lastLiterals - 15);
        data.Slice(anchor, lastLiterals).CopyTo(output.AsSpan(op));
        op += lastLiterals;

        if (op != output.Length) Array.Resize(ref output, op);
        return output;
    }

    /// <summary>标准 LZ4 block 解压；长度靠 token 自描述，输出上限 <see cref="MaxOutputBytes"/>。</summary>
    public static byte[] DecompressRaw(ReadOnlySpan<byte> payload) => DecodeRaw(payload, -1);

    // ————— 块流 —————

    private static bool LooksLikeBlockStream(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < HeaderLength) return false;
        if (!payload.Slice(0, MagicLength).SequenceEqual(Magic)) return false;
        int method = payload[MagicLength] & 0xF0;
        if (method != MethodRaw && method != MethodLz4) return false;
        int level = 10 + (payload[MagicLength] & 0x0F);
        int originalLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(MagicLength + 5, 4));
        return originalLength >= 0 && originalLength <= 1 << level;
    }

    private static byte[] DecompressBlockStream(ReadOnlySpan<byte> payload)
    {
        using MemoryStream output = new MemoryStream(payload.Length);
        int pos = 0;
        while (pos < payload.Length)
        {
            if (payload.Length - pos < HeaderLength) throw new InvalidDataException("LZ4: 块头被截断");
            if (!payload.Slice(pos, MagicLength).SequenceEqual(Magic)) throw new InvalidDataException("LZ4: 块标记错误");

            int token = payload[pos + MagicLength] & 0xFF;
            int method = token & 0xF0;
            int level = 10 + (token & 0x0F);
            int compressedLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(pos + 9, 4));
            int originalLength = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(pos + 13, 4));
            int checksum = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(pos + 17, 4));
            pos += HeaderLength;

            if (method != MethodRaw && method != MethodLz4) throw new InvalidDataException("LZ4: 未知块算法");
            if (originalLength < 0
                || compressedLength < 0
                || originalLength > 1 << level
                || (originalLength == 0) != (compressedLength == 0)
                || (method == MethodRaw && originalLength != compressedLength))
            {
                throw new InvalidDataException("LZ4: 块头字段非法");
            }
            if (originalLength == 0)
            {
                if (checksum != 0) throw new InvalidDataException("LZ4: 收尾块校验值非 0");
                break;
            }
            if (output.Length + originalLength > MaxOutputBytes) throw new InvalidDataException("LZ4: 解压总量超过上限"); // i18n:ignore(日志)
            if (payload.Length - pos < compressedLength) throw new InvalidDataException("LZ4: 块数据被截断");

            ReadOnlySpan<byte> block = payload.Slice(pos, compressedLength);
            pos += compressedLength;
            byte[] decoded = method == MethodRaw ? block.ToArray() : DecodeRaw(block, originalLength);
            // 头的校验字段只有 28 位有效（lz4-java 写的是 hash & 0x0FFFFFFF）：拿真实 26.3
            // 服务端（region-file-compression=lz4）生成的 900 个区块验过，全量比对只有 1/16
            // 碰巧高位为 0 的能过。这里按同样口径比与写，读写两边自洽，也和游戏一致。
            if ((XxHash32(decoded) & ChecksumMask) != ((uint)checksum & ChecksumMask))
                throw new InvalidDataException("LZ4: 块校验失败");
            output.Write(decoded, 0, decoded.Length);
        }
        return output.ToArray();
    }

    private static void WriteBlockHeader(Stream output, int method, int compressedLength, int originalLength, uint checksum)
    {
        Span<byte> header = stackalloc byte[HeaderLength];
        Magic.CopyTo(header);
        header[MagicLength] = (byte)(method | CompressionLevel);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(9, 4), compressedLength);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(13, 4), originalLength);
        BinaryPrimitives.WriteInt32LittleEndian(header.Slice(17, 4), (int)(checksum & ChecksumMask));
        output.Write(header);
    }

    // ————— 裸块 —————

    /// <summary>expectedLength 为 -1 表示长度未知，按需扩容；否则必须精确等于它。</summary>
    private static byte[] DecodeRaw(ReadOnlySpan<byte> source, int expectedLength)
    {
        int limit = expectedLength >= 0 ? expectedLength : MaxOutputBytes;
        int capacity = expectedLength >= 0
            ? expectedLength
            : (int)Math.Min(limit, Math.Max(256L, (long)source.Length * 3));
        byte[] output = new byte[capacity];
        int sp = 0;
        int dp = 0;
        while (sp < source.Length)
        {
            byte token = source[sp++];
            int literal = token >> 4;
            if (literal == 15) literal += ReadExtendedLength(source, ref sp, limit - dp);
            if (literal > limit - dp) throw new InvalidDataException("LZ4: literal 长度超出上限");
            if (literal > source.Length - sp) throw new InvalidDataException("LZ4: literal 数据被截断");
            Grow(ref output, dp + literal, limit);
            source.Slice(sp, literal).CopyTo(output.AsSpan(dp));
            sp += literal;
            dp += literal;

            if (sp == source.Length) break;

            if (source.Length - sp < 2) throw new InvalidDataException("LZ4: offset 被截断");
            int offset = source[sp] | (source[sp + 1] << 8);
            sp += 2;
            if (offset == 0 || offset > dp) throw new InvalidDataException("LZ4: 非法 offset " + offset);

            int match = token & 0x0F;
            if (match == 15) match += ReadExtendedLength(source, ref sp, limit - dp);
            match += MinMatch;
            if (match > limit - dp) throw new InvalidDataException("LZ4: match 长度超出上限");
            Grow(ref output, dp + match, limit);
            for (int i = 0; i < match; i++) output[dp + i] = output[dp - offset + i];
            dp += match;
        }

        if (expectedLength >= 0 && dp != expectedLength)
        {
            throw new InvalidDataException("LZ4: 解压长度不符，期望 " + expectedLength + "，实际 " + dp);
        }
        if (dp != output.Length) Array.Resize(ref output, dp);
        return output;
    }

    private static int ReadExtendedLength(ReadOnlySpan<byte> source, ref int pos, int limit)
    {
        int total = 0;
        while (true)
        {
            if (pos >= source.Length) throw new InvalidDataException("LZ4: 长度扩展被截断");
            int next = source[pos++];
            total += next;
            if (total > limit) throw new InvalidDataException("LZ4: 长度扩展超出上限");
            if (next != 255) return total;
        }
    }

    private static int WriteExtendedLength(byte[] output, int pos, int value)
    {
        while (value >= 255)
        {
            output[pos++] = 255;
            value -= 255;
        }
        output[pos++] = (byte)value;
        return pos;
    }

    private static void Grow(ref byte[] buffer, int needed, int limit)
    {
        if (needed <= buffer.Length) return;
        if (needed > limit) throw new InvalidDataException("LZ4: 解压结果超出上限（" + limit + " 字节）");
        int next = (int)Math.Min(limit, Math.Max((long)needed, (long)buffer.Length * 2));
        Array.Resize(ref buffer, next);
    }

    // ————— XXHash32（lz4-java 块流固定用 seed 0x9747b28c） —————

    /// <summary>internal 是为了让测试用独立实现生成的向量钉住校验和，不对外暴露。</summary>
    internal static uint XxHash32(ReadOnlySpan<byte> data)
    {
        const uint p1 = 2654435761u;
        const uint p2 = 2246822519u;
        const uint p3 = 3266489917u;
        const uint p4 = 668265263u;
        const uint p5 = 374761393u;

        int length = data.Length;
        int pos = 0;
        uint hash;
        if (length >= 16)
        {
            uint v1 = unchecked(ChecksumSeed + p1 + p2);
            uint v2 = unchecked(ChecksumSeed + p2);
            uint v3 = ChecksumSeed;
            uint v4 = unchecked(ChecksumSeed - p1);
            int last = length - 16;
            do
            {
                v1 = XxRound(v1, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)));
                pos += 4;
                v2 = XxRound(v2, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)));
                pos += 4;
                v3 = XxRound(v3, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)));
                pos += 4;
                v4 = XxRound(v4, BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)));
                pos += 4;
            } while (pos <= last);
            hash = RotateLeft(v1, 1) + RotateLeft(v2, 7) + RotateLeft(v3, 12) + RotateLeft(v4, 18);
        }
        else
        {
            hash = ChecksumSeed + p5;
        }

        hash += (uint)length;
        while (pos + 4 <= length)
        {
            hash += BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos, 4)) * p3;
            hash = RotateLeft(hash, 17) * p4;
            pos += 4;
        }
        while (pos < length)
        {
            hash += data[pos] * p5;
            hash = RotateLeft(hash, 11) * p1;
            pos++;
        }

        hash ^= hash >> 15;
        hash *= p2;
        hash ^= hash >> 13;
        hash *= p3;
        hash ^= hash >> 16;
        return hash;
    }

    private static uint XxRound(uint accumulator, uint input)
    {
        accumulator += input * 2246822519u;
        accumulator = RotateLeft(accumulator, 13);
        return accumulator * 2654435761u;
    }

    private static uint RotateLeft(uint value, int bits) => (value << bits) | (value >> (32 - bits));
}
