// 写回后的光照 / 高度图（§12.4）：
//   1) 造一个内存 26.3 区块（2 个 section、带旧 SkyLight/BlockLight 与旧 Heightmaps），
//      走完整 RollbackApplier 写回，断言光照数组没了、isLightOn=0、三种高度图与手算一致；
//   2) 有真实 26.3 存档时找一个 full 区块做一次读→写回→再读，断言 ChunkCodec 仍能解码、
//      Heightmaps 长度合法；没有就打印原因跳过。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;
using Xunit.Abstractions;

namespace TipCL.Tests.Core.TimeMachine;

public class ChunkPostWriteTests
{
    private const int HeightmapLongs9Bit = 37; // 256 列 ÷ 每 long 7 列 = 37
    private static readonly string[] HeightmapKeys =
    {
        "MOTION_BLOCKING", "MOTION_BLOCKING_NO_LEAVES", "WORLD_SURFACE", "OCEAN_FLOOR",
    };

    private readonly ITestOutputHelper _output;

    public ChunkPostWriteTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void 写回_清光照并重算高度图_手算列一致()
    {
        string root = Path.Combine(Path.GetTempPath(), "tipcl-tm-hm-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string worldDir = Path.Combine(root, "world");
        string regionDir = Path.Combine(worldDir, "region");
        try
        {
            Directory.CreateDirectory(regionDir);
            BlockStateTable table = new BlockStateTable();
            int air = table.Air;
            int stone = table.Intern("minecraft:stone");
            int water = table.Intern("minecraft:water");
            int leaves = table.Intern("minecraft:oak_leaves[persistent=true]");

            // 26.3（DataVersion 5023）超平坦区块的骨架：yPos=-4 → minY=-64。
            // 只放 2 个 section：Y=-4 只带光照；Y=4 放测试列。旧 Heightmaps 用 37 个 long
            // （9 位一列），写回时应按这个位宽重算。
            NbtCompound chunkRoot = new NbtCompound();
            chunkRoot.Set("DataVersion", new NbtInt(5023));
            chunkRoot.Set("Status", new NbtString("minecraft:full"));
            chunkRoot.Set("xPos", new NbtInt(0));
            chunkRoot.Set("zPos", new NbtInt(0));
            chunkRoot.Set("yPos", new NbtInt(-4));
            DecodedChunk chunk = new DecodedChunk { Root = chunkRoot, Table = table };
            chunk.SetBlock(0, -64, 0, air);
            for (int y = 64; y <= 67; y++) chunk.SetBlock(2, y, 2, water); // 水柱，顶在 y=67
            chunk.SetBlock(3, 69, 3, stone);
            chunk.SetBlock(3, 70, 3, leaves);                              // 树叶列，NO_LEAVES 要低一格
            chunkRoot = ChunkCodec.Encode(chunk, table);
            AddStaleDerivedData(chunkRoot);

            string regionPath = Path.Combine(regionDir, "r.0.0.mca");
            using (RegionFile region = RegionFile.Open(regionPath))
            {
                region.SetChunk(0, 0, NbtIo.Write(chunkRoot), 2);
                region.Save();
            }

            // 模拟「玩家挖掉了一块石头」后回滚：Head 是空气，计划把 y=70 的石头写回去。
            RollbackPlan plan = new RollbackPlan();
            BlockChange change = new BlockChange
            {
                Dimension = Dimensions.Overworld,
                X = 1, Y = 70, Z = 1,
                Before = stone,
                After = air,
            };
            plan.Writes.Add(new PlannedWrite { Change = change, HeadState = air, WriteBe = false });

            RollbackApplyResult result = RollbackApplier.Apply(plan, worldDir, table);
            Assert.True(result.Ok, string.Join("; ", result.Errors));
            Assert.Equal(1, result.BlocksWritten);

            NbtCompound written;
            using (RegionFile region = RegionFile.Open(regionPath))
            {
                byte[] raw = region.ReadChunkRaw(0, 0)!;
                written = (NbtCompound)NbtIo.Read(raw);
            }

            // 1) 光照数组全删，isLightOn=0，section 数量没变。
            NbtList sections = Assert.IsType<NbtList>(written.Get("sections"));
            Assert.Equal(2, sections.Count);
            foreach (NbtTag tag in sections.Items)
            {
                NbtCompound section = Assert.IsType<NbtCompound>(tag);
                Assert.False(section.Has("SkyLight"), "写回后 section 不该再有 SkyLight");
                Assert.False(section.Has("BlockLight"), "写回后 section 不该再有 BlockLight");
            }
            Assert.Equal((sbyte)0, Assert.IsType<NbtByte>(written.Get("isLightOn")).Value);

            // 2) 写回的方块确实在了，区块仍能按 26.3 的 palette 解码。
            DecodedChunk back = ChunkCodec.Decode(written, table);
            Assert.Equal(stone, back.GetBlock(1, 70, 1));
            Assert.Equal(water, back.GetBlock(2, 67, 2));

            // 3) Heightmaps：9 位一列、37 个 long，且与手算逐列一致。
            NbtCompound heightmaps = Assert.IsType<NbtCompound>(written.Get("Heightmaps"));
            Assert.False(written.Has("heightmaps"));
            Assert.True(heightmaps.Has("MY_CUSTOM"), "不认识的旧高度图键要保留");

            // 列序 index = x + z*16；值 = 最高方块 Y − minY(−64) + 1，0 = 全空气列。
            int[] expectedMotion = new int[256];
            int[] expectedNoLeaves = new int[256];
            int[] expectedSurface = new int[256];
            int[] expectedOceanFloor = new int[256];
            expectedMotion[1 + 1 * 16] = 135;           // 石头 y=70
            expectedNoLeaves[1 + 1 * 16] = 135;
            expectedSurface[1 + 1 * 16] = 135;
            expectedOceanFloor[1 + 1 * 16] = 135;
            expectedMotion[2 + 2 * 16] = 132;           // 水柱顶 y=67：水算 MOTION_BLOCKING
            expectedNoLeaves[2 + 2 * 16] = 132;
            expectedSurface[2 + 2 * 16] = 132;          // 水面算 WORLD_SURFACE
            // OCEAN_FLOOR 不算流体：这一列没有固体 → 0
            expectedMotion[3 + 3 * 16] = 135;           // 树叶 y=70 算挡路
            expectedNoLeaves[3 + 3 * 16] = 134;         // 去掉树叶后露出 y=69 的石头
            expectedSurface[3 + 3 * 16] = 135;
            expectedOceanFloor[3 + 3 * 16] = 135;

            AssertHeightmap(heightmaps, "MOTION_BLOCKING", expectedMotion, 9);
            AssertHeightmap(heightmaps, "MOTION_BLOCKING_NO_LEAVES", expectedNoLeaves, 9);
            AssertHeightmap(heightmaps, "WORLD_SURFACE", expectedSurface, 9);
            AssertHeightmap(heightmaps, "OCEAN_FLOOR", expectedOceanFloor, 9);

            // 全空气列 (0,0) 必须是 0，不能被「没算到」误判成有高度。
            Assert.Equal(0, Unpack(heightmaps, "MOTION_BLOCKING", 9)[0]);
            Assert.Equal(0, Unpack(heightmaps, "WORLD_SURFACE", 9)[0]);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception) { }
        }
    }

