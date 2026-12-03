// 26.3（DataVersion 5023）存档格式的回归用例：这两处和 1.18–1.21 不一样，改坏了真机就会读成空气或找不到 region。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class Format26Tests
{
    [Fact]
    public void 维度目录_两套布局都认()
    {
        Assert.Equal(Dimensions.Overworld, Dimensions.FromDir(""));
        Assert.Equal(Dimensions.Overworld, Dimensions.FromDir("region"));
        Assert.Equal(Dimensions.Overworld, Dimensions.FromDir("dimensions/minecraft/overworld"));
        Assert.Equal(Dimensions.Nether, Dimensions.FromDir("DIM-1"));
        Assert.Equal(Dimensions.Nether, Dimensions.FromDir("dimensions/minecraft/the_nether"));
        Assert.Equal(Dimensions.End, Dimensions.FromDir("dimensions/minecraft/the_end"));
        Assert.Equal("mythic:sky", Dimensions.FromDir("dimensions/mythic/sky"));

        string root = Path.Combine(Path.GetTempPath(), "tm26-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "dimensions", "minecraft", "overworld", "region"));
            string modern = Dimensions.RegionDir(root, Dimensions.Overworld);
            Assert.EndsWith(Path.Combine("dimensions", "minecraft", "overworld", "region"), modern);

            string root2 = Path.Combine(root, "classic");
            Directory.CreateDirectory(Path.Combine(root2, "region"));
            Assert.EndsWith("region", Dimensions.RegionDir(root2, Dimensions.Overworld));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception) { }
        }
    }

    [Fact]
    public void Palette26_空键与id属性两种条目都能解码并原样写回()
    {
        BlockStateTable table = new BlockStateTable();
        int bedrock = table.Intern("minecraft:bedrock");
        int air = table.Intern("minecraft:air");
        int wheat = table.Intern("minecraft:wheat[age=3]");

        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(5023));
        root.Set("Status", new NbtString("minecraft:full"));
        NbtCompound sec = new NbtCompound();
        sec.Set("Y", new NbtByte(-4));

        NbtCompound bare = new NbtCompound();
        bare.Set("", new NbtString("minecraft:bedrock"));
        NbtCompound withProps = new NbtCompound();
        withProps.Set("id", new NbtString("minecraft:wheat"));
        NbtCompound props = new NbtCompound();
        props.Set("age", new NbtString("3"));
        withProps.Set("properties", props);

        NbtList palette = new NbtList(NbtTagType.Compound);
        palette.Add(bare);
        palette.Add(new NbtCompound().Set("", new NbtString("minecraft:air")));
        palette.Add(withProps);
        NbtCompound states = new NbtCompound();
        states.Set("palette", palette);
        states.Set("data", new NbtLongArray(new long[256]));
        sec.Set("block_states", states);
        NbtList sections = new NbtList(NbtTagType.Compound);
        sections.Add(sec);
        root.Set("sections", sections);

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(PaletteStyle.Id, chunk.Style);
        Assert.Equal(bedrock, chunk.Sections[-4].PaletteIds[0]);
        Assert.Equal(air, chunk.Sections[-4].PaletteIds[1]);
        Assert.Equal(wheat, chunk.Sections[-4].PaletteIds[2]);
        Assert.Equal(bedrock, chunk.GetBlock(0, -64, 0));

        chunk.SetBlock(1, -64, 1, wheat);
        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtList? outSections = encoded.GetList("sections");
        NbtCompound? outSec = outSections?.Items[0] as NbtCompound;
        NbtList? outPalette = outSec?.GetCompound("block_states")?.GetList("palette");
        Assert.NotNull(outPalette);
        foreach (NbtTag t in outPalette!.Items)
        {
            Assert.IsType<NbtCompound>(t);
            NbtCompound c = (NbtCompound)t;
            Assert.True(c.Has("") || c.Has("id"), "26.x 的 palette 条目必须用 \"\" 或 id，不能写回 Name");
        }
        DecodedChunk again = ChunkCodec.Decode(encoded, table);
        Assert.Equal(wheat, again.GetBlock(1, -64, 1));
        Assert.Equal(bedrock, again.GetBlock(0, -64, 0));
    }

    [Fact]
    public void 新版Palette写回后旧版仍按Name写法()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        NbtCompound root = new NbtCompound();
        root.Set("Status", new NbtString("minecraft:full"));
        NbtCompound sec = new NbtCompound();
        sec.Set("Y", new NbtByte(0));
        NbtCompound entry = new NbtCompound();
        entry.Set("Name", new NbtString("minecraft:stone"));
        NbtList palette = new NbtList(NbtTagType.Compound);
        palette.Add(entry);
        NbtCompound states = new NbtCompound();
        states.Set("palette", palette);
        sec.Set("block_states", states);
        NbtList sections = new NbtList(NbtTagType.Compound);
        sections.Add(sec);
        root.Set("sections", sections);

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(PaletteStyle.Name, chunk.Style);
        chunk.SetBlock(0, 0, 0, stone);
        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtCompound outSec = (NbtCompound)encoded.GetList("sections")!.Items[0];
        NbtCompound outEntry = (NbtCompound)outSec.GetCompound("block_states")!.GetList("palette")!.Items[0];
        Assert.True(outEntry.Has("Name"));
    }
}
