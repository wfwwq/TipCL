// 时光机 · NBT 标签树（设计稿 §4「Nbt/NbtTag.cs」、§5.2、§16.1「NBT 读写往返」）。
//
// 完整的 13 种 NBT 类型（0 = End 只作结束标记，不出现在树里），供 NbtReader / NbtWriter 与区块编解码使用。
// 约定：
//   * NbtCompound 保持键的插入顺序（读进来什么顺序，写出去就是什么顺序），否则做不到字节级往返；
//   * NbtList 显式记元素类型：空列表在磁盘上可能是 End(0) 也可能是 Compound(10)，必须原样写回；
//   * NbtString 记住读入时的原始字节，值没被改过就原样写回，保证非常规编码的字符串也能字节级往返；
//   * DeepEquals 是「语义相等」：Compound 不看键顺序，List/数组按顺序逐项比，浮点按位比（NaN 等于自己）。
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;

namespace TipCL.Core.Launcher.Rollback.Nbt;

/// <summary>NBT 标签类型编号（与磁盘格式一致）。</summary>
public enum NbtType : byte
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

/// <summary>所有 NBT 标签的基类。</summary>
public abstract class NbtTag
{
    public abstract NbtType Type { get; }

    /// <summary>深拷贝。</summary>
    public abstract NbtTag Clone();

    /// <summary>与另一个同类型标签做语义比较（调用方已保证类型相同）。</summary>
    protected abstract bool EqualsSameType(NbtTag other);

    /// <summary>
    /// 语义深比较：类型与值都相同才算相等；Compound 不看键顺序，List 与数组看顺序；
    /// Float/Double 按位比较（所以 NaN 等于同位型的 NaN，+0 与 -0 不相等）。两边都是 null 视为相等。
    /// </summary>
    public static bool DeepEquals(NbtTag? a, NbtTag? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (a is null || b is null || a.Type != b.Type)
        {
            return false;
        }
        return a.EqualsSameType(b);
    }

    public override string ToString() => Type.ToString();
}

public sealed class NbtByte : NbtTag
{
    public sbyte Value;

    public NbtByte(sbyte value) { Value = value; }

    public override NbtType Type => NbtType.Byte;
    public override NbtTag Clone() => new NbtByte(Value);
    protected override bool EqualsSameType(NbtTag other) => ((NbtByte)other).Value == Value;
    public override string ToString() => Value + "b";
}

public sealed class NbtShort : NbtTag
{
    public short Value;

    public NbtShort(short value) { Value = value; }

    public override NbtType Type => NbtType.Short;
    public override NbtTag Clone() => new NbtShort(Value);
    protected override bool EqualsSameType(NbtTag other) => ((NbtShort)other).Value == Value;
    public override string ToString() => Value + "s";
}

public sealed class NbtInt : NbtTag
{
    public int Value;

    public NbtInt(int value) { Value = value; }

    public override NbtType Type => NbtType.Int;
    public override NbtTag Clone() => new NbtInt(Value);
    protected override bool EqualsSameType(NbtTag other) => ((NbtInt)other).Value == Value;
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

public sealed class NbtLong : NbtTag
{
    public long Value;

    public NbtLong(long value) { Value = value; }

    public override NbtType Type => NbtType.Long;
    public override NbtTag Clone() => new NbtLong(Value);
    protected override bool EqualsSameType(NbtTag other) => ((NbtLong)other).Value == Value;
    public override string ToString() => Value + "L";
}

public sealed class NbtFloat : NbtTag
{
    public float Value;

    public NbtFloat(float value) { Value = value; }

    public override NbtType Type => NbtType.Float;
    public override NbtTag Clone() => new NbtFloat(Value);

    protected override bool EqualsSameType(NbtTag other)
        => NbtBits.FloatToInt(((NbtFloat)other).Value) == NbtBits.FloatToInt(Value);

    public override string ToString() => Value.ToString("R", CultureInfo.InvariantCulture) + "f";
}

public sealed class NbtDouble : NbtTag
{
    public double Value;

    public NbtDouble(double value) { Value = value; }

    public override NbtType Type => NbtType.Double;
    public override NbtTag Clone() => new NbtDouble(Value);

    protected override bool EqualsSameType(NbtTag other)
        => BitConverter.DoubleToInt64Bits(((NbtDouble)other).Value) == BitConverter.DoubleToInt64Bits(Value);

    public override string ToString() => Value.ToString("R", CultureInfo.InvariantCulture) + "d";
}

public sealed class NbtByteArray : NbtTag
{
    public byte[] Value;

