// 时光机 Wave 1 · 方块状态规范化与 intern 表测试（设计稿 §5.3）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.Rollback;

public class RollbackBlockStateTests
{
    private static NbtCompound Entry(string name, params (string Key, string Value)[] props)
    {
        NbtCompound e = new NbtCompound();
        e["Name"] = new NbtString(name);
        if (props.Length == 0)
        {
            return e;
        }
        NbtCompound p = new NbtCompound();
        foreach ((string k, string v) in props)
        {
            p[k] = new NbtString(v);
        }
        e["Properties"] = p;
        return e;
    }

    [Fact]
    public void Canonical_SortsPropertiesByKey()
    {
        NbtCompound door = Entry("minecraft:oak_door", ("powered", "false"), ("half", "lower"), ("facing", "east"), ("open", "false"), ("hinge", "left"));
        Assert.Equal("minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]", BlockState.Canonical(door));
    }

    [Fact]
    public void Canonical_WithoutProperties_HasNoBrackets()
    {
        Assert.Equal("minecraft:stone", BlockState.Canonical(Entry("minecraft:stone")));
        NbtCompound emptyProps = Entry("minecraft:dirt");
        emptyProps["Properties"] = new NbtCompound();
        Assert.Equal("minecraft:dirt", BlockState.Canonical(emptyProps));
    }

    [Fact]
    public void DifferentPropertyOrder_MapsToSameId()
    {
        int a = BlockStateTable.GetId(Entry("minecraft:oak_stairs", ("facing", "north"), ("half", "bottom"), ("shape", "straight"), ("waterlogged", "false")));
        int b = BlockStateTable.GetId(Entry("minecraft:oak_stairs", ("waterlogged", "false"), ("shape", "straight"), ("half", "bottom"), ("facing", "north")));
        int c = BlockStateTable.GetId("minecraft:oak_stairs[shape=straight,facing=north,waterlogged=false,half=bottom]");
        Assert.Equal(a, b);
        Assert.Equal(a, c);
        Assert.Equal("minecraft:oak_stairs[facing=north,half=bottom,shape=straight,waterlogged=false]", BlockStateTable.GetName(a));
        Assert.NotEqual(a, BlockStateTable.GetId("minecraft:oak_stairs[facing=south,half=bottom,shape=straight,waterlogged=false]"));
    }

    [Fact]
    public void Air_IsAlwaysIdZero()
    {
        Assert.Equal(0, BlockStateTable.AirId);
        Assert.Equal(0, BlockStateTable.GetId("minecraft:air"));
        Assert.Equal(0, BlockStateTable.GetId(Entry("minecraft:air")));
        Assert.Equal("minecraft:air", BlockStateTable.GetName(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => BlockStateTable.GetName(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BlockStateTable.GetName(int.MaxValue));
    }

    [Fact]
    public void Parse_ReturnsNameAndSortedProps()
    {
        (string name, SortedDictionary<string, string> props) = BlockState.Parse("minecraft:wheat[age=7]");
        Assert.Equal("minecraft:wheat", name);
        Assert.Equal("7", props["age"]);

        (string n2, SortedDictionary<string, string> p2) = BlockState.Parse("minecraft:farmland[moisture=3,a=b]");
        Assert.Equal("minecraft:farmland", n2);
        Assert.Equal(new[] { "a", "moisture" }, p2.Keys.ToArray());

        (string n3, SortedDictionary<string, string> p3) = BlockState.Parse("minecraft:stone");
        Assert.Equal("minecraft:stone", n3);
        Assert.Empty(p3);

        Assert.Throws<FormatException>(() => BlockState.Parse("minecraft:wheat[age=7"));
        Assert.Throws<FormatException>(() => BlockState.Parse("minecraft:wheat[age]"));
    }

    [Fact]
    public void ToNbt_RoundTripsThroughCanonical()
    {
        string state = "minecraft:chest[facing=west,type=left,waterlogged=false]";
        NbtCompound nbt = BlockState.ToNbt(state);
        Assert.Equal("minecraft:chest", nbt.GetString("Name"));
        Assert.Equal(new[] { "facing", "type", "waterlogged" }, nbt.Get<NbtCompound>("Properties")!.Names.ToArray());
        Assert.Equal(state, BlockState.Canonical(nbt));
        Assert.False(BlockState.ToNbt("minecraft:stone").ContainsKey("Properties"));
    }

    [Fact]
    public void ConcurrentGetId_GivesOneIdPerState()
    {
        string[] states = Enumerable.Range(0, 200).Select(i => "tipcl_test:concurrent_" + i + "[b=" + (i % 3) + ",a=1]").ToArray();
        int[][] results = new int[8][];
        Parallel.For(0, 8, t =>
        {
            int[] ids = new int[states.Length];
            for (int k = 0; k < states.Length; k++)
            {
                int i = (k * 7 + t * 13) % states.Length;
                ids[i] = BlockStateTable.GetId(states[i]);
            }
            results[t] = ids;
        });
        for (int t = 1; t < 8; t++)
        {
            Assert.Equal(results[0], results[t]);
        }
        Assert.Equal(states.Length, results[0].Distinct().Count());
        for (int i = 0; i < states.Length; i++)
        {
            Assert.Equal(BlockState.Normalize(states[i]), BlockStateTable.GetName(results[0][i]));
        }
    }
}
