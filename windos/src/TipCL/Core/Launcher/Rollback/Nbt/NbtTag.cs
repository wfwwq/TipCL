// 大端 NBT 标签模型（§4 Nbt/NbtTag.cs）。
// 读写的字节级实现见 NbtIo.cs；这里只定义结构。顺序要保留：写出时按插入顺序还原，
// 黄金存档的「读进再写出字节一致」用例依赖这一点。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;

namespace TipCL.Core.Launcher.Rollback.Nbt;

public enum NbtTagType : byte
{
    End = 0,
    Byte = 1,
    Short = 2,
    Int = 3,
    Long = 4,
    Float = 5,
    Double = 6,
    ByteArray = 7,
    String = 8,
    List = 9,
    Compound = 10,
    IntArray = 11,
    LongArray = 12,
}

public abstract class NbtTag
{
    public abstract NbtTagType Type { get; }
    public abstract NbtTag Clone();

    public static NbtTag Of(sbyte v) => new NbtByte(v);
    public static NbtTag Of(short v) => new NbtShort(v);
    public static NbtTag Of(int v) => new NbtInt(v);
    public static NbtTag Of(long v) => new NbtLong(v);
    public static NbtTag Of(float v) => new NbtFloat(v);
    public static NbtTag Of(double v) => new NbtDouble(v);
    public static NbtTag Of(string v) => new NbtString(v);
    public static NbtTag Of(byte[] v) => new NbtByteArray(v);
}

public sealed class NbtByte : NbtTag
{
    public sbyte Value;
    public NbtByte() { }
    public NbtByte(sbyte v) { Value = v; }
    public override NbtTagType Type => NbtTagType.Byte;
    public override NbtTag Clone() => new NbtByte(Value);
}

public sealed class NbtShort : NbtTag
{
    public short Value;
    public NbtShort() { }
    public NbtShort(short v) { Value = v; }
    public override NbtTagType Type => NbtTagType.Short;
    public override NbtTag Clone() => new NbtShort(Value);
}

public sealed class NbtInt : NbtTag
{
    public int Value;
    public NbtInt() { }
    public NbtInt(int v) { Value = v; }
    public override NbtTagType Type => NbtTagType.Int;
    public override NbtTag Clone() => new NbtInt(Value);
}

public sealed class NbtLong : NbtTag
{
    public long Value;
    public NbtLong() { }
    public NbtLong(long v) { Value = v; }
    public override NbtTagType Type => NbtTagType.Long;
    public override NbtTag Clone() => new NbtLong(Value);
}

public sealed class NbtFloat : NbtTag
{
    public float Value;
    public NbtFloat() { }
    public NbtFloat(float v) { Value = v; }
    public override NbtTagType Type => NbtTagType.Float;
    public override NbtTag Clone() => new NbtFloat(Value);
}

public sealed class NbtDouble : NbtTag
{
    public double Value;
    public NbtDouble() { }
    public NbtDouble(double v) { Value = v; }
    public override NbtTagType Type => NbtTagType.Double;
    public override NbtTag Clone() => new NbtDouble(Value);
}

public sealed class NbtString : NbtTag
{
    public string Value = "";
    public NbtString() { }
    public NbtString(string v) { Value = v ?? ""; }
    public override NbtTagType Type => NbtTagType.String;
    public override NbtTag Clone() => new NbtString(Value);
}

public sealed class NbtByteArray : NbtTag
{
    public byte[] Value = Array.Empty<byte>();
    public NbtByteArray() { }
    public NbtByteArray(byte[] v) { Value = v ?? Array.Empty<byte>(); }
    public override NbtTagType Type => NbtTagType.ByteArray;
    public override NbtTag Clone() => new NbtByteArray((byte[])Value.Clone());
}

public sealed class NbtIntArray : NbtTag
{
    public int[] Value = Array.Empty<int>();
    public NbtIntArray() { }
    public NbtIntArray(int[] v) { Value = v ?? Array.Empty<int>(); }
    public override NbtTagType Type => NbtTagType.IntArray;
    public override NbtTag Clone() => new NbtIntArray((int[])Value.Clone());
}

public sealed class NbtLongArray : NbtTag
{
    public long[] Value = Array.Empty<long>();
    public NbtLongArray() { }
    public NbtLongArray(long[] v) { Value = v ?? Array.Empty<long>(); }
    public override NbtTagType Type => NbtTagType.LongArray;
    public override NbtTag Clone() => new NbtLongArray((long[])Value.Clone());
}

/// <summary>有序表：插入顺序即写出顺序，键不重复（重复键按最后一次赋值，位置不变）。</summary>
public sealed class NbtCompound : NbtTag, IEnumerable<KeyValuePair<string, NbtTag>>
{
    private readonly List<string> _order = new List<string>();
    private readonly Dictionary<string, NbtTag> _map = new Dictionary<string, NbtTag>(StringComparer.Ordinal);

    public override NbtTagType Type => NbtTagType.Compound;
    public int Count => _order.Count;
    public IReadOnlyList<string> Keys => _order;

    public NbtCompound Set(string name, NbtTag? tag)
    {
        if (tag == null) { Remove(name); return this; }
        if (_map.ContainsKey(name))
        {
            _map[name] = tag;
        }
        else
        {
            _order.Add(name);
            _map[name] = tag;
        }
        return this;
    }

    public bool Remove(string name)
    {
        if (!_map.Remove(name)) return false;
        _order.Remove(name);
        return true;
    }

    public bool Has(string name) => _map.ContainsKey(name);

    public NbtTag? Get(string name) => _map.TryGetValue(name, out NbtTag? t) ? t : null;

    public NbtCompound? GetCompound(string name) => Get(name) as NbtCompound;

    public NbtList? GetList(string name) => Get(name) as NbtList;

    public string GetString(string name, string fallback = "")
        => Get(name) is NbtString s ? s.Value : fallback;

    public int GetInt(string name, int fallback = 0)
        => Get(name) is NbtInt v ? v.Value : fallback;

    public long GetLong(string name, long fallback = 0)
        => Get(name) is NbtLong v ? v.Value : fallback;

    public int[]? GetIntArray(string name) => (Get(name) as NbtIntArray)?.Value;

    public long[]? GetLongArray(string name) => (Get(name) as NbtLongArray)?.Value;

    public override NbtTag Clone()
    {
        NbtCompound c = new NbtCompound();
        foreach (string k in _order) c.Set(k, _map[k].Clone());
        return c;
    }

    public IEnumerator<KeyValuePair<string, NbtTag>> GetEnumerator()
    {
        foreach (string k in _order) yield return new KeyValuePair<string, NbtTag>(k, _map[k]);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>列表：元素类型写进字节流，空列表也要带上类型。</summary>
public sealed class NbtList : NbtTag, IEnumerable<NbtTag>
{
    public NbtTagType ElementType = NbtTagType.End;
    public List<NbtTag> Items = new List<NbtTag>();

    public NbtList() { }
    public NbtList(NbtTagType elementType) { ElementType = elementType; }

    public override NbtTagType Type => NbtTagType.List;
    public int Count => Items.Count;
    public NbtTag this[int i] => Items[i];

    public NbtList Add(NbtTag tag)
    {
        if (Items.Count == 0) ElementType = tag.Type;
        Items.Add(tag);
        return this;
    }

    public override NbtTag Clone()
    {
        NbtList l = new NbtList(ElementType);
        foreach (NbtTag t in Items) l.Items.Add(t.Clone());
        return l;
    }

    public IEnumerator<NbtTag> GetEnumerator() => Items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => Items.GetEnumerator();
}