    public NbtByteArray(byte[] value) { Value = value ?? throw new ArgumentNullException(nameof(value)); }

    public override NbtType Type => NbtType.ByteArray;
    public override NbtTag Clone() => new NbtByteArray((byte[])Value.Clone());
    protected override bool EqualsSameType(NbtTag other) => NbtBits.SameArray(((NbtByteArray)other).Value, Value);
    public override string ToString() => "byte[" + Value.Length + "]";
}

public sealed class NbtIntArray : NbtTag
{
    public int[] Value;

    public NbtIntArray(int[] value) { Value = value ?? throw new ArgumentNullException(nameof(value)); }

    public override NbtType Type => NbtType.IntArray;
    public override NbtTag Clone() => new NbtIntArray((int[])Value.Clone());
    protected override bool EqualsSameType(NbtTag other) => NbtBits.SameArray(((NbtIntArray)other).Value, Value);
    public override string ToString() => "int[" + Value.Length + "]";
}

public sealed class NbtLongArray : NbtTag
{
    public long[] Value;

    public NbtLongArray(long[] value) { Value = value ?? throw new ArgumentNullException(nameof(value)); }

    public override NbtType Type => NbtType.LongArray;
    public override NbtTag Clone() => new NbtLongArray((long[])Value.Clone());
    protected override bool EqualsSameType(NbtTag other) => NbtBits.SameArray(((NbtLongArray)other).Value, Value);
    public override string ToString() => "long[" + Value.Length + "]";
}

/// <summary>
/// 字符串标签。磁盘编码是 Java 的 Modified UTF-8（见 <see cref="NbtReader"/> 文件头）；
/// 读入时把原始字节留在 RawBytes，值没改过就由 NbtWriter 原样写回。
/// </summary>
public sealed class NbtString : NbtTag
{
    private string _value;

    public NbtString(string value) { _value = value ?? throw new ArgumentNullException(nameof(value)); }

    internal NbtString(string value, byte[]? rawBytes)
    {
        _value = value;
        RawBytes = rawBytes;
    }

    public string Value
    {
        get => _value;
        set
        {
            _value = value ?? throw new ArgumentNullException(nameof(value));
            RawBytes = null;
        }
    }

    /// <summary>读入时的原始字节；值被改写后清空，写出时按 Modified UTF-8 重新编码。</summary>
    internal byte[]? RawBytes { get; private set; }

    public override NbtType Type => NbtType.String;
    public override NbtTag Clone() => new NbtString(_value, RawBytes);
    protected override bool EqualsSameType(NbtTag other) => string.Equals(((NbtString)other)._value, _value, StringComparison.Ordinal);
    public override string ToString() => "\"" + _value + "\"";
}

/// <summary>同类型元素的有序列表；<see cref="ElementType"/> 在列表为空时也要保留（字节级往返）。</summary>
public sealed class NbtList : NbtTag, IEnumerable<NbtTag>
{
    private readonly List<NbtTag> _items = new List<NbtTag>();

    public NbtList(NbtType elementType)
    {
        ElementType = elementType;
    }

    /// <summary>元素类型；空列表常见为 End(0)。往空列表里加第一个元素时按该元素重新定型。</summary>
    public NbtType ElementType { get; private set; }

    public int Count => _items.Count;

    public NbtTag this[int index]
    {
        get => _items[index];
        set
        {
            CheckType(value, _items.Count == 1);
            _items[index] = value;
        }
    }

    public void Add(NbtTag tag)
    {
        CheckType(tag, _items.Count == 0);
        _items.Add(tag);
    }

    public void Insert(int index, NbtTag tag)
    {
        CheckType(tag, _items.Count == 0);
        _items.Insert(index, tag);
    }

    public void RemoveAt(int index) => _items.RemoveAt(index);

    public void Clear() => _items.Clear();

    private void CheckType(NbtTag tag, bool canRetype)
    {
        if (tag == null)
        {
            throw new ArgumentNullException(nameof(tag));
        }
        if (canRetype)
        {
            ElementType = tag.Type;
            return;
        }
        if (tag.Type != ElementType)
        {
            throw new ArgumentException("NBT 列表元素类型不一致：列表是 " + ElementType + "，新元素是 " + tag.Type);
        }
    }

    public override NbtType Type => NbtType.List;

    public override NbtTag Clone()
    {
        NbtList copy = new NbtList(ElementType);
        foreach (NbtTag item in _items)
        {
            copy._items.Add(item.Clone());
        }
        return copy;
    }

