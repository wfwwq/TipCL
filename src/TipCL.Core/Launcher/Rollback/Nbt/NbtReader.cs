// 时光机 · 大端 NBT 读取（设计稿 §4「Nbt/NbtReader.cs」、§5.2、§16.1）。
//
// 把未压缩的 NBT 字节解析成 NbtTag 树。现有 Sync/LevelDat.cs 只做顺序遍历、不建树，时光机需要完整的树
// 来改区块并原样写回，所以另起一套，不动 LevelDat。
//
// 字符串编码：Minecraft Java 版用 DataOutput.writeUTF 写字符串，也就是 Java 的 Modified UTF-8——
// 对 U+0001..U+FFFF 与标准 UTF-8 完全相同；区别只有两处：U+0000 写成 C0 80，BMP 以外的字符（emoji）
// 写成两个 3 字节的代理项（CESU-8 形式）。这里按 Modified UTF-8 解码，同时兼容标准 UTF-8 的 4 字节序列；
// 遇到非法字节用 U+FFFD 代替，但会把原始字节留在 NbtString 上，写回时原样输出，保证字节级往返。
//
// 损坏数据（越界、负长度、未知类型、嵌套过深）一律抛 InvalidDataException，信息里带出错偏移。
using System;
using System.IO;
using System.Text;

namespace TipCL.Core.Launcher.Rollback.Nbt;

/// <summary>大端 NBT 读取器。</summary>
public static class NbtReader
{
    /// <summary>与 Minecraft 的 NbtAccounter 一致的最大嵌套深度，防止恶意/损坏数据把栈打爆。</summary>
    public const int MaxDepth = 512;

    /// <summary>读根标签（允许任意类型），返回标签并带出根名（区块与 level.dat 的根名通常为空串）。</summary>
    public static NbtTag ReadRoot(byte[] data, out string rootName)
    {
        if (data == null)
        {
            throw new ArgumentNullException(nameof(data));
        }
        Cursor c = new Cursor(data);
        NbtType type = c.TagType();
        if (type == NbtType.End)
        {
            throw new InvalidDataException("NBT 根标签是 End(0)，数据为空或已损坏");
        }
        rootName = c.Str().Value;
        return c.Payload(type, 0);
    }

    /// <summary>读根标签并要求它是 Compound（区块、level.dat 都是）。</summary>
    public static NbtCompound ReadCompound(byte[] data)
    {
        NbtTag root = ReadRoot(data, out _);
        if (root is NbtCompound compound)
        {
            return compound;
        }
        throw new InvalidDataException("NBT 根标签应为 Compound，实际是 " + root.Type);
    }

    /// <summary>从流读完所有字节后解析根标签。</summary>
    public static NbtTag ReadRoot(Stream stream, out string rootName)
    {
        using MemoryStream ms = new MemoryStream();
        stream.CopyTo(ms);
        return ReadRoot(ms.ToArray(), out rootName);
    }

    /// <summary>
    /// Modified UTF-8 解码（兼容标准 UTF-8 的 4 字节序列）。canonical 表示这些字节正好等于
    /// NbtWriter 对解码结果重新编码的输出——不是的话调用方要保留原始字节。
    /// </summary>
    internal static string DecodeModifiedUtf8(byte[] d, int start, int len, out bool canonical)
    {
        bool ascii = true;
        for (int i = start; i < start + len; i++)
        {
            if (d[i] == 0 || d[i] >= 0x80)
            {
                ascii = false;
                break;
            }
        }
        if (ascii)
        {
            canonical = true;
            return Encoding.ASCII.GetString(d, start, len);
        }
        StringBuilder sb = new StringBuilder(len);
        int p = start;
        int end = start + len;
        while (p < end)
        {
            int b0 = d[p];
            if (b0 < 0x80)
            {
                sb.Append((char)b0);
                p++;
                continue;
            }
            if ((b0 & 0xE0) == 0xC0 && p + 1 < end && (d[p + 1] & 0xC0) == 0x80)
            {
                sb.Append((char)(((b0 & 0x1F) << 6) | (d[p + 1] & 0x3F)));
                p += 2;
                continue;
            }
            if ((b0 & 0xF0) == 0xE0 && p + 2 < end && (d[p + 1] & 0xC0) == 0x80 && (d[p + 2] & 0xC0) == 0x80)
            {
                sb.Append((char)(((b0 & 0x0F) << 12) | ((d[p + 1] & 0x3F) << 6) | (d[p + 2] & 0x3F)));
                p += 3;
                continue;
            }
            if ((b0 & 0xF8) == 0xF0 && p + 3 < end && (d[p + 1] & 0xC0) == 0x80 && (d[p + 2] & 0xC0) == 0x80 && (d[p + 3] & 0xC0) == 0x80)
            {
                int cp = ((b0 & 0x07) << 18) | ((d[p + 1] & 0x3F) << 12) | ((d[p + 2] & 0x3F) << 6) | (d[p + 3] & 0x3F);
                if (cp >= 0x10000 && cp <= 0x10FFFF)
                {
                    sb.Append(char.ConvertFromUtf32(cp));
                    p += 4;
                    continue;
                }
            }
            sb.Append('\uFFFD');
            p++;
        }
        string s = sb.ToString();
        byte[] again = NbtWriter.EncodeModifiedUtf8(s);
        canonical = again.Length == len && CompareRange(again, d, start);
        return s;
    }

    private static bool CompareRange(byte[] a, byte[] d, int start)
    {
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != d[start + i])
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>顺序游标；所有读取都做越界检查。</summary>
    private sealed class Cursor
    {
        private readonly byte[] _d;
        private int _p;

