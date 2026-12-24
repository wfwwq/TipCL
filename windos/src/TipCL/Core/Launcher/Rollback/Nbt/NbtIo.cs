// 大端 NBT 编解码（§4 Nbt/NbtIo.cs）。
// 目标是「Minecraft 写出的字节 → 树 → 同样的字节」，因此：
//   * Compound 按键的插入顺序写回（NbtCompound 本身有序）；
//   * List 的元素类型原样写回，空列表也写；
//   * 字符串用 Java Modified UTF-8（长度是字节数；U+0000 写 C0 80；增补平面按 CESU-8 写成两个代理）；
//   * float/double 按位读写，NaN 的载荷位不会被规范化；
//   * 根标签名固定写空串（Minecraft 的 level.dat / 区块根名都是空串，模型里没有位置保留它）。
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace TipCL.Core.Launcher.Rollback.Nbt;

public static class NbtIo
{
    /// <summary>递归深度上限，纯防御：正常区块 NBT 远小于它。</summary>
    private const int MaxDepth = 512;

    /// <summary>从字节数组读一棵 NBT 树（根必须是 Compound）。</summary>
    public static NbtTag Read(byte[] data, int offset = 0)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        return Read(data, offset, data.Length - offset);
    }

    /// <summary>把流的剩余内容当作一棵 NBT 树读（会先整体读入内存，长度校验才可靠）。</summary>
    public static NbtTag Read(Stream stream)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        using (MemoryStream ms = new MemoryStream())
        {
            stream.CopyTo(ms);
            return Read(ms.GetBuffer(), 0, checked((int)ms.Length));
        }
    }

    // servers.dat may be legacy gzip with ordinary UTF-8, or vanilla plain NBT.
    // Keep this compatibility local so world/chunk reading keeps its existing rules.
    internal static NbtTag ReadServerFile(Stream stream, bool legacyUtf8)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (ms.Length + count > 64L * 1024 * 1024)
                throw new InvalidDataException("servers.dat exceeds decoded size limit");
            ms.Write(buffer, 0, count);
        }
        return Read(ms.GetBuffer(), 0, checked((int)ms.Length), legacyUtf8 ? new UTF8Encoding(false, true) : null);
    }

    private static NbtTag Read(byte[] data, int offset, int count, Encoding? legacyStrings = null)
    {
        Reader r = new Reader(data, offset, count, legacyStrings);
        byte type = r.U8();
        if (type != (byte)NbtTagType.Compound)
        {
            throw new InvalidDataException("NBT 根标签必须是 Compound(10)，实际 " + type);
        }
        r.Str(); // 根名：模型没有这个字段；Minecraft 一律写空串
        return r.ReadCompoundPayload(0);
    }

    /// <summary>写一棵 NBT 树；根必须是 Compound。</summary>
    public static byte[] Write(NbtTag root)
    {
        using (MemoryStream ms = new MemoryStream())
        {
            Write(ms, root);
            return ms.ToArray();
        }
    }

    /// <summary>写一棵 NBT 树；根必须是 Compound。</summary>
    public static void Write(Stream stream, NbtTag root)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        if (root is not NbtCompound compound)
        {
            throw new ArgumentException("NBT 根标签必须是 Compound(10)", nameof(root));
        }
        stream.WriteByte((byte)NbtTagType.Compound);
        WriteString(stream, "");
        WriteCompoundPayload(stream, compound, 0);
    }

    /// <summary>读 gzip 压缩的 NBT（level.dat）。</summary>
    public static NbtTag ReadGzip(byte[] data)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        using (MemoryStream input = new MemoryStream(data, false))
        using (GZipStream gz = new GZipStream(input, CompressionMode.Decompress))
        {
            return Read(gz);
        }
    }

    /// <summary>写成 gzip 压缩的 NBT（只保证内容一致，gzip 头不追求与输入逐字节相同）。</summary>
    public static byte[] WriteGzip(NbtTag root)
    {
        using (MemoryStream ms = new MemoryStream())
        {
            using (GZipStream gz = new GZipStream(ms, CompressionLevel.Optimal, true))
            {
                Write(gz, root);
            }
            return ms.ToArray();
        }
    }

    /// <summary>读 zlib 压缩的 NBT（.mca 里最常见的压缩）。</summary>
    public static NbtTag ReadZlib(byte[] data)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        return Read(Zlib.Decompress(data));
    }

    /// <summary>写成 zlib 压缩的 NBT。</summary>
    public static byte[] WriteZlib(NbtTag root)
    {
        using (MemoryStream ms = new MemoryStream())
        {
            Write(ms, root);
            return Zlib.Compress(ms.ToArray());
        }
    }

    // ————— 读 —————

    private sealed class Reader
    {
        private readonly byte[] _d;
        private readonly int _end;
        private int _p;

        private readonly Encoding? _legacyStrings;

        public Reader(byte[] data, int offset, int count, Encoding? legacyStrings)
        {
            _legacyStrings = legacyStrings;
            _d = data;
            _p = offset;
            _end = offset + count;
        }

        private void Need(int n)
        {
            if (n < 0 || _p + n > _end) throw new InvalidDataException("NBT 越界");
        }

        public byte U8()
        {
            Need(1);
            return _d[_p++];
        }

        public short I16()
        {
            Need(2);
            short v = BinaryPrimitives.ReadInt16BigEndian(_d.AsSpan(_p, 2));
            _p += 2;
            return v;
        }

        public int I32()
        {
            Need(4);
            int v = BinaryPrimitives.ReadInt32BigEndian(_d.AsSpan(_p, 4));
            _p += 4;
            return v;
        }

        public long I64()
        {
            Need(8);
            long v = BinaryPrimitives.ReadInt64BigEndian(_d.AsSpan(_p, 8));
            _p += 8;
            return v;
        }

        public string Str()
        {
            int len = (ushort)I16();
            Need(len);
            string s;
            if (_legacyStrings == null) s = ModifiedUtf8.Decode(_d, _p, len);
            else
            {
                try { s = _legacyStrings.GetString(_d, _p, len); }
                catch (DecoderFallbackException) { s = ModifiedUtf8.Decode(_d, _p, len); }
            }
            _p += len;
            return s;
        }

        public NbtCompound ReadCompoundPayload(int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("NBT 嵌套过深");
            NbtCompound c = new NbtCompound();
            while (true)
            {
                byte type = U8();
                if (type == 0) break;
                if (type > (byte)NbtTagType.LongArray)
                {
                    throw new InvalidDataException("未知 NBT 类型 " + type);
                }
                string name = Str();
                c.Set(name, ReadPayload((NbtTagType)type, depth + 1));
            }
            return c;
        }

        private NbtTag ReadPayload(NbtTagType type, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("NBT 嵌套过深");
            switch (type)
            {
                case NbtTagType.Byte:
                    return new NbtByte((sbyte)U8());
                case NbtTagType.Short:
                    return new NbtShort(I16());
                case NbtTagType.Int:
                    return new NbtInt(I32());
                case NbtTagType.Long:
                    return new NbtLong(I64());
                case NbtTagType.Float:
                    return new NbtFloat(BitCast.Int32BitsToSingle(I32()));
                case NbtTagType.Double:
                    return new NbtDouble(BitConverter.Int64BitsToDouble(I64()));
                case NbtTagType.ByteArray:
                {
                    int n = I32();
                    if (n < 0) throw new InvalidDataException("NBT ByteArray 长度为负");
                    Need(n);
                    byte[] a = new byte[n];
                    Buffer.BlockCopy(_d, _p, a, 0, n);
                    _p += n;
                    return new NbtByteArray(a);
                }
                case NbtTagType.String:
                    return new NbtString(Str());
                case NbtTagType.List:
                {
                    NbtTagType et = (NbtTagType)U8();
                    int n = I32();
                    if (n < 0) throw new InvalidDataException("NBT List 长度为负");
                    if (et > NbtTagType.LongArray) throw new InvalidDataException("未知 NBT 类型 " + (byte)et);
                    if (n > 0 && et == NbtTagType.End)
                    {
                        throw new InvalidDataException("非空 List 的元素类型不能是 End");
                    }
                    NbtList list = new NbtList(et);
                    for (int i = 0; i < n; i++)
                    {
                        list.Items.Add(ReadPayload(et, depth + 1));
                    }
                    return list;
                }
                case NbtTagType.Compound:
                    return ReadCompoundPayload(depth);
                case NbtTagType.IntArray:
                {
                    int n = I32();
                    if (n < 0) throw new InvalidDataException("NBT IntArray 长度为负");
                    if (n > (_end - _p) / 4) throw new InvalidDataException("NBT 越界");
                    int[] a = new int[n];
                    for (int i = 0; i < n; i++)
                    {
                        a[i] = BinaryPrimitives.ReadInt32BigEndian(_d.AsSpan(_p, 4));
                        _p += 4;
                    }
                    return new NbtIntArray(a);
                }
                case NbtTagType.LongArray:
                {
                    int n = I32();
                    if (n < 0) throw new InvalidDataException("NBT LongArray 长度为负");
                    if (n > (_end - _p) / 8) throw new InvalidDataException("NBT 越界");
                    long[] a = new long[n];
                    for (int i = 0; i < n; i++)
                    {
                        a[i] = BinaryPrimitives.ReadInt64BigEndian(_d.AsSpan(_p, 8));
                        _p += 8;
                    }
                    return new NbtLongArray(a);
                }
                default:
                    throw new InvalidDataException("未知 NBT 类型 " + (byte)type);
            }
        }
    }

    // ————— 写 —————

    private static void WriteCompoundPayload(Stream s, NbtCompound c, int depth)
    {
        if (depth > MaxDepth) throw new InvalidDataException("NBT 嵌套过深");
        foreach (KeyValuePair<string, NbtTag> kv in c)
        {
            NbtTag tag = kv.Value ?? throw new InvalidDataException("NBT 键 " + kv.Key + " 的值为 null");
            s.WriteByte((byte)tag.Type);
            WriteString(s, kv.Key);
            WritePayload(s, tag, depth + 1);
        }
        s.WriteByte(0);
    }

    private static void WritePayload(Stream s, NbtTag tag, int depth)
    {
        if (depth > MaxDepth) throw new InvalidDataException("NBT 嵌套过深");
        Span<byte> buf = stackalloc byte[8];
        switch (tag.Type)
        {
            case NbtTagType.Byte:
                s.WriteByte((byte)(sbyte)((NbtByte)tag).Value);
                break;
            case NbtTagType.Short:
                BinaryPrimitives.WriteInt16BigEndian(buf, ((NbtShort)tag).Value);
                s.Write(buf.Slice(0, 2));
                break;
            case NbtTagType.Int:
                BinaryPrimitives.WriteInt32BigEndian(buf, ((NbtInt)tag).Value);
                s.Write(buf.Slice(0, 4));
                break;
            case NbtTagType.Long:
                BinaryPrimitives.WriteInt64BigEndian(buf, ((NbtLong)tag).Value);
                s.Write(buf.Slice(0, 8));
                break;
            case NbtTagType.Float:
                BinaryPrimitives.WriteInt32BigEndian(buf, BitCast.SingleToInt32Bits(((NbtFloat)tag).Value));
                s.Write(buf.Slice(0, 4));
                break;
            case NbtTagType.Double:
                BinaryPrimitives.WriteInt64BigEndian(buf, BitConverter.DoubleToInt64Bits(((NbtDouble)tag).Value));
                s.Write(buf.Slice(0, 8));
                break;
            case NbtTagType.ByteArray:
            {
                byte[] a = ((NbtByteArray)tag).Value;
                BinaryPrimitives.WriteInt32BigEndian(buf, a.Length);
                s.Write(buf.Slice(0, 4));
                s.Write(a, 0, a.Length);
                break;
            }
            case NbtTagType.String:
                WriteString(s, ((NbtString)tag).Value);
                break;
            case NbtTagType.List:
            {
                NbtList list = (NbtList)tag;
                s.WriteByte((byte)list.ElementType);
                BinaryPrimitives.WriteInt32BigEndian(buf, list.Items.Count);
                s.Write(buf.Slice(0, 4));
                for (int i = 0; i < list.Items.Count; i++)
                {
                    NbtTag item = list.Items[i];
                    if (item == null) throw new InvalidDataException("NBT List 元素为 null");
                    if (item.Type != list.ElementType)
                    {
                        throw new InvalidDataException("NBT List 元素类型不一致：声明 " + list.ElementType + "，实际 " + item.Type);
                    }
                    WritePayload(s, item, depth + 1);
                }
                break;
            }
            case NbtTagType.Compound:
                WriteCompoundPayload(s, (NbtCompound)tag, depth);
                break;
            case NbtTagType.IntArray:
            {
                int[] a = ((NbtIntArray)tag).Value;
                BinaryPrimitives.WriteInt32BigEndian(buf, a.Length);
                s.Write(buf.Slice(0, 4));
                for (int i = 0; i < a.Length; i++)
                {
                    BinaryPrimitives.WriteInt32BigEndian(buf, a[i]);
                    s.Write(buf.Slice(0, 4));
                }
                break;
            }
            case NbtTagType.LongArray:
            {
                long[] a = ((NbtLongArray)tag).Value;
                BinaryPrimitives.WriteInt32BigEndian(buf, a.Length);
                s.Write(buf.Slice(0, 4));
                for (int i = 0; i < a.Length; i++)
                {
                    BinaryPrimitives.WriteInt64BigEndian(buf, a[i]);
                    s.Write(buf.Slice(0, 8));
                }
                break;
            }
            default:
                throw new InvalidDataException("未知 NBT 类型 " + tag.Type);
        }
    }

    private static void WriteString(Stream s, string value)
    {
        byte[] bytes = ModifiedUtf8.Encode(value ?? "");
        if (bytes.Length > ushort.MaxValue)
        {
            throw new InvalidDataException("NBT 字符串超过 65535 字节（" + bytes.Length + "）");
        }
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, (ushort)bytes.Length);
        s.Write(buf);
        s.Write(bytes, 0, bytes.Length);
    }

    /// <summary>Java DataInput.readUTF / DataOutput.writeUTF 的 Modified UTF-8。</summary>
    private static class ModifiedUtf8
    {
        public static string Decode(byte[] data, int offset, int length)
        {
            char[] chars = new char[length];
            int n = 0;
            int end = offset + length;
            int i = offset;
            while (i < end)
            {
                int b = data[i] & 0xFF;
                if (b < 0x80)
                {
                    chars[n++] = (char)b;
                    i++;
                }
                else if ((b & 0xE0) == 0xC0)
                {
                    if (i + 1 >= end) throw new InvalidDataException("Modified UTF-8 截断");
                    int b2 = data[i + 1] & 0xFF;
                    if ((b2 & 0xC0) != 0x80) throw new InvalidDataException("Modified UTF-8 非法");
                    chars[n++] = (char)(((b & 0x1F) << 6) | (b2 & 0x3F));
                    i += 2;
                }
                else if ((b & 0xF0) == 0xE0)
                {
                    if (i + 2 >= end) throw new InvalidDataException("Modified UTF-8 截断");
                    int b2 = data[i + 1] & 0xFF;
                    int b3 = data[i + 2] & 0xFF;
                    if ((b2 & 0xC0) != 0x80 || (b3 & 0xC0) != 0x80)
                    {
                        throw new InvalidDataException("Modified UTF-8 非法");
                    }
                    chars[n++] = (char)(((b & 0x0F) << 12) | ((b2 & 0x3F) << 6) | (b3 & 0x3F));
                    i += 3;
                }
                else
                {
                    throw new InvalidDataException("Modified UTF-8 非法");
                }
            }
            return new string(chars, 0, n);
        }

        public static byte[] Encode(string s)
        {
            using (MemoryStream ms = new MemoryStream(s.Length * 3))
            {
                foreach (char c in s)
                {
                    if (c >= 0x0001 && c <= 0x007F)
                    {
                        ms.WriteByte((byte)c);
                    }
                    else if (c <= 0x07FF)
                    {
                        ms.WriteByte((byte)(0xC0 | ((c >> 6) & 0x1F)));
                        ms.WriteByte((byte)(0x80 | (c & 0x3F)));
                    }
                    else
                    {
                        ms.WriteByte((byte)(0xE0 | ((c >> 12) & 0x0F)));
                        ms.WriteByte((byte)(0x80 | ((c >> 6) & 0x3F)));
                        ms.WriteByte((byte)(0x80 | (c & 0x3F)));
                    }
                }
                return ms.ToArray();
            }
        }
    }
}
