// 时光机 Wave 1 · NBT 读写测试（设计稿 §16.1「NBT 读写往返：读进再写出，字节级一致」）。
using System;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.Rollback;

public class RollbackNbtTests
{
    private static byte[] Concat(params object[] parts)
    {
        MemoryStream ms = new MemoryStream();
        foreach (object p in parts)
        {
            switch (p)
            {
                case byte b: ms.WriteByte(b); break;
                case int i: ms.WriteByte((byte)i); break;
                case string s:
                    byte[] u = Encoding.UTF8.GetBytes(s);
                    ms.WriteByte((byte)(u.Length >> 8));
                    ms.WriteByte((byte)u.Length);
                    ms.Write(u, 0, u.Length);
                    break;
                case byte[] arr: ms.Write(arr, 0, arr.Length); break;
                default: throw new ArgumentException(p.GetType().Name);
            }
        }
        return ms.ToArray();
    }

    private static NbtCompound AllTypes()
    {
        NbtCompound root = new NbtCompound();
        root["byte"] = new NbtByte(-128);
        root["short"] = new NbtShort(-32768);
        root["int"] = new NbtInt(int.MinValue);
        root["long"] = new NbtLong(long.MinValue);
        root["float"] = new NbtFloat(-1.5f);
        root["double"] = new NbtDouble(Math.PI);
        root["bytes"] = new NbtByteArray(new byte[] { 0, 1, 0xFF, 0x80 });
        root["string"] = new NbtString("hello");
        NbtList list = new NbtList(NbtType.Int);
        list.Add(new NbtInt(1));
        list.Add(new NbtInt(-2));
        root["list"] = list;
        NbtCompound inner = new NbtCompound();
        inner["x"] = new NbtInt(7);
        root["compound"] = inner;
        root["ints"] = new NbtIntArray(new[] { -1, 0, int.MaxValue });
        root["longs"] = new NbtLongArray(new[] { -1L, 0L, long.MaxValue, long.MinValue });
        return root;
    }

    private static void AssertRoundTrip(byte[] bytes)
    {
        NbtTag tag = NbtReader.ReadRoot(bytes, out string name);
        Assert.Equal(bytes, NbtWriter.Write(tag, name));
    }

    [Fact]
    public void HelloWorld_ParsesAndWritesExactBytes()
    {
        byte[] bytes = Concat(10, "hello world", 8, "name", "Bananrama", 0);
        NbtTag root = NbtReader.ReadRoot(bytes, out string name);
        Assert.Equal("hello world", name);
        NbtCompound c = Assert.IsType<NbtCompound>(root);
        Assert.Equal("Bananrama", c.GetString("name"));

        NbtCompound built = new NbtCompound();
        built["name"] = new NbtString("Bananrama");
        Assert.Equal(bytes, NbtWriter.Write(built, "hello world"));
    }

    [Fact]
    public void AllTypes_RoundTrip_ByteIdentical()
    {
        byte[] bytes = NbtWriter.Write(AllTypes());
        AssertRoundTrip(bytes);
        NbtCompound back = NbtReader.ReadCompound(bytes);
        Assert.True(NbtTag.DeepEquals(AllTypes(), back));
        Assert.Equal(Enumerable.Range(1, 12).Select(i => (NbtType)i).ToArray(), back.Select(e => e.Value.Type).ToArray());
    }

    [Fact]
    public void NestedListsAndCompounds_RoundTrip_ByteIdentical()
    {
        NbtCompound root = new NbtCompound();
        NbtList outer = new NbtList(NbtType.List);
        for (int i = 0; i < 3; i++)
        {
            NbtList inner = new NbtList(NbtType.Compound);
            for (int j = 0; j <= i; j++)
            {
                NbtCompound c = new NbtCompound();
                c["i"] = new NbtInt(i);
                NbtCompound deeper = new NbtCompound();
                deeper["j"] = new NbtLongArray(new[] { (long)j, -j });
                c["deeper"] = deeper;
                inner.Add(c);
            }
            outer.Add(inner);
        }
        root["outer"] = outer;
        byte[] bytes = NbtWriter.Write(root);
        AssertRoundTrip(bytes);
        NbtCompound back = NbtReader.ReadCompound(bytes);
        NbtList o = back.Get<NbtList>("outer")!;
        Assert.Equal(NbtType.List, o.ElementType);
        Assert.Equal(3, ((NbtList)o[2]).Count);
    }