        public Cursor(byte[] d)
        {
            _d = d;
        }

        private void Need(int n, string what)
        {
            if (n < 0 || _p + n > _d.Length || _p + n < _p)
            {
                throw new InvalidDataException("NBT 数据截断：在偏移 " + _p + " 读取" + what + "需要 " + n + " 字节，但只剩 " + (_d.Length - _p) + " 字节");
            }
        }

        public NbtType TagType()
        {
            Need(1, "标签类型");
            byte t = _d[_p];
            if (t > (byte)NbtType.LongArray)
            {
                throw new InvalidDataException("未知的 NBT 标签类型 " + t + "（偏移 " + _p + "）");
            }
            _p++;
            return (NbtType)t;
        }

        private byte U8()
        {
            Need(1, "字节");
            return _d[_p++];
        }

        private short I16()
        {
            Need(2, "短整数");
            short v = (short)((_d[_p] << 8) | _d[_p + 1]);
            _p += 2;
            return v;
        }

        private int I32()
        {
            Need(4, "整数");
            int v = (_d[_p] << 24) | (_d[_p + 1] << 16) | (_d[_p + 2] << 8) | _d[_p + 3];
            _p += 4;
            return v;
        }

        private long I64()
        {
            long hi = (uint)I32();
            long lo = (uint)I32();
            return (hi << 32) | lo;
        }

        public NbtString Str()
        {
            Need(2, "字符串长度");
            int len = (_d[_p] << 8) | _d[_p + 1];
            _p += 2;
            Need(len, "字符串");
            string s = DecodeModifiedUtf8(_d, _p, len, out bool canonical);
            byte[]? raw = null;
            if (!canonical)
            {
                raw = new byte[len];
                Buffer.BlockCopy(_d, _p, raw, 0, len);
            }
            _p += len;
            return new NbtString(s, raw);
        }

        /// <summary>读数组/列表长度并确认剩余字节至少够每个元素的最小尺寸，避免损坏长度导致超大分配。</summary>
        private int Length(int minElementSize, string what)
        {
            int start = _p;
            int n = I32();
            if (n < 0)
            {
                throw new InvalidDataException("NBT " + what + "长度为负数 " + n + "（偏移 " + start + "）");
            }
            if ((long)n * minElementSize > _d.Length - _p)
            {
                throw new InvalidDataException("NBT " + what + "长度 " + n + " 超出剩余数据（偏移 " + start + "，剩余 " + (_d.Length - _p) + " 字节）");
            }
            return n;
        }

        private static int MinSize(NbtType t)
        {
            switch (t)
            {
                case NbtType.Byte: return 1;
                case NbtType.Short: return 2;
                case NbtType.Int: return 4;
                case NbtType.Long: return 8;
                case NbtType.Float: return 4;
                case NbtType.Double: return 8;
                case NbtType.ByteArray: return 4;
                case NbtType.String: return 2;
                case NbtType.List: return 5;
                case NbtType.Compound: return 1;
                case NbtType.IntArray: return 4;
                case NbtType.LongArray: return 4;
                default: return 1;
            }
        }

        public NbtTag Payload(NbtType type, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new InvalidDataException("NBT 嵌套超过 " + MaxDepth + " 层（偏移 " + _p + "），数据可能已损坏");
            }
            switch (type)
            {
                case NbtType.Byte:
                    return new NbtByte((sbyte)U8());
                case NbtType.Short:
                    return new NbtShort(I16());
                case NbtType.Int:
                    return new NbtInt(I32());
                case NbtType.Long:
                    return new NbtLong(I64());
                case NbtType.Float:
                    return new NbtFloat(NbtBits.IntToFloat(I32()));
                case NbtType.Double:
                    return new NbtDouble(BitConverter.Int64BitsToDouble(I64()));
                case NbtType.ByteArray:
                {
                    int n = Length(1, "字节数组");
                    byte[] v = new byte[n];
                    Buffer.BlockCopy(_d, _p, v, 0, n);
                    _p += n;
                    return new NbtByteArray(v);
                }
                case NbtType.String:
                    return Str();
                case NbtType.List:
                {
                    int at = _p;
                    NbtType elem = TagType();
                    int n = Length(MinSize(elem), "列表");
                    if (elem == NbtType.End && n > 0)
                    {
                        throw new InvalidDataException("NBT 列表元素类型为 End 但长度为 " + n + "（偏移 " + at + "）");
                    }
                    NbtList list = new NbtList(elem);
                    for (int i = 0; i < n; i++)
                    {
                        list.Add(Payload(elem, depth + 1));
                    }
                    return list;
                }
                case NbtType.Compound:
                {
                    NbtCompound compound = new NbtCompound();
                    while (true)
                    {
                        NbtType t = TagType();
                        if (t == NbtType.End)
                        {
                            return compound;
                        }
                        string name = Str().Value;
                        compound[name] = Payload(t, depth + 1);
                    }
                }
                case NbtType.IntArray:
                {
                    int n = Length(4, "整数数组");
                    int[] v = new int[n];
                    for (int i = 0; i < n; i++)
                    {
                        v[i] = I32();
                    }
                    return new NbtIntArray(v);
                }
                case NbtType.LongArray:
                {
                    int n = Length(8, "长整数数组");
                    long[] v = new long[n];
                    for (int i = 0; i < n; i++)
                    {
                        v[i] = I64();
                    }
                    return new NbtLongArray(v);
                }
                default:
                    throw new InvalidDataException("NBT 标签类型 " + type + " 不能作为值出现（偏移 " + _p + "）");
            }
        }
    }
}
