// 时光机 · 大端 NBT 写出（设计稿 §4「Nbt/NbtWriter.cs」、§12「用原压缩类型重新压缩」前的序列化、§16.1）。
//
// 把 NbtTag 树写成未压缩的大端 NBT 字节，压缩交给 RegionFile。约定：
//   * Compound 按 NbtCompound 记录的插入顺序写，List 按 ElementType 写类型字节（空列表也一样）；
//   * 字符串用 Java Modified UTF-8（与 Minecraft 的 DataOutput.writeUTF 一致，见 NbtReader 文件头）；
//     读入时保留了原始字节且值未改的字符串原样写回；
//   * 因此「读进来再写出去」对同一棵树是字节级一致的（重复键、非常规编码的键名除外，见 progress 已知限制）。
using System;
using System.IO;

namespace TipCL.Core.Launcher.Rollback.Nbt;

/// <summary>大端 NBT 写出器。</summary>
public static class NbtWriter
{
    /// <summary>写出带名字的根标签（区块的根名为空串）。</summary>
    public static byte[] Write(NbtTag root, string rootName = "")
    {
        Buffer buf = new Buffer(4096);
        WriteRoot(buf, root, rootName);
        return buf.ToArray();
    }

    /// <summary>写到流（不关闭流）。</summary>
    public static void Write(Stream stream, NbtTag root, string rootName = "")
    {
        byte[] bytes = Write(root, rootName);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void WriteRoot(Buffer buf, NbtTag root, string rootName)
    {
        if (root == null)
        {
            throw new ArgumentNullException(nameof(root));
        }
        buf.U8((byte)root.Type);
        buf.Str(rootName ?? "", null);
        Payload(buf, root);
    }

    /// <summary>Java Modified UTF-8 编码：U+0000 → C0 80，其余逐个 UTF-16 码元按 1/2/3 字节编码（代理项各占 3 字节）。</summary>
    internal static byte[] EncodeModifiedUtf8(string s)
    {
        int len = 0;
        foreach (char ch in s)
        {
            len += ch != 0 && ch < 0x80 ? 1 : ch < 0x800 ? 2 : 3;
        }
        byte[] r = new byte[len];
        int p = 0;
        foreach (char ch in s)
        {
            if (ch != 0 && ch < 0x80)
            {
                r[p++] = (byte)ch;
            }
            else if (ch < 0x800)
            {
                r[p++] = (byte)(0xC0 | (ch >> 6));
                r[p++] = (byte)(0x80 | (ch & 0x3F));
            }
            else
            {
                r[p++] = (byte)(0xE0 | (ch >> 12));
                r[p++] = (byte)(0x80 | ((ch >> 6) & 0x3F));
                r[p++] = (byte)(0x80 | (ch & 0x3F));
            }
        }
        return r;
    }

    private static void Payload(Buffer buf, NbtTag tag)
    {
        switch (tag)
        {
            case NbtByte b:
                buf.U8((byte)b.Value);
                return;
            case NbtShort s:
                buf.I16(s.Value);
                return;
            case NbtInt i:
                buf.I32(i.Value);
                return;
            case NbtLong l:
                buf.I64(l.Value);
                return;
            case NbtFloat f:
                buf.I32(NbtBits.FloatToInt(f.Value));
                return;
            case NbtDouble d:
                buf.I64(BitConverter.DoubleToInt64Bits(d.Value));
                return;
            case NbtByteArray ba:
                buf.I32(ba.Value.Length);
                buf.Bytes(ba.Value);
                return;
            case NbtString str:
                buf.Str(str.Value, str.RawBytes);
                return;
            case NbtList list:
                buf.U8((byte)list.ElementType);
                buf.I32(list.Count);
                foreach (NbtTag item in list)
                {
                    Payload(buf, item);
                }
                return;
            case NbtCompound compound:
                foreach (System.Collections.Generic.KeyValuePair<string, NbtTag> e in compound)
                {
                    buf.U8((byte)e.Value.Type);
                    buf.Str(e.Key, null);
                    Payload(buf, e.Value);
                }
                buf.U8((byte)NbtType.End);
                return;
            case NbtIntArray ia:
                buf.I32(ia.Value.Length);
                foreach (int v in ia.Value)
                {
                    buf.I32(v);
                }
                return;
            case NbtLongArray la:
                buf.I32(la.Value.Length);
                foreach (long v in la.Value)
                {
                    buf.I64(v);
                }
                return;
            default:
                throw new ArgumentException("无法写出的 NBT 标签：" + tag.GetType().Name);
        }
    }

    /// <summary>可增长的大端写缓冲。</summary>
    private sealed class Buffer
    {
        private byte[] _d;
        private int _n;

        public Buffer(int capacity)
        {
            _d = new byte[capacity];
        }

        private void Ensure(int extra)
        {
            if (_n + extra <= _d.Length)
            {
                return;
            }
            int size = Math.Max(_d.Length * 2, _n + extra);
            Array.Resize(ref _d, size);
        }

        public void U8(byte v)
        {
            Ensure(1);
            _d[_n++] = v;
        }

        public void I16(short v)
        {
            Ensure(2);
            _d[_n++] = (byte)(v >> 8);
            _d[_n++] = (byte)v;
        }

        public void I32(int v)
        {
            Ensure(4);
            _d[_n++] = (byte)(v >> 24);
            _d[_n++] = (byte)(v >> 16);
            _d[_n++] = (byte)(v >> 8);
            _d[_n++] = (byte)v;
        }

        public void I64(long v)
        {
            I32((int)(v >> 32));
            I32((int)v);
        }

        public void Bytes(byte[] v)
        {
            Ensure(v.Length);
            System.Buffer.BlockCopy(v, 0, _d, _n, v.Length);
            _n += v.Length;
        }

        public void Str(string s, byte[]? raw)
        {
            byte[] bytes = raw ?? EncodeModifiedUtf8(s);
            if (bytes.Length > ushort.MaxValue)
            {
                throw new InvalidDataException("NBT 字符串编码后 " + bytes.Length + " 字节，超过上限 65535");
            }
            I16((short)bytes.Length);
            Bytes(bytes);
        }

        public byte[] ToArray()
        {
            byte[] r = new byte[_n];
            System.Buffer.BlockCopy(_d, 0, r, 0, _n);
            return r;
        }
    }
}