    protected override bool EqualsSameType(NbtTag other)
    {
        NbtList o = (NbtList)other;
        if (o._items.Count != _items.Count)
        {
            return false;
        }
        for (int i = 0; i < _items.Count; i++)
        {
            if (!DeepEquals(_items[i], o._items[i]))
            {
                return false;
            }
        }
        return true;
    }

    public IEnumerator<NbtTag> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
    public override string ToString() => "list<" + ElementType + ">[" + _items.Count + "]";
}

/// <summary>保序的键值表。同名键再赋值时原位替换，新键追加到末尾。</summary>
public sealed class NbtCompound : NbtTag, IEnumerable<KeyValuePair<string, NbtTag>>
{
    private readonly List<KeyValuePair<string, NbtTag>> _entries = new List<KeyValuePair<string, NbtTag>>();
    private readonly Dictionary<string, int> _index = new Dictionary<string, int>(StringComparer.Ordinal);

    public int Count => _entries.Count;

    /// <summary>按键取值；不存在返回 null。赋 null 等于删除。</summary>
    public NbtTag? this[string name]
    {
        get => _index.TryGetValue(name, out int i) ? _entries[i].Value : null;
        set
        {
            if (value == null)
            {
                Remove(name);
                return;
            }
            if (_index.TryGetValue(name, out int i))
            {
                _entries[i] = new KeyValuePair<string, NbtTag>(name, value);
                return;
            }
            _index[name] = _entries.Count;
            _entries.Add(new KeyValuePair<string, NbtTag>(name, value));
        }
    }

    public IEnumerable<string> Names
    {
        get
        {
            foreach (KeyValuePair<string, NbtTag> e in _entries)
            {
                yield return e.Key;
            }
        }
    }

    public bool ContainsKey(string name) => _index.ContainsKey(name);

    /// <summary>取指定类型的值；不存在或类型不符返回 null。</summary>
    public T? Get<T>(string name) where T : NbtTag => this[name] as T;

    public bool Remove(string name)
    {
        if (!_index.TryGetValue(name, out int i))
        {
            return false;
        }
        _entries.RemoveAt(i);
        _index.Remove(name);
        for (int k = i; k < _entries.Count; k++)
        {
            _index[_entries[k].Key] = k;
        }
        return true;
    }

    /// <summary>读整数类字段（Byte/Short/Int/Long 都接受）；不存在或不是整数返回 fallback。</summary>
    public long GetInteger(string name, long fallback = 0)
    {
        switch (this[name])
        {
            case NbtByte b: return b.Value;
            case NbtShort s: return s.Value;
            case NbtInt i: return i.Value;
            case NbtLong l: return l.Value;
            default: return fallback;
        }
    }

    /// <summary>读字符串字段；不存在或不是字符串返回 null。</summary>
    public string? GetString(string name) => Get<NbtString>(name)?.Value;

    public override NbtType Type => NbtType.Compound;

    public override NbtTag Clone()
    {
        NbtCompound copy = new NbtCompound();
        foreach (KeyValuePair<string, NbtTag> e in _entries)
        {
            copy[e.Key] = e.Value.Clone();
        }
        return copy;
    }

    protected override bool EqualsSameType(NbtTag other)
    {
        NbtCompound o = (NbtCompound)other;
        if (o._entries.Count != _entries.Count)
        {
            return false;
        }
        foreach (KeyValuePair<string, NbtTag> e in _entries)
        {
            if (!o._index.TryGetValue(e.Key, out int j) || !DeepEquals(e.Value, o._entries[j].Value))
            {
                return false;
            }
        }
        return true;
    }

    public IEnumerator<KeyValuePair<string, NbtTag>> GetEnumerator() => _entries.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => _entries.GetEnumerator();
    public override string ToString() => "compound{" + _entries.Count + "}";
}

/// <summary>位转换与数组比较的小工具（避开 net48 没有的 BitConverter.SingleToInt32Bits）。</summary>
internal static class NbtBits
{
    public static int FloatToInt(float v) => BitConverter.ToInt32(BitConverter.GetBytes(v), 0);

    public static float IntToFloat(int v) => BitConverter.ToSingle(BitConverter.GetBytes(v), 0);

    public static bool SameArray<T>(T[] a, T[] b) where T : IEquatable<T>
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].Equals(b[i]))
            {
                return false;
            }
        }
        return true;
    }
}
