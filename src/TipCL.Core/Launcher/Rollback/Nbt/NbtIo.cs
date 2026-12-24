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

    /// <summary>
    /// 解压/读入的总量上限（64 MiB）：区块、外置 .mcc、level.dat 都远小于它。
    /// 超过就当坏数据（防 zip 炸弹把进程撑爆），调用方按「坏区块」处理。
    /// </summary>
    public const int MaxDecodedBytes = 64 << 20;

    /// <summary>把流的剩余内容当作一棵 NBT 树读（会先整体读入内存，长度校验才可靠；总量不超过 <see cref="MaxDecodedBytes"/>）。</summary>
    public static NbtTag Read(Stream stream)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        byte[] data = ReadAllCapped(stream, MaxDecodedBytes);
        return Read(data, 0, data.Length);
    }

    /// <summary>读完流（通常是解压流），超过 <paramref name="max"/> 字节抛 InvalidDataException。</summary>
    public static byte[] ReadAllCapped(Stream stream, int max)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        using (MemoryStream ms = new MemoryStream())
        {
            byte[] buffer = new byte[81920];
            long total = 0;
            while (true)
            {
                int n = stream.Read(buffer, 0, buffer.Length);
                if (n <= 0) break;
                total += n;
                if (total > max) throw new InvalidDataException("解压后数据超过 " + (max >> 20) + " MiB 上限，按坏数据处理"); // i18n:ignore(日志)
                ms.Write(buffer, 0, n);
            }
            return ms.ToArray();
        }
    }

    // Early TipCL wrote standard UTF-8 strings inside gzip servers.dat, before adopting Java NBT.
    internal static NbtTag ReadLegacyUtf8(Stream stream)
    {
        byte[] data = ReadAllCapped(stream, MaxDecodedBytes);
        return Read(data, 0, data.Length, new UTF8Encoding(false, true));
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
        Writer w = new Writer(stream);
        w.U8((byte)NbtTagType.Compound);
        w.Str("");
        w.CompoundPayload(compound, 0);
        w.Flush();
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
        return Read(ZlibChunk.Decompress(data, 0, data.Length));
    }

    /// <summary>写成 zlib 压缩的 NBT。</summary>
    public static byte[] WriteZlib(NbtTag root)
    {
        using (MemoryStream ms = new MemoryStream())
        {
            using (ZLibStream zl = new ZLibStream(ms, CompressionLevel.Optimal, true))
            {
                Write(zl, root);
            }
            return ms.ToArray();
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
            _d = data;
            _legacyStrings = legacyStrings;
            _p = offset;
            _end = offset + count;
        }

        private void Need(int n)
        {
            if (n < 0 || (long)_p + n > _end) throw new InvalidDataException("NBT 越界");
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
                // Also accept compressed NBT written by a regular Java writer.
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
                    return new NbtFloat(BitConverter.Int32BitsToSingle(I32()));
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
                    // every element takes at least 1 byte: reject absurd counts before allocating
                    if (n > _end - _p) throw new InvalidDataException("NBT List length exceeds data");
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

    /// <summary>
    /// 写端：先写进自己的 8 KiB 缓冲，满了再一次性交给流。基本值不再逐个分配数组、也不逐个调流，
    /// 字符串直接编码进缓冲（net48 下 Stream.Write(Span) 是垃片，每次都会 new 数组）。
    /// </summary>
    private sealed class Writer
    {
        private const int Capacity = 8192;
        private readonly Stream _s;
        private readonly byte[] _buf = new byte[Capacity];
        private int _n;

        public Writer(Stream s)
        {
            _s = s;
        }

        public void Flush()
        {
            if (_n > 0) _s.Write(_buf, 0, _n);
            _n = 0;
        }

        private void Ensure(int count)
        {
            if (_n + count > Capacity) Flush();
        }

        public void U8(byte v)
        {
            Ensure(1);
            _buf[_n++] = v;
        }

        public void I16(short v)
        {
            Ensure(2);
            _buf[_n++] = (byte)(v >> 8);
            _buf[_n++] = (byte)v;
        }

        public void I32(int v)
        {
            Ensure(4);
            _buf[_n++] = (byte)(v >> 24);
            _buf[_n++] = (byte)(v >> 16);
            _buf[_n++] = (byte)(v >> 8);
            _buf[_n++] = (byte)v;
        }

        public void I64(long v)
        {
            I32((int)(v >> 32));
            I32((int)v);
        }

        public void Bytes(byte[] a)
        {
            if (a.Length <= Capacity - _n)
            {
                Buffer.BlockCopy(a, 0, _buf, _n, a.Length);
                _n += a.Length;
                return;
            }
            Flush();
            _s.Write(a, 0, a.Length);
        }

        /// <summary>Java DataOutput.writeUTF 的 Modified UTF-8：U+0000 写 C0 80，增补平面按代理对各写 3 字节。</summary>
        public void Str(string value)
        {
            value ??= "";
            int len = 0;
            foreach (char c in value)
            {
                len += c >= 0x0001 && c <= 0x007F ? 1 : c <= 0x07FF ? 2 : 3;
            }
            if (len > ushort.MaxValue)
            {
                throw new InvalidDataException("NBT 字符串超过 65535 字节（" + len + "）");
            }
            I16((short)(ushort)len);
            foreach (char c in value)
            {
                Ensure(3);
                if (c >= 0x0001 && c <= 0x007F)
                {
                    _buf[_n++] = (byte)c;
                }
                else if (c <= 0x07FF)
                {
                    _buf[_n++] = (byte)(0xC0 | ((c >> 6) & 0x1F));
                    _buf[_n++] = (byte)(0x80 | (c & 0x3F));
                }
                else
                {
                    _buf[_n++] = (byte)(0xE0 | ((c >> 12) & 0x0F));
                    _buf[_n++] = (byte)(0x80 | ((c >> 6) & 0x3F));
                    _buf[_n++] = (byte)(0x80 | (c & 0x3F));
                }
            }
        }

        public void CompoundPayload(NbtCompound c, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("NBT 嵌套过深");
            foreach (KeyValuePair<string, NbtTag> kv in c)
            {
                NbtTag tag = kv.Value ?? throw new InvalidDataException("NBT 键 " + kv.Key + " 的值为 null");
                U8((byte)tag.Type);
                Str(kv.Key);
                Payload(tag, depth + 1);
            }
            U8(0);
        }

        private void Payload(NbtTag tag, int depth)
        {
            if (depth > MaxDepth) throw new InvalidDataException("NBT 嵌套过深");
            switch (tag.Type)
            {
                case NbtTagType.Byte:
                    U8((byte)((NbtByte)tag).Value);
                    break;
                case NbtTagType.Short:
                    I16(((NbtShort)tag).Value);
                    break;
                case NbtTagType.Int:
                    I32(((NbtInt)tag).Value);
                    break;
                case NbtTagType.Long:
                    I64(((NbtLong)tag).Value);
                    break;
                case NbtTagType.Float:
                    I32(BitConverter.SingleToInt32Bits(((NbtFloat)tag).Value));
                    break;
                case NbtTagType.Double:
                    I64(BitConverter.DoubleToInt64Bits(((NbtDouble)tag).Value));
                    break;
                case NbtTagType.ByteArray:
                {
                    byte[] a = ((NbtByteArray)tag).Value;
                    I32(a.Length);
                    Bytes(a);
                    break;
                }
                case NbtTagType.String:
                    Str(((NbtString)tag).Value);
                    break;
                case NbtTagType.List:
                {
                    NbtList list = (NbtList)tag;
                    U8((byte)list.ElementType);
                    I32(list.Items.Count);
                    for (int i = 0; i < list.Items.Count; i++)
                    {
                        NbtTag item = list.Items[i];
                        if (item == null) throw new InvalidDataException("NBT List 元素为 null");
                        if (item.Type != list.ElementType)
                        {
                            throw new InvalidDataException("NBT List 元素类型不一致：声明 " + list.ElementType + "，实际 " + item.Type);
                        }
                        Payload(item, depth + 1);
                    }
                    break;
                }
                case NbtTagType.Compound:
                    CompoundPayload((NbtCompound)tag, depth);
                    break;
                case NbtTagType.IntArray:
                {
                    int[] a = ((NbtIntArray)tag).Value;
                    I32(a.Length);
                    for (int i = 0; i < a.Length; i++) I32(a[i]);
                    break;
                }
                case NbtTagType.LongArray:
                {
                    long[] a = ((NbtLongArray)tag).Value;
                    I32(a.Length);
                    for (int i = 0; i < a.Length; i++) I64(a[i]);
                    break;
                }
                default:
                    throw new InvalidDataException("未知 NBT 类型 " + tag.Type);
            }
        }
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
    }
}
