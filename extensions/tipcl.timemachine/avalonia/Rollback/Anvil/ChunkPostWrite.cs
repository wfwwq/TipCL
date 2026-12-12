// 写回方块之后的区块修补（§12.4）：清光照 + 重算高度图。
//
// 为什么写在这里：RollbackApplier 只负责「把方块值改回去」，但客户端的观感由随区块
// 存储的派生数据决定：
//   * sections[].SkyLight / BlockLight 是写盘时的快照，方块一变就对不上，客户端进世界
//     会先按旧数组点亮，表现为区块先黑一下或出现黑块；只置 isLightOn=0 在部分版本
//     （实测 26.3 / 1.21）仍会先读旧数组，所以这里把 Light 数组整段删掉，让游戏重算。
//   * Heightmaps 同理：它是服务端/客户端算天空高度、降雨、刷怪的输入；不重算的话
//     回滚出来的方块不在高度图里，天空高度会按旧值算。
//
// 口径（Heightmaps）：
//   * 键名以真实 26.3 区块为准：根级 "Heightmaps"（大写 H），子键 MOTION_BLOCKING
//     / MOTION_BLOCKING_NO_LEAVES / WORLD_SURFACE / OCEAN_FLOOR 都是 long[]。
//   * 打包：9 位一列、每 long 装 7 列（64/9）、不跨 long、共 37 个 long。用真实
//     26.3（DataVersion 5023）与 1.21.1 区块逐列解码验证过；不是 36 个 long 的
//     「跨 long」写法。
//   * 值 = 该列最高方块的 Y − minY + 1，0 表示整列没有方块；minY 取区块的 yPos×16
//     （26.3 主世界 −64）。列序 index = x + z×16。
//   * 判定：WORLD_SURFACE = 非空气；MOTION_BLOCKING = 挡运动或「流体状态非空」（vanilla 的
//     `blocksMotion() || !fluidState.isEmpty()`：水/岩浆本身、waterlogged=true 的含水方块、海带/海草/
//     气泡柱都算）；NO_LEAVES 再排除 *_leaves（含水树叶也排除）；OCEAN_FLOOR = 只看挡运动。方块形状只能
//     按名字近似，口径与已知误差（列顶 ±1 格）见 BlockShapes.cs。
//   * 为什么重算而不是删掉高度图让游戏补：原版加载时确实会对缺失的类型调用 Heightmap.primeHeightmaps
//     重算，但这依赖各版本 ChunkSerializer/SerializableChunkData 的实现细节，手头没有逐版本核对过的依据，
//     且客户端在区块发包前就要用到它；按名字重算在真实存档上逐列比对只差陈旧值（见下），风险更小。
//     1.13–1.17 只覆盖已有的键（见 LegacyChunkCodec.PostWrite）。
//   * 写回的流体（及区块内被拆掉一侧的邻格流体）安排 fluid_ticks，否则水要等方块更新才流动。
//
// 实测口径（96 个真实 full 区块、24576 列，DataVersion 3955/5023）：重算值与游戏写的高度图
// 只有 1 列不同；那一列方块是 y=-60 的空气而存档高度图写 5（旧回滚留下的陈旧值），
// 正是本类要修的 bug。
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback.Anvil;

/// <summary>写回后对区块做的两件修补：删光照数组、重算 Heightmaps。</summary>
public static class ChunkPostWrite
{
    /// <summary>26.3 / 1.18+ 的根键（大写 H）。</summary>
    public const string HeightmapsKey = "Heightmaps";

    /// <summary>少数工具/旧版本写的小写键，读到就升级成 <see cref="HeightmapsKey"/>。</summary>
    public const string LegacyHeightmapsKey = "heightmaps";

    /// <summary>16×16 列。</summary>
    public const int Columns = 256;

    /// <summary>游戏会读的四种高度图；前三种是任务要求的，OCEAN_FLOOR 一起算避免留下陈旧值。</summary>
    private static readonly string[] HeightmapKeys =
    {
        "MOTION_BLOCKING", "MOTION_BLOCKING_NO_LEAVES", "WORLD_SURFACE", "OCEAN_FLOOR",
    };

    /// <summary>写回一个区块之后的完整修补。调用方随后再走 ChunkCodec.Encode。</summary>
    public static void Prepare(DecodedChunk chunk)
    {
        if (chunk == null) throw new ArgumentNullException(nameof(chunk));
        if (chunk.Format != ChunkFormat.Modern)
        {
            // 1.17 及更早：光照/高度图的键和打包方式都不同，交给旧格式修补
            LegacyChunkCodec.PostWrite(chunk);
        }
        else
        {
            ClearLight(chunk.Root);
            RecomputeHeightmaps(chunk);
        }
        ScheduleFluidTicks(chunk);
    }