    [Fact]
    public void LongArrayAndNegativeValues_PreserveExactValues()
    {
        long[] longs = { long.MinValue, -1, 0, 1, long.MaxValue, unchecked((long)0x8000_0000_0000_0001UL) };
        NbtCompound root = new NbtCompound();
        root["data"] = new NbtLongArray(longs);
        root["neg_byte"] = new NbtByte(-1);
        root["neg_short"] = new NbtShort(-300);
        root["neg_int"] = new NbtInt(-123456789);
        root["neg_double"] = new NbtDouble(-0.0);
        byte[] bytes = NbtWriter.Write(root);
        AssertRoundTrip(bytes);
        NbtCompound back = NbtReader.ReadCompound(bytes);
        Assert.Equal(longs, back.Get<NbtLongArray>("data")!.Value);
        Assert.Equal(-1, back.Get<NbtByte>("neg_byte")!.Value);
        Assert.Equal(-300, back.Get<NbtShort>("neg_short")!.Value);
        Assert.Equal(-123456789, back.Get<NbtInt>("neg_int")!.Value);
        Assert.True(double.IsNegative(back.Get<NbtDouble>("neg_double")!.Value));
    }

    [Fact]
    public void EmptyCompoundAndEmptyLists_PreserveElementType()
    {
        byte[] bytes = Concat(10, "",
            10, "empty", 0,
            9, "end_list", 0, new byte[] { 0, 0, 0, 0 },
            9, "compound_list", 10, new byte[] { 0, 0, 0, 0 },
            0);
        AssertRoundTrip(bytes);
        NbtCompound back = NbtReader.ReadCompound(bytes);
        Assert.Equal(0, back.Get<NbtCompound>("empty")!.Count);
        Assert.Equal(NbtType.End, back.Get<NbtList>("end_list")!.ElementType);
        Assert.Equal(NbtType.Compound, back.Get<NbtList>("compound_list")!.ElementType);
    }

    [Fact]
    public void UnicodeStrings_UseModifiedUtf8AndRoundTrip()
    {
        string text = "钻石镐 ⛏ 😀 \0 end";
        NbtCompound root = new NbtCompound();
        root["中文键"] = new NbtString(text);
        byte[] bytes = NbtWriter.Write(root);
        AssertRoundTrip(bytes);
        Assert.Equal(text, NbtReader.ReadCompound(bytes).GetString("中文键"));

        byte[] emojiMutf8 = { 0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80 };
        Assert.True(Contains(bytes, emojiMutf8));
        Assert.True(Contains(bytes, new byte[] { 0xC0, 0x80 }));
        Assert.False(Contains(bytes, new byte[] { 0xF0, 0x9F, 0x98, 0x80 }));
    }

    [Fact]
    public void StandardUtf8FourByteSequence_DecodesAndKeepsOriginalBytes()
    {
        byte[] str = { 0x00, 0x06, (byte)'a', 0xF0, 0x9F, 0x98, 0x80, (byte)'b' };
        byte[] bytes = Concat(10, "", 8, "s", str, 0);
        AssertRoundTrip(bytes);
        NbtCompound back = NbtReader.ReadCompound(bytes);
        Assert.Equal("a😀b", back.GetString("s"));

        back.Get<NbtString>("s")!.Value = "a😀b";
        byte[] rewritten = NbtWriter.Write(back);
        Assert.True(Contains(rewritten, new byte[] { 0xED, 0xA0, 0xBD, 0xED, 0xB8, 0x80 }));
    }

    [Fact]
    public void InvalidUtf8Bytes_AreReplacedButRoundTripExactly()
    {
        byte[] str = { 0x00, 0x03, 0xFF, (byte)'x', 0xC3 };
        byte[] bytes = Concat(10, "", 8, "s", str, 0);
        AssertRoundTrip(bytes);
        Assert.Equal("\uFFFDx\uFFFD", NbtReader.ReadCompound(bytes).GetString("s"));
    }

