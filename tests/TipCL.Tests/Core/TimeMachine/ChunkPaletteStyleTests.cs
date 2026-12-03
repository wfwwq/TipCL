// 26.3 区块 palette 写法回归：同一个区块里空段写纯字符串、带属性的段写复合条目。
// 真实事故：回滚只改金块，但编码时把整块（包括小麦）写成字符串 palette，
// 服务端把 "minecraft:wheat[age=7]" 当资源名解析失败 → 小麦读成空气。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

public class ChunkPaletteStyleTests
{
    // ————— 构造 —————

    /// <summary>26.x 复合条目：无属性 {"":name}，有属性 {id,properties}。</summary>
    private static NbtCompound IdEntry(string name, params (string Key, string Value)[] props)
    {
        NbtCompound c = new NbtCompound();
        if (props.Length == 0)
        {
            c.Set("", new NbtString(name));
            return c;
        }
        c.Set("id", new NbtString(name));
        NbtCompound p = new NbtCompound();
        foreach ((string key, string value) in props) p.Set(key, new NbtString(value));
        c.Set("properties", p);
        return c;
    }

    private static NbtCompound NameEntry(string name, params (string Key, string Value)[] props)
    {
        NbtCompound c = new NbtCompound();
        c.Set("Name", new NbtString(name));
        if (props.Length > 0)
        {
            NbtCompound p = new NbtCompound();
            foreach ((string key, string value) in props) p.Set(key, new NbtString(value));
            c.Set("Properties", p);
        }
        return c;
    }

    private static NbtCompound Section(int y, IReadOnlyList<NbtTag> palette, ushort[]? blocks, NbtTagType paletteType)
    {
        NbtCompound sec = new NbtCompound();
        sec.Set("Y", new NbtByte((sbyte)y));
        NbtList list = new NbtList(paletteType);
        foreach (NbtTag t in palette) list.Add(t);
        NbtCompound states = new NbtCompound();
        states.Set("palette", list);
        if (palette.Count > 1)
        {
            states.Set("data", new NbtLongArray(ChunkCodec.PackLongs(palette.Count, blocks ?? new ushort[4096])));
        }
        sec.Set("block_states", states);
        return sec;
    }