    /// <summary>
    /// 1.13+ 状态的四种高度图列顶（世界 Y；int.MinValue = 整列没有）。判定与原版 Heightmap.Types 一致：
    /// WORLD_SURFACE = 非空气；MOTION_BLOCKING = 挡运动 || 流体状态非空（含水方块、海带/海草/气泡柱都算）；
    /// NO_LEAVES 再排除树叶（含水树叶也排除）；OCEAN_FLOOR = 只看挡运动。
    /// </summary>
    internal static void ComputeColumns(DecodedChunk chunk, int[] surface, int[] motion, int[] noLeaves, int[] oceanFloor)
    {
        BlockStateTable table = chunk.Table ?? BlockStateTable.Shared;
        foreach (SectionData section in chunk.Sections.Values)
        {
            int baseY = section.Y * 16;
            int[] ids = section.PaletteIds;
            // 每个 palette 项一次性算好标志位：1=非空气 2=挡运动 4=流体 8=树叶
            byte[] flags = new byte[ids.Length];
            for (int p = 0; p < ids.Length; p++)
            {
                string state = table.Get(ids[p]);
                string name = table.NameOf(ids[p]);
                if (BlockShapes.IsAir(name)) continue;
                int f = 1;
                if (BlockShapes.BlocksMotion(name)) f |= 2;
                if (BlockShapes.HasFluid(state)) f |= 4;
                if (BlockShapes.IsLeaves(name)) f |= 8;
                flags[p] = (byte)f;
            }
            int count = Math.Min(4096, section.Blocks.Length);
            for (int i = 0; i < count; i++)
            {
                int pi = section.Blocks[i];
                if (pi >= flags.Length) continue;
                int f = flags[pi];
                if (f == 0) continue;

                int col = (i & 15) + (((i >> 4) & 15) << 4);
                int y = baseY + (i >> 8);
                if (y > surface[col]) surface[col] = y;
                if ((f & 6) == 0) continue;
                if (y > motion[col]) motion[col] = y;
                if ((f & 8) == 0 && y > noLeaves[col]) noLeaves[col] = y;
                if ((f & 2) != 0 && y > oceanFloor[col]) oceanFloor[col] = y;
            }
        }
    }

    // ————— 流体刻 —————

    /// <summary>
    /// 写回的格子（及其区块内的 6 个邻格）里有流体，就给它安排一个流体刻，否则回滚出来的水/岩浆
    /// 要等旁边有方块更新才会流动（典型：回滚拆掉的堤坝，水面悬在半空）。键名按格式：
    /// 1.18+ 根级 fluid_ticks、1.13–1.17 Level.LiquidTicks、1.12 及更早 Level.TileTicks（流动水/岩浆方块刻）。
    /// 相邻区块里的流体不在这里处理（不改动没写回的区块）。返回新加的刻数。
    /// </summary>
    public static int ScheduleFluidTicks(DecodedChunk chunk)
    {
        if (chunk == null) throw new ArgumentNullException(nameof(chunk));
        if (chunk.WrittenCount == 0) return 0;
        List<(int X, int Y, int Z)> cells = new List<(int X, int Y, int Z)>();
        int[] dx = { 0, 1, -1, 0, 0, 0, 0 };
        int[] dy = { 0, 0, 0, 1, -1, 0, 0 };
        int[] dz = { 0, 0, 0, 0, 0, 1, -1 };
        foreach ((int X, int Y, int Z) w in chunk.WrittenPositions())
        {
            for (int k = 0; k < dx.Length; k++) cells.Add((w.X + dx[k], w.Y + dy[k], w.Z + dz[k]));
        }
        return ScheduleFluidTicksAt(chunk, cells);
    }