    [Fact]
    public void 真实26_3区块_写回后仍能被解码且高度图合法()
    {
        string? worldDir = FindRealWorld();
        if (worldDir == null)
        {
            _output.WriteLine("跳过：没有找到真实 26.3 存档（默认 " + DefaultRealSave +
                              "，可用环境变量 TIPCL_TM_REAL_SAVE 指向 saves/<world>）");
            return;
        }

        string regionDir = Dimensions.RegionDir(worldDir, Dimensions.Overworld);
        if (!Directory.Exists(regionDir))
        {
            _output.WriteLine("跳过：存档里没有主世界 region 目录: " + regionDir);
            return;
        }

        BlockStateTable table = new BlockStateTable();
        if (!TryFindFullChunk(regionDir, out NbtCompound? realRoot, out string file, out int lx, out int lz)
            || realRoot == null)
        {
            _output.WriteLine("跳过：region 目录里没有带 Heightmaps 的 full 区块: " + regionDir);
            return;
        }

        DecodedChunk chunk = ChunkCodec.Decode(realRoot, table);
        int beforeSections = chunk.Sections.Count;
        NbtCompound beforeHeightmaps = realRoot.GetCompound(ChunkPostWrite.HeightmapsKey)
                                        ?? realRoot.GetCompound(ChunkPostWrite.LegacyHeightmapsKey)
                                        ?? new NbtCompound();
        int beforeLightSections = 0;
        NbtList? beforeSectionsList = realRoot.GetList("sections");
        if (beforeSectionsList != null)
        {
            foreach (NbtTag tag in beforeSectionsList.Items)
            {
                if (tag is NbtCompound section && (section.Has("SkyLight") || section.Has("BlockLight")))
                    beforeLightSections++;
            }
        }
        long[]? beforeMotionRaw = (beforeHeightmaps.Get("MOTION_BLOCKING") as NbtLongArray)?.Value;
        int bits = beforeMotionRaw == null ? 0 : BitsForLength(beforeMotionRaw.Length);
        if (bits == 0)
        {
            _output.WriteLine("跳过：原始 Heightmaps 长度不在 1.18+ 的打包格式里（" +
                              (beforeMotionRaw?.Length.ToString() ?? "缺失") + "）");
            return;
        }
        int expectedLongs = beforeMotionRaw!.Length;
        int[] beforeMotion = Unpack(beforeHeightmaps, "MOTION_BLOCKING", bits);

        _output.WriteLine($"真实区块: {Path.GetFileName(file)} 局部 {lx},{lz}  " +
                          $"DataVersion={chunk.DataVersion} Status={chunk.Status} sections={beforeSections}");
        _output.WriteLine($"写回前: isLightOn={DescribeTag(realRoot.Get("isLightOn"))}  " +
                          $"带光 section={beforeLightSections}  " +
                          $"Heightmaps={DescribeHeightmaps(beforeHeightmaps)}");
        _output.WriteLine("写回前 Heightmaps.MOTION_BLOCKING 前两个 long: " + DescribeFirstLongs(beforeHeightmaps));

        // 只读存档、在内存里走一遍写回修补，不落盘。
        ChunkPostWrite.Prepare(chunk);
        Assert.Equal((sbyte)0, Assert.IsType<NbtByte>(chunk.Root.Get("isLightOn")).Value);
        NbtList sections = Assert.IsType<NbtList>(chunk.Root.Get("sections"));
        foreach (NbtTag tag in sections.Items)
        {
            NbtCompound section = Assert.IsType<NbtCompound>(tag);
            Assert.False(section.Has("SkyLight"));
            Assert.False(section.Has("BlockLight"));
        }

        NbtCompound encoded = ChunkCodec.Encode(chunk, table);
        DecodedChunk back = ChunkCodec.Decode(encoded, table);
        Assert.Equal(beforeSections, back.Sections.Count);

        // 方块必须原样读回：逐 section 比较 palette 下标数组。
        foreach (KeyValuePair<int, SectionData> kv in chunk.Sections)
        {
            Assert.True(back.Sections.ContainsKey(kv.Key), "section " + kv.Key + " 丢了");
            Assert.Equal(kv.Value.Blocks, back.Sections[kv.Key].Blocks);
        }

        NbtCompound afterHeightmaps = Assert.IsType<NbtCompound>(encoded.Get("Heightmaps"));
        foreach (string key in HeightmapKeys)
        {
            NbtLongArray array = Assert.IsType<NbtLongArray>(afterHeightmaps.Get(key));
            Assert.Equal(expectedLongs, array.Value.Length);
        }

        int[] afterMotion = Unpack(afterHeightmaps, "MOTION_BLOCKING", bits);
        int mismatch = 0;
        for (int i = 0; i < 256; i++) if (beforeMotion[i] != afterMotion[i]) mismatch++;
        _output.WriteLine($"写回后: isLightOn={DescribeTag(encoded.Get("isLightOn"))}  " +
                          $"带光 section={CountLightSections(encoded)}  " +
                          $"Heightmaps={DescribeHeightmaps(afterHeightmaps)}");
        _output.WriteLine("写回后 Heightmaps.MOTION_BLOCKING 前两个 long: " + DescribeFirstLongs(afterHeightmaps));
        _output.WriteLine($"与原始 MOTION_BLOCKING 相比不同的列: {mismatch}/256");
    }

