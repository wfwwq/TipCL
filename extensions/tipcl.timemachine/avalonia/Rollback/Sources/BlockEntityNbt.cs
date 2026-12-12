// 方块实体 NBT 的语义比较（C-P1-6）。
// 同一个方块实体从不同渠道拿到的字节天生不同：
//   伴生模组：BlockEntity.saveWithFullMetadata → NbtIo.write（含 id/x/y/z，键序是 HashMap 顺序）
//   快照端：区块 block_entities 里的原样 compound（多 keepPacked，键序是存档顺序）
// 字节比较永远不相等。这里解析成 NBT、去掉元字段后按结构比较：compound 不看键序，list 看顺序，
// 数值按类型 + 位模式比较（NaN 也能相等）。解析失败时退回字节比较。
// 规划（engine）、差异（diff）、对账（Reconciler）都应该用 SemanticEquals 比 BE，不要再用 ByteEq。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

public static class BlockEntityNbt
{
    /// <summary>比较时忽略的顶层元字段：坐标、类型 id、区块保存标记。类型由方块状态本身保证。</summary>
    public static readonly IReadOnlyCollection<string> MetaKeys = new[] { "x", "y", "z", "id", "keepPacked" };

    private static readonly HashSet<string> MetaSet = new HashSet<string>(MetaKeys, StringComparer.Ordinal);

    /// <summary>
    /// 两份方块实体 NBT（无压缩大端、根是 compound）语义上是否相同。
    /// null 只等于 null（「没有方块实体」与「有一个空的」不同）。
    /// </summary>
    public static bool SemanticEquals(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a == null || b == null) return false;
        if (a.AsSpan().SequenceEqual(b)) return true;
        NbtTag? ta = TryParse(a);
        NbtTag? tb = TryParse(b);
        if (ta == null || tb == null) return false;
        return TagEquals(ta, tb, topLevel: true);
    }

    /// <summary>解析失败返回 null。</summary>
    public static NbtTag? TryParse(byte[]? data)
    {
        if (data == null || data.Length == 0) return null;
        try
        {
            return NbtIo.Read(data);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>去掉元字段、键按序数排序后的规范字节（用于哈希 / 去重）；解析失败原样返回。</summary>
    public static byte[]? Canonical(byte[]? data)
    {
        if (data == null) return null;
        NbtTag? tag = TryParse(data);
        if (tag == null) return data;
        return NbtIo.Write(CanonicalTag(tag, topLevel: true));
    }

    private static NbtTag CanonicalTag(NbtTag tag, bool topLevel)
    {
        switch (tag)
        {
            case NbtCompound c:
                {
                    NbtCompound copy = new NbtCompound();
                    foreach (string key in c.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    {
                        if (topLevel && MetaSet.Contains(key)) continue;
                        copy.Set(key, CanonicalTag(c.Get(key)!, topLevel: false));
                    }
                    return copy;
                }
            case NbtList l:
                {
                    NbtList copy = new NbtList(l.Count == 0 ? NbtTagType.End : l.ElementType);
                    foreach (NbtTag item in l.Items) copy.Items.Add(CanonicalTag(item, topLevel: false));
                    return copy;
                }
            default:
                return tag.Clone();
        }
    }

    private static bool TagEquals(NbtTag a, NbtTag b, bool topLevel)
    {
        if (a.Type != b.Type) return false;
        switch (a)
        {
            case NbtCompound ca:
                {
                    NbtCompound cb = (NbtCompound)b;
                    int countA = 0;
                    foreach (string key in ca.Keys)
                    {
                        if (topLevel && MetaSet.Contains(key)) continue;
                        countA++;
                        NbtTag? other = cb.Get(key);
                        if (other == null || !TagEquals(ca.Get(key)!, other, topLevel: false)) return false;
                    }
                    int countB = topLevel ? cb.Keys.Count(k => !MetaSet.Contains(k)) : cb.Count;
                    return countA == countB;
                }
            case NbtList la:
                {
                    NbtList lb = (NbtList)b;
                    if (la.Count != lb.Count) return false;
                    // 空列表的元素类型在不同写法下可能是 End 或具体类型，语义相同。
                    if (la.Count == 0) return true;
                    for (int i = 0; i < la.Count; i++)
                    {
                        if (!TagEquals(la[i], lb[i], topLevel: false)) return false;
                    }
                    return true;
                }
            case NbtByte x: return x.Value == ((NbtByte)b).Value;
            case NbtShort x: return x.Value == ((NbtShort)b).Value;
            case NbtInt x: return x.Value == ((NbtInt)b).Value;
            case NbtLong x: return x.Value == ((NbtLong)b).Value;
            case NbtFloat x: return BitConverter.SingleToInt32Bits(x.Value) == BitConverter.SingleToInt32Bits(((NbtFloat)b).Value);
            case NbtDouble x: return BitConverter.DoubleToInt64Bits(x.Value) == BitConverter.DoubleToInt64Bits(((NbtDouble)b).Value);
            case NbtString x: return string.Equals(x.Value, ((NbtString)b).Value, StringComparison.Ordinal);
            case NbtByteArray x: return x.Value.AsSpan().SequenceEqual(((NbtByteArray)b).Value);
            case NbtIntArray x: return x.Value.AsSpan().SequenceEqual(((NbtIntArray)b).Value);
            case NbtLongArray x: return x.Value.AsSpan().SequenceEqual(((NbtLongArray)b).Value);
            default: return false;
        }
    }
}