    /// <summary>
    /// 给区块内指定格子（区块内 x/z 0..15、绝对 y；越界的忽略）里的流体安排流体刻，已经有刻的格子不重复加。
    /// 给「写回格贴着区块边、邻格在相邻区块」用：调用方算出相邻区块里贴边的那些格子传进来。返回新加的刻数。
    /// </summary>
    public static int ScheduleFluidTicksAt(DecodedChunk chunk, IEnumerable<(int X, int Y, int Z)> cells)
    {
        if (chunk == null) throw new ArgumentNullException(nameof(chunk));
        if (cells == null) throw new ArgumentNullException(nameof(cells));
        NbtCompound holder = chunk.Format == ChunkFormat.Modern ? chunk.Root : chunk.Root.GetCompound("Level") ?? chunk.Root;
        if (holder.Get("xPos") is not NbtInt xPos || holder.Get("zPos") is not NbtInt zPos) return 0;
        BlockStateTable table = chunk.Table ?? BlockStateTable.Shared;
        string key = chunk.Format switch
        {
            ChunkFormat.Modern => "fluid_ticks",
            ChunkFormat.Flattened => "LiquidTicks",
            _ => "TileTicks",
        };
        // 1.7 及更早的 TileTicks.i 是数字 ID（1.8 起两种都认）；没有 DataVersion 的旧档按数字写。
        bool numericId = chunk.Format == ChunkFormat.Numeric && chunk.DataVersion == 0;

        HashSet<long> seen = new HashSet<long>();
        List<(int X, int Y, int Z, string Id)> ticks = new List<(int X, int Y, int Z, string Id)>();
        foreach ((int x, int y, int z) in cells)
        {
            if (x < 0 || x > 15 || z < 0 || z > 15) continue;
            if (!chunk.Sections.ContainsKey(y >> 4)) continue;
            string? id = BlockShapes.FluidTickId(table.Get(chunk.GetBlock(x, y, z)), chunk.Format);
            if (id == null || !seen.Add(DecodedChunk.BlockEntityKey(x, y, z))) continue;
            ticks.Add((xPos.Value * 16 + x, y, zPos.Value * 16 + z, id));
        }
        if (ticks.Count == 0) return 0;

        NbtList list = holder.GetList(key) ?? new NbtList(NbtTagType.Compound);
        if (list.Count == 0) list.ElementType = NbtTagType.Compound;
        if (list.ElementType != NbtTagType.Compound) return 0; // 不认识的写法，别动
        HashSet<long> already = new HashSet<long>();
        foreach (NbtTag t in list.Items)
        {
            if (t is NbtCompound c) already.Add(DecodedChunk.BlockEntityKey(c.GetInt("x"), c.GetInt("y"), c.GetInt("z")));
        }
        int added = 0;
        foreach ((int X, int Y, int Z, string Id) t in ticks)
        {
            if (!already.Add(DecodedChunk.BlockEntityKey(t.X, t.Y, t.Z))) continue;
            NbtCompound c = new NbtCompound();
            if (numericId) c.Set("i", new NbtInt(t.Id.EndsWith("lava", StringComparison.Ordinal) ? 10 : 8));
            else c.Set("i", new NbtString(t.Id));
            c.Set("x", new NbtInt(t.X));
            c.Set("y", new NbtInt(t.Y));
            c.Set("z", new NbtInt(t.Z));
            // 原版流动间隔：水 5 刻、岩浆 30 刻（下界 10）；早一点晚一点都只是开始流动的时机。
            c.Set("t", new NbtInt(t.Id.EndsWith("lava", StringComparison.Ordinal) ? 30 : 5));
            c.Set("p", new NbtInt(0));
            list.Add(c);
            added++;
        }
        holder.Set(key, list);
        return added;
    }

    /// <summary>
    /// 删掉每个 section 的 SkyLight / BlockLight，并保留 isLightOn=0。
    /// 返回删掉的键数（两个 section 各带两种光就是 4）。
    /// </summary>
    public static int ClearLight(NbtCompound root)
    {
        if (root == null) throw new ArgumentNullException(nameof(root));
        int removed = 0;
        NbtList? sections = root.GetList("sections");
        if (sections != null)
        {
            foreach (NbtTag tag in sections.Items)
            {
                if (tag is not NbtCompound section) continue;
                List<string>? drop = null;
                foreach (string key in section.Keys)
                {
                    if (string.Equals(key, "SkyLight", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "BlockLight", StringComparison.OrdinalIgnoreCase))
                    {
                        (drop ??= new List<string>()).Add(key);
                    }
                }
                if (drop == null) continue;
                foreach (string key in drop)
                {
                    section.Remove(key);
                    removed++;
                }
            }
        }
        // 26.3 里 isLightOn 是 Byte。置 0 让服务端加载时整体重算光照。
        root.Set("isLightOn", new NbtByte(0));
        return removed;
    }