    [Theory]
    [InlineData("minecraft:air", false)]
    [InlineData("minecraft:cave_air", false)]
    [InlineData("minecraft:void_air", false)]
    [InlineData("minecraft:water", false)]          // 流体不挡运动，但 MOTION_BLOCKING 会单独补回
    [InlineData("minecraft:lava", false)]
    [InlineData("minecraft:stone", true)]
    [InlineData("minecraft:oak_planks", true)]
    [InlineData("minecraft:oak_leaves", true)]      // 树叶挡运动，只从 NO_LEAVES 里排除
    [InlineData("minecraft:torch", false)]
    [InlineData("minecraft:oak_sign", false)]
    [InlineData("minecraft:oak_button", false)]
    [InlineData("minecraft:short_grass", false)]
    [InlineData("modid:whatever_machine", true)]    // 认不出的方块按挡路处理
    public void 方块形状_按名字近似(string name, bool blocksMotion)
    {
        Assert.Equal(blocksMotion, BlockShapes.BlocksMotion(name));
    }

    [Fact]
    public void 高度图打包_9位一列_不跨long()
    {
        int[] values = new int[256];
        values[0] = 4;
        values[6] = 135;   // 每 long 的第 7 列
        values[7] = 135;   // 下一个 long 的第 1 列
        long[] packed = ChunkPostWrite.Pack(values, 9);

        Assert.Equal(37, packed.Length);
        Assert.Equal(4L | (135L << 54), packed[0]);
        Assert.Equal(135L, packed[1] & 0x1FF);
        Assert.Throws<InvalidDataException>(() =>
        {
            int[] tooBig = new int[256];
            tooBig[0] = 512;   // 9 位放不下
            ChunkPostWrite.Pack(tooBig, 9);
        });
    }