    private static NbtCompound Root(params NbtCompound[] sections)
    {
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(5023));
        root.Set("Status", new NbtString("minecraft:full"));
        NbtList list = new NbtList(NbtTagType.Compound);
        foreach (NbtCompound s in sections) list.Add(s);
        root.Set("sections", list);
        return root;
    }

    private static NbtList PaletteOf(NbtCompound root, int sectionY)
    {
        NbtList sections = Assert.IsType<NbtList>(root.Get("sections"));
        NbtCompound sec = sections.Items.OfType<NbtCompound>().Single(s => SectionY(s) == sectionY);
        return Assert.IsType<NbtList>(sec.GetCompound("block_states")!.Get("palette"));
    }

    private static int SectionY(NbtCompound sec)
        => sec.Get("Y") is NbtByte b ? b.Value : sec.GetInt("Y");

    private static void AssertAllBlocks(DecodedChunk expected, DecodedChunk actual)
    {
        foreach (KeyValuePair<int, SectionData> kv in expected.Sections)
        {
            Assert.True(actual.Sections.TryGetValue(kv.Key, out SectionData? got), "段 Y=" + kv.Key + " 丢了");
            for (int i = 0; i < 4096; i++)
            {
                int want = kv.Value.PaletteIds[kv.Value.Blocks[i]];
                int have = got!.PaletteIds[got.Blocks[i]];
                if (want != have)
                {
                    int y = kv.Key * 16 + ((i >> 8) & 15);
                    int z = (i >> 4) & 15;
                    int x = i & 15;
                    Assert.Fail($"Y={kv.Key} ({x},{y},{z}): 期望 {expected.Table.Get(want)}，实际 {actual.Table.Get(have)}");
                }
            }
        }
    }

    // ————— 用例 —————

    /// <summary>
    /// 真实 26.3 布局：有属性的 -4 段是复合条目，其余空段是纯字符串。
    /// 编码必须逐段保持写法；把 -4 段也写成字符串就会让小麦变成空气。
    /// </summary>
    [Fact]
    public void 混用写法_属性段保持复合_空段保持字符串()
    {
        BlockStateTable table = new BlockStateTable();
        ushort[] blocks = new ushort[4096];
        blocks[0] = 0;  // bedrock
        blocks[1] = 1;  // farmland（无属性）
        blocks[2] = 3;  // wheat[age=7]（有属性）
        NbtCompound root = Root(
            Section(-4, new NbtTag[]
            {
                IdEntry("minecraft:bedrock"),
                IdEntry("minecraft:farmland"),
                IdEntry("minecraft:air"),
                IdEntry("minecraft:wheat", ("age", "7")),
            }, blocks, NbtTagType.Compound),
            Section(-3, new NbtTag[] { new NbtString("minecraft:air") }, null, NbtTagType.String),
            Section(-2, new NbtTag[] { new NbtString("minecraft:air") }, null, NbtTagType.String));

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(PaletteStyle.Id, chunk.Sections[-4].Style);
        Assert.Equal(PaletteStyle.String, chunk.Sections[-3].Style);
        Assert.Equal(PaletteStyle.Id, chunk.Style); // 新段默认跟复合写法
        Assert.Equal(table.Intern("minecraft:farmland"), chunk.GetBlock(1, -64, 0));
        Assert.Equal(table.Intern("minecraft:wheat[age=7]"), chunk.GetBlock(2, -64, 0));

        // 改一个方块（回滚会做的事），确认编码后其它格不丢。
        chunk.SetBlock(0, -64, 0, table.Intern("minecraft:air"));
        NbtCompound encoded = ChunkCodec.Encode(chunk, table);

        NbtList propPalette = PaletteOf(encoded, -4);
        Assert.All(propPalette.Items, t => Assert.IsType<NbtCompound>(t));
        NbtCompound wheatEntry = propPalette.Items.OfType<NbtCompound>()
            .Single(c => c.GetString("id") == "minecraft:wheat");
        Assert.Equal("7", wheatEntry.GetCompound("properties")!.GetString("age"));

        NbtList emptyPalette = PaletteOf(encoded, -3);
        Assert.All(emptyPalette.Items, t => Assert.Equal("minecraft:air", Assert.IsType<NbtString>(t).Value));

        DecodedChunk again = ChunkCodec.Decode(encoded, table);
        AssertAllBlocks(chunk, again);
        Assert.Equal(table.Intern("minecraft:air"), again.GetBlock(0, -64, 0));
    }

    /// <summary>
    /// 旧实现的产物：字符串段里出现 "minecraft:wheat[age=7]"。编码时必须补成复合写法，
    /// 不能再把带属性的规范串写回字符串（26.3 读成空气）。
    /// </summary>
    [Fact]
    public void 字符串段里的带属性状态_编码时改写复合条目()
    {
        BlockStateTable table = new BlockStateTable();
        ushort[] blocks = new ushort[4096];
        blocks[0] = 0;
        blocks[1] = 1;
        NbtCompound root = Root(
            Section(-4, new NbtTag[]
            {
                new NbtString("minecraft:farmland"),
                new NbtString("minecraft:wheat[age=7]"),
            }, blocks, NbtTagType.String));

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(PaletteStyle.String, chunk.Sections[-4].Style);
        Assert.Equal(table.Intern("minecraft:wheat[age=7]"), chunk.GetBlock(1, -64, 0));

        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtList palette = PaletteOf(encoded, -4);
        Assert.All(palette.Items, t => Assert.IsType<NbtCompound>(t));
        Assert.DoesNotContain(palette.Items.OfType<NbtString>(), s => s.Value.Contains('['));
        DecodedChunk again = ChunkCodec.Decode(encoded, table);
        AssertAllBlocks(chunk, again);
    }

    /// <summary>纯资源名的字符串 palette 是 26.3 的正常写法（无属性段），必须原样保留。</summary>
    [Fact]
    public void 字符串palette_无属性状态_保持字符串()
    {
        BlockStateTable table = new BlockStateTable();
        ushort[] blocks = new ushort[4096];
        for (int i = 0; i < 4096; i++) blocks[i] = (ushort)(i % 3);
        NbtCompound root = Root(
            Section(-4, new NbtTag[]
            {
                new NbtString("minecraft:bedrock"),
                new NbtString("minecraft:farmland"),
                new NbtString("minecraft:air"),
            }, blocks, NbtTagType.String));

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtList palette = PaletteOf(encoded, -4);
        Assert.All(palette.Items, t => Assert.IsType<NbtString>(t));
        DecodedChunk again = ChunkCodec.Decode(encoded, table);
        AssertAllBlocks(chunk, again);
    }

    /// <summary>1.18–1.21 的 Name 写法不能被 26.x 的写法带跑，反之亦然。</summary>
    [Fact]
    public void 旧版Name写法_编码后仍是Name()
    {
        BlockStateTable table = new BlockStateTable();
        ushort[] blocks = new ushort[4096];
        blocks[5] = 1;
        NbtCompound root = Root(
            Section(0, new NbtTag[]
            {
                NameEntry("minecraft:stone"),
                NameEntry("minecraft:oak_door", ("facing", "east"), ("half", "lower"), ("hinge", "left"), ("open", "false"), ("powered", "false")),
            }, blocks, NbtTagType.Compound));

        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(PaletteStyle.Name, chunk.Sections[0].Style);
        chunk.SetBlock(1, 0, 1, table.Intern("minecraft:stone"));
        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtList palette = PaletteOf(encoded, 0);
        Assert.All(palette.Items, t =>
        {
            NbtCompound c = Assert.IsType<NbtCompound>(t);
            Assert.True(c.Has("Name"));
            Assert.False(c.Has("id"));
            Assert.False(c.Has(""));
        });
        AssertAllBlocks(chunk, ChunkCodec.Decode(encoded, table));
    }

    /// <summary>
    /// 逐格全量比对：混合写法 + farmland/wheat/带 properties 的方块，
    /// 解码 → 每段改一块 → 编码（落 NBT 字节）→ 再解码，4096×N 格必须一致。
    /// </summary>
    [Fact]
    public void 混合写法_逐格roundtrip_全部一致()
    {
        BlockStateTable table = new BlockStateTable();
        int count = 8;
        List<NbtTag> compound = new List<NbtTag>
        {
            IdEntry("minecraft:bedrock"),
            IdEntry("minecraft:dirt"),
            IdEntry("minecraft:grass_block"),
            IdEntry("minecraft:farmland"),
            IdEntry("minecraft:oak_planks"),
            IdEntry("minecraft:air"),
            IdEntry("minecraft:wheat", ("age", "7")),
            IdEntry("minecraft:oak_door", ("facing", "east"), ("half", "lower"), ("hinge", "left"), ("open", "false"), ("powered", "false")),
        };
        ushort[] blocks = new ushort[4096];
        Random rnd = new Random(20261204);
        for (int i = 0; i < 4096; i++) blocks[i] = (ushort)rnd.Next(count);

        NbtCompound root = Root(
            Section(-4, compound, blocks, NbtTagType.Compound),
            Section(-3, new NbtTag[] { new NbtString("minecraft:air") }, null, NbtTagType.String),
            Section(0, new NbtTag[] { new NbtString("minecraft:air") }, null, NbtTagType.String));
        DecodedChunk chunk = ChunkCodec.Decode(root, table);

        int wet = table.Intern("minecraft:farmland[moisture=7]");
        foreach (int sy in chunk.Sections.Keys.ToList())
        {
            int y = sy * 16;
            int next = chunk.GetBlock(0, y, 0) == wet ? table.Intern("minecraft:gold_block") : wet;
            chunk.SetBlock(0, y, 0, next);
        }

        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        DecodedChunk again = ChunkCodec.Decode((NbtCompound)NbtIo.Read(NbtIo.Write(encoded)), table);
        AssertAllBlocks(chunk, again);
    }

    /// <summary>
    /// 写回层回归：同一段里只回滚金块，farmland / wheat[age=7] 和其它方块一律不能被覆盖，
    /// 且写回后的 palette 仍是复合条目（否则服务端会把小麦读成空气）。
    /// </summary>
    [Fact]
    public void 回滚金块_同段农田和小麦原样保留()
    {
        string worldDir = Path.Combine(Path.GetTempPath(), "tipcl-apply-" + Guid.NewGuid().ToString("N"));
        try
        {
            BlockStateTable table = new BlockStateTable();
            int air = table.Intern("minecraft:air");
            int farmland = table.Intern("minecraft:farmland");
            int wheat = table.Intern("minecraft:wheat[age=7]");
            int gold = table.Intern("minecraft:gold_block");

            ushort[] blocks = new ushort[4096];
            int farmlandIndex = ((1 << 8) | (1 << 4) | 1);
            int wheatIndex = ((2 << 8) | (1 << 4) | 1);
            int goldIndex = ((1 << 8) | (5 << 4) | 5);
            blocks[farmlandIndex] = 1;
            blocks[wheatIndex] = 2;
            blocks[goldIndex] = 3;
            NbtCompound root = Root(
                Section(0, new NbtTag[]
                {
                    IdEntry("minecraft:air"),
                    IdEntry("minecraft:farmland"),
                    IdEntry("minecraft:wheat", ("age", "7")),
                    IdEntry("minecraft:gold_block"),
                }, blocks, NbtTagType.Compound));

            string regionDir = Path.Combine(worldDir, "dimensions", "minecraft", "overworld", "region");
            Directory.CreateDirectory(regionDir);
            string regionPath = Path.Combine(regionDir, "r.0.0.mca");
            using (RegionFile region = RegionFile.Open(regionPath))
            {
                region.SetChunk(0, 0, NbtIo.Write(root), 2);
                region.Save();
            }

            RollbackPlan plan = new RollbackPlan();
            plan.Writes.Add(new PlannedWrite
            {
                Change = new BlockChange { X = 5, Y = 1, Z = 5, Before = air, After = gold },
                HeadState = gold,
                WriteBe = false,
            });
            RollbackApplyResult result = RollbackApplier.Apply(plan, worldDir, table);
            Assert.True(result.Ok, string.Join("; ", result.Errors));

            using RegionFile after = RegionFile.Open(regionPath);
            NbtCompound raw = (NbtCompound)NbtIo.Read(after.ReadChunkRaw(0, 0)!);
            DecodedChunk chunk = ChunkCodec.Decode(raw, table);
            Assert.Equal(air, chunk.GetBlock(5, 1, 5));
            Assert.Equal(farmland, chunk.GetBlock(1, 1, 1));
            Assert.Equal(wheat, chunk.GetBlock(1, 2, 1));

            NbtList palette = PaletteOf(raw, 0);
            Assert.All(palette.Items, t => Assert.IsType<NbtCompound>(t));
            Assert.DoesNotContain(palette.Items.OfType<NbtString>(), s => s.Value.Contains('['));
        }
        finally
        {
            try { Directory.Delete(worldDir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>回滚写进原本不存在的段时，新段必须用区块的默认写法，不能落回 Name。</summary>
    [Fact]
    public void 新建section_沿用26x复合写法()
    {
        BlockStateTable table = new BlockStateTable();
        NbtCompound root = Root(
            Section(0, new NbtTag[] { IdEntry("minecraft:bedrock") }, null, NbtTagType.Compound));
        DecodedChunk chunk = ChunkCodec.Decode(root, table);
        Assert.Equal(PaletteStyle.Id, chunk.Style);

        chunk.SetBlock(0, 320, 0, table.Intern("minecraft:wheat[age=7]"));
        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        NbtList palette = PaletteOf(encoded, 20);
        NbtCompound entry = Assert.IsType<NbtCompound>(palette.Items[0]);
        Assert.True(entry.Has("id") || entry.Has(""));
        DecodedChunk again = ChunkCodec.Decode(encoded, table);
        Assert.Equal(table.Intern("minecraft:wheat[age=7]"), again.GetBlock(0, 320, 0));
    }
}