    /// <summary>
    /// 按 <see cref="DecodedChunk.Sections"/> 里的方块重算 Heightmaps。
    /// 保留旧 compound 里不认识的键（自定义维度/模组高度图），只覆盖游戏会读的四种。
    /// </summary>
    public static void RecomputeHeightmaps(DecodedChunk chunk)
    {
        if (chunk == null) throw new ArgumentNullException(nameof(chunk));
        int minY = MinY(chunk);
        int bits = PackingBits(chunk);

        // 用 int.MinValue 当「这一列还没有方块」的哨兵：minY 可能为 0，不能用 0 当空。
        int[] motion = NewColumns();
        int[] motionNoLeaves = NewColumns();
        int[] surface = NewColumns();
        int[] oceanFloor = NewColumns();
        ComputeColumns(chunk, surface, motion, motionNoLeaves, oceanFloor);

        NbtCompound? heightmaps = chunk.Root.GetCompound(HeightmapsKey)
                                  ?? chunk.Root.GetCompound(LegacyHeightmapsKey);
        heightmaps ??= new NbtCompound();
        heightmaps.Set("MOTION_BLOCKING", new NbtLongArray(Pack(ToValues(motion, minY), bits)));
        heightmaps.Set("MOTION_BLOCKING_NO_LEAVES", new NbtLongArray(Pack(ToValues(motionNoLeaves, minY), bits)));
        heightmaps.Set("WORLD_SURFACE", new NbtLongArray(Pack(ToValues(surface, minY), bits)));
        heightmaps.Set("OCEAN_FLOOR", new NbtLongArray(Pack(ToValues(oceanFloor, minY), bits)));

        chunk.Root.Remove(LegacyHeightmapsKey);
        chunk.Root.Set(HeightmapsKey, heightmaps);
    }

    /// <summary>
    /// 高度图的位宽。优先用旧 Heightmaps 的数组长度反推——那是游戏按维度高度写的，
    /// 最可信；没有旧数组时按 section 覆盖的高度算，只有部分 section 的区块按主世界 384 兜底。
    /// </summary>
    private static int PackingBits(DecodedChunk chunk)
    {
        long[]? existing = FirstHeightmapArray(chunk.Root);
        if (existing != null)
        {
            int bits = BitsFromLength(existing.Length);
            if (bits > 0) return bits;
        }
        int height = WorldHeight(chunk);
        return 32 - BitOperations.LeadingZeroCount((uint)height);
    }

    private static long[]? FirstHeightmapArray(NbtCompound root)
    {
        NbtCompound? heightmaps = root.GetCompound(HeightmapsKey) ?? root.GetCompound(LegacyHeightmapsKey);
        if (heightmaps == null) return null;
        foreach (KeyValuePair<string, NbtTag> kv in heightmaps)
        {
            if (kv.Value is NbtLongArray array && array.Value.Length > 0) return array.Value;
        }
        return null;
    }

    /// <summary>256 列、每 long 装 floor(64/bits) 列时，数据数组应有的长度 → 位宽；有歧义返回 0。</summary>
    private static int BitsFromLength(int length)
    {
        int found = 0;
        for (int bits = 5; bits <= 16; bits++)
        {
            int perLong = 64 / bits;
            if ((Columns + perLong - 1) / perLong != length) continue;
            if (found != 0) return 0;
            found = bits;
        }
        return found;
    }

    private static int MinY(DecodedChunk chunk)
    {
        if (chunk.Root.Get("yPos") is NbtInt yPos) return yPos.Value * 16;
        int min = int.MaxValue;
        foreach (SectionData section in chunk.Sections.Values) min = Math.Min(min, section.Y);
        return min == int.MaxValue ? -64 : min * 16;
    }

    private static int WorldHeight(DecodedChunk chunk)
    {
        int min = int.MaxValue, max = int.MinValue;
        foreach (SectionData section in chunk.Sections.Values)
        {
            if (section.Y < min) min = section.Y;
            if (section.Y > max) max = section.Y;
        }
        if (min == int.MaxValue) return 384;
        int height = (max - min + 1) * 16;
        // 只覆盖了一部分高度的区块（工具裁剪/模组）按主世界 384 算，避免位宽偏小。
        return height >= 256 ? height : 384;
    }

    private static int[] NewColumns()
    {
        int[] values = new int[Columns];
        for (int i = 0; i < values.Length; i++) values[i] = int.MinValue;
        return values;
    }

    private static int[] ToValues(int[] tops, int minY)
    {
        int[] values = new int[tops.Length];
        for (int i = 0; i < tops.Length; i++)
        {
            values[i] = tops[i] == int.MinValue ? 0 : tops[i] - minY + 1;
        }
        return values;
    }

    /// <summary>把 256 个高度值按 bits 位一列打进 long[]（不跨 long，低字节在前）。</summary>
    internal static long[] Pack(int[] values, int bits)
    {
        if (values == null) throw new ArgumentNullException(nameof(values));
        if (bits < 1 || bits > 32) throw new ArgumentOutOfRangeException(nameof(bits));
        if (values.Length != Columns) throw new ArgumentException("高度图必须有 256 列", nameof(values));

        int perLong = 64 / bits;
        long[] data = new long[(Columns + perLong - 1) / perLong];
        ulong mask = (1UL << bits) - 1;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] < 0 || (ulong)values[i] > mask)
            {
                throw new InvalidDataException($"高度图第 {i} 列的值 {values[i]} 超出 {bits} 位");
            }
            data[i / perLong] |= (long)(((ulong)values[i] & mask) << ((i % perLong) * bits));
        }
        return data;
    }
}