    // ————— 造数据 / 断言 —————

    /// <summary>给区块塞进「过期」的光照与高度图：写回后必须被清掉/覆盖。</summary>
    private static void AddStaleDerivedData(NbtCompound root)
    {
        NbtList sections = Assert.IsType<NbtList>(root.Get("sections"));
        foreach (NbtTag tag in sections.Items)
        {
            NbtCompound section = Assert.IsType<NbtCompound>(tag);
            section.Set("SkyLight", new NbtByteArray(Enumerable.Repeat((byte)0xFF, 2048).ToArray()));
            section.Set("BlockLight", new NbtByteArray(new byte[2048]));
        }

        NbtCompound heightmaps = new NbtCompound();
        foreach (string key in HeightmapKeys)
        {
            heightmaps.Set(key, new NbtLongArray(Enumerable.Repeat(-1L, HeightmapLongs9Bit).ToArray()));
        }
        heightmaps.Set("MY_CUSTOM", new NbtLongArray(Enumerable.Repeat(7L, HeightmapLongs9Bit).ToArray()));
        root.Set("Heightmaps", heightmaps);
        root.Set("isLightOn", new NbtByte(1));
    }

    private static void AssertHeightmap(NbtCompound heightmaps, string key, int[] expectedValues, int bits)
    {
        NbtLongArray array = Assert.IsType<NbtLongArray>(heightmaps.Get(key));
        Assert.Equal(HeightmapLongs9Bit, array.Value.Length);
        Assert.Equal(IndependentPack(expectedValues, bits), array.Value);
        Assert.Equal(expectedValues, Unpack(heightmaps, key, bits));
    }