    private static bool Contains(byte[] hay, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= hay.Length; i++)
        {
            if (hay.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return true;
            }
        }
        return false;
    }

    [Fact]
    public void Compound_KeepsInsertionOrder_AndReplacesInPlace()
    {
        NbtCompound c = new NbtCompound();
        c["z"] = new NbtInt(1);
        c["a"] = new NbtInt(2);
        c["m"] = new NbtInt(3);
        c["a"] = new NbtInt(20);
        Assert.Equal(new[] { "z", "a", "m" }, c.Names.ToArray());
        NbtCompound back = NbtReader.ReadCompound(NbtWriter.Write(c));
        Assert.Equal(new[] { "z", "a", "m" }, back.Names.ToArray());
        Assert.Equal(20, back.GetInteger("a"));
        Assert.True(back.Remove("a"));
        Assert.Equal(new[] { "z", "m" }, back.Names.ToArray());
        Assert.Equal(3, back.GetInteger("m"));
    }

    [Fact]
    public void DeepEquals_IgnoresCompoundOrderButNotListOrder()
    {
        NbtCompound a = new NbtCompound();
        a["x"] = new NbtInt(1);
        a["y"] = new NbtString("s");
        NbtCompound b = new NbtCompound();
        b["y"] = new NbtString("s");
        b["x"] = new NbtInt(1);
        Assert.True(NbtTag.DeepEquals(a, b));

        NbtList l1 = new NbtList(NbtType.Int);
        l1.Add(new NbtInt(1));
        l1.Add(new NbtInt(2));
        NbtList l2 = new NbtList(NbtType.Int);
        l2.Add(new NbtInt(2));
        l2.Add(new NbtInt(1));
        Assert.False(NbtTag.DeepEquals(l1, l2));

        b["x"] = new NbtLong(1);
        Assert.False(NbtTag.DeepEquals(a, b));
        Assert.True(NbtTag.DeepEquals(null, null));
        Assert.False(NbtTag.DeepEquals(a, null));
    }

    [Fact]
    public void DeepEquals_ComparesFloatsBitwise()
    {
        Assert.True(NbtTag.DeepEquals(new NbtFloat(float.NaN), new NbtFloat(float.NaN)));
        Assert.True(NbtTag.DeepEquals(new NbtDouble(double.NaN), new NbtDouble(double.NaN)));
        Assert.False(NbtTag.DeepEquals(new NbtDouble(0.0), new NbtDouble(-0.0)));
        Assert.False(NbtTag.DeepEquals(new NbtFloat(1f), new NbtFloat(1.0000001f)));
    }

    [Fact]
    public void Clone_IsDeepAndIndependent()
    {
        NbtCompound original = AllTypes();
        NbtCompound copy = (NbtCompound)original.Clone();
        Assert.True(NbtTag.DeepEquals(original, copy));
        copy.Get<NbtLongArray>("longs")!.Value[0] = 42;
        copy.Get<NbtCompound>("compound")!["x"] = new NbtInt(8);
        Assert.Equal(-1L, original.Get<NbtLongArray>("longs")!.Value[0]);
        Assert.Equal(7, original.Get<NbtCompound>("compound")!.GetInteger("x"));
        Assert.False(NbtTag.DeepEquals(original, copy));
    }

    [Fact]
    public void NonCompoundRoot_RoundTrip()
    {
        NbtList list = new NbtList(NbtType.String);
        list.Add(new NbtString("a"));
        list.Add(new NbtString("b"));
        byte[] bytes = NbtWriter.Write(list, "root");
        AssertRoundTrip(bytes);
        NbtTag back = NbtReader.ReadRoot(bytes, out string name);
        Assert.Equal("root", name);
        Assert.Equal(2, Assert.IsType<NbtList>(back).Count);

        byte[] intRoot = NbtWriter.Write(new NbtInt(-5));
        AssertRoundTrip(intRoot);
        Assert.Throws<InvalidDataException>(() => NbtReader.ReadCompound(intRoot));
    }

    [Fact]
    public void TruncatedData_ThrowsInvalidDataAtEveryCut()
    {
        byte[] bytes = NbtWriter.Write(AllTypes());
        for (int cut = 0; cut < bytes.Length; cut++)
        {
            byte[] part = bytes.Take(cut).ToArray();
            Assert.Throws<InvalidDataException>(() => NbtReader.ReadRoot(part, out _));
        }
    }

    [Fact]
    public void NegativeOrHugeArrayLength_ThrowsInvalidData()
    {
        byte[] negative = Concat(10, "", 12, "l", new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 0);
        InvalidDataException ex = Assert.Throws<InvalidDataException>(() => NbtReader.ReadRoot(negative, out _));
        Assert.Contains("负数", ex.Message);
        byte[] huge = Concat(10, "", 11, "l", new byte[] { 0x10, 0, 0, 0 }, 0);
        Assert.Throws<InvalidDataException>(() => NbtReader.ReadRoot(huge, out _));
    }

    [Fact]
    public void UnknownTagTypeAndEndListWithItems_ThrowInvalidData()
    {
        byte[] unknown = Concat(10, "", 13, "x", 0);
        Assert.Throws<InvalidDataException>(() => NbtReader.ReadRoot(unknown, out _));
        byte[] endList = Concat(10, "", 9, "x", 0, new byte[] { 0, 0, 0, 1 }, 0);
        Assert.Throws<InvalidDataException>(() => NbtReader.ReadRoot(endList, out _));
        Assert.Throws<InvalidDataException>(() => NbtReader.ReadRoot(new byte[] { 0 }, out _));
    }

    [Fact]
    public void DeepNesting_ThrowsInsteadOfStackOverflow()
    {
        MemoryStream ms = new MemoryStream();
        ms.Write(Concat(9, ""));
        for (int i = 0; i < 2000; i++)
        {
            ms.Write(new byte[] { 9, 0, 0, 0, 1 });
        }
        ms.Write(new byte[] { 0, 0, 0, 0, 0 });
        Assert.Throws<InvalidDataException>(() => NbtReader.ReadRoot(ms.ToArray(), out _));
    }

    [Fact]
    public void List_RejectsMixedElementTypes()
    {
        NbtList list = new NbtList(NbtType.End);
        list.Add(new NbtInt(1));
        Assert.Equal(NbtType.Int, list.ElementType);
        Assert.Throws<ArgumentException>(() => list.Add(new NbtString("x")));
    }
}