    /// <summary>测试侧独立解包：不调用生产代码，验位宽与「不跨 long」。</summary>
    private static int[] Unpack(NbtCompound heightmaps, string key, int bits)
    {
        long[] data = Assert.IsType<NbtLongArray>(heightmaps.Get(key)).Value;
        int perLong = 64 / bits;
        int mask = (1 << bits) - 1;
        int[] values = new int[256];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = (int)((data[i / perLong] >> ((i % perLong) * bits)) & mask);
        }
        return values;
    }

    /// <summary>测试侧独立打包：按 9 位一列、每 long 7 列、不跨 long。</summary>
    private static long[] IndependentPack(int[] values, int bits)
    {
        int perLong = 64 / bits;
        long[] data = new long[(values.Length + perLong - 1) / perLong];
        for (int i = 0; i < values.Length; i++)
        {
            data[i / perLong] |= (long)values[i] << ((i % perLong) * bits);
        }
        return data;
    }

    // ————— 真实存档 —————

    private const string DefaultRealSave = @"C:\Users\Administrator\.capy\work\tm-inst2\saves\tm2";

    private static string? FindRealWorld()
    {
        string? env = Environment.GetEnvironmentVariable("TIPCL_TM_REAL_SAVE");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env)) return env;
        if (Directory.Exists(DefaultRealSave)) return DefaultRealSave;
        return null;
    }

    /// <summary>找第一个「full 且带 Heightmaps」的区块；只读，不写回存档。</summary>
    private static bool TryFindFullChunk(string regionDir, out NbtCompound? root, out string file,
        out int localX, out int localZ)
    {
        root = null;
        file = "";
        localX = localZ = 0;
        int scanned = 0;
        foreach (string path in Directory.EnumerateFiles(regionDir, "*.mca").OrderBy(p => p, StringComparer.Ordinal))
        {
            RegionFile region;
            try { region = RegionFile.Open(path); }
            catch (Exception) { continue; }
            using (region)
            {
                for (int i = 0; i < 1024 && scanned < 600; i++)
                {
                    int lx = i & 31, lz = i >> 5;
                    if (!region.HasChunk(lx, lz)) continue;
                    scanned++;
                    byte[]? raw;
                    try { raw = region.ReadChunkRaw(lx, lz); }
                    catch (Exception) { continue; }
                    if (raw == null) continue;
                    NbtCompound candidate;
                    try { candidate = (NbtCompound)NbtIo.Read(raw); }
                    catch (Exception) { continue; }
                    if (candidate.GetString("Status") != "minecraft:full") continue;
                    if (!candidate.Has(ChunkPostWrite.HeightmapsKey)
                        && !candidate.Has(ChunkPostWrite.LegacyHeightmapsKey)) continue;
                    root = candidate;
                    file = path;
                    localX = lx;
                    localZ = lz;
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>256 列、每 long 装 floor(64/bits) 列时，数组长度 → 位宽；认不出返回 0。</summary>
    private static int BitsForLength(int length)
    {
        for (int bits = 5; bits <= 16; bits++)
        {
            int perLong = 64 / bits;
            if ((256 + perLong - 1) / perLong == length) return bits;
        }
        return 0;
    }

    private static string DescribeTag(NbtTag? tag)
        => tag == null ? "(无)" : tag.Type + ":" + (tag is NbtByte b ? b.Value.ToString() : tag.ToString());

    private static string DescribeHeightmaps(NbtCompound heightmaps)
    {
        List<string> parts = new List<string>();
        foreach (string key in HeightmapKeys)
        {
            parts.Add(key + "=" + (heightmaps.Get(key) is NbtLongArray a ? a.Value.Length + " longs" : "缺失"));
        }
        return string.Join(" ", parts);
    }

    private static string DescribeFirstLongs(NbtCompound heightmaps)
    {
        NbtLongArray? motion = heightmaps.Get("MOTION_BLOCKING") as NbtLongArray;
        if (motion == null || motion.Value.Length < 2) return "(不足两个 long)";
        return motion.Value[0] + ", " + motion.Value[1];
    }

    private static int CountLightSections(NbtCompound root)
    {
        NbtList? sections = root.GetList("sections");
        if (sections == null) return 0;
        int n = 0;
        foreach (NbtTag tag in sections.Items)
        {
            if (tag is NbtCompound section && (section.Has("SkyLight") || section.Has("BlockLight"))) n++;
        }
        return n;
    }
}
