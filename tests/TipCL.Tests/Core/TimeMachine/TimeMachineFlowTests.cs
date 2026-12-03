// 时光机整链用例：拍快照 → 改世界 → diff → 聚类 → 三方比对 → 写回 → 逐格校验。
// 不依赖真实游戏：用 ChunkCodec 自己造一个区块，验证的是启动器侧的全部逻辑。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;
using TipCL.Core;

namespace TipCL.Tests.Core.TimeMachine;

public class TimeMachineFlowTests
{
    private static string NewTempRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tipcl-tm-" + Guid.NewGuid().ToString("N").Substring(0, 10));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static DecodedChunk NewChunk(BlockStateTable table, int cx, int cz)
    {
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(3955));
        root.Set("Status", new NbtString("minecraft:full"));
        root.Set("xPos", new NbtInt(cx));
        root.Set("zPos", new NbtInt(cz));
        root.Set("sections", new NbtList(NbtTagType.Compound));
        root.Set("block_entities", new NbtList(NbtTagType.Compound));
        root.Set("isLightOn", new NbtByte(1));
        return new DecodedChunk { Root = root, Table = table, DataVersion = 3955, Status = "minecraft:full" };
    }

    private static void WriteChunk(string worldDir, BlockStateTable table, int cx, int cz, Action<DecodedChunk> edit)
    {
        string regionDir = Path.Combine(worldDir, "region");
        Directory.CreateDirectory(regionDir);
        int rx = cx >> 5, rz = cz >> 5;
        string path = Path.Combine(regionDir, "r." + rx + "." + rz + ".mca");
        DecodedChunk chunk;
        using (RegionFile region = RegionFile.Open(path))
        {
            int lx = cx & 31, lz = cz & 31;
            if (region.HasChunk(lx, lz))
            {
                byte[] raw = region.ReadChunkRaw(lx, lz)!;
                chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table);
            }
            else
            {
                chunk = NewChunk(table, cx, cz);
            }
            edit(chunk);
            region.SetChunk(lx, lz, NbtIo.Write(ChunkCodec.Encode(chunk, table)), 2);
            region.Save();
        }
    }

    private static int ReadBlock(string worldDir, BlockStateTable table, int x, int y, int z)
    {
        string path = Path.Combine(worldDir, "region", "r." + (x >> 9) + "." + (z >> 9) + ".mca");
        using RegionFile region = RegionFile.Open(path);
        int lx = (x >> 4) & 31, lz = (z >> 4) & 31;
        if (!region.HasChunk(lx, lz)) return -1;
        byte[] raw = region.ReadChunkRaw(lx, lz)!;
        DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table);
        return chunk.GetBlock(x & 15, y, z & 15);
    }

    private static void WriteLevelDat(string worldDir)
    {
        NbtCompound root = new NbtCompound();
        NbtCompound data = new NbtCompound();
        data.Set("DataVersion", new NbtInt(3955));
        data.Set("LevelName", new NbtString(Path.GetFileName(worldDir)));
        data.Set("LastPlayed", new NbtLong((long)Py.Time() * 1000));
        NbtCompound version = new NbtCompound();
        version.Set("Name", new NbtString("26.3"));
        data.Set("Version", version);
        root.Set("Data", data);
        File.WriteAllBytes(Path.Combine(worldDir, "level.dat"), NbtIo.WriteGzip(root));
    }

    [Fact]
    public void 全链路_快照_改方块_出操作_回滚_还原()
    {
        string root = NewTempRoot();
        try
        {
            string gameDir = Path.Combine(root, "instance");
            string worldName = "tmtest";
            string worldDir = Path.Combine(gameDir, "saves", worldName);
            Directory.CreateDirectory(worldDir);
            WriteLevelDat(worldDir);

            BlockStateTable table = new BlockStateTable();
            int stone = table.Intern("minecraft:stone");
            int planks = table.Intern("minecraft:oak_planks");
            int farmland = table.Intern("minecraft:farmland[moisture=0]");
            int wheat = table.Intern("minecraft:wheat[age=0]");
            int dirt = table.Intern("minecraft:dirt");
            int air = table.Intern("minecraft:air");

            // 地基：y=-64..-60 一层石头
            WriteChunk(worldDir, table, 0, 0, chunk =>
            {
                for (int y = -64; y <= -60; y++)
                for (int z = 0; z < 16; z++)
                for (int x = 0; x < 16; x++)
                    chunk.SetBlock(x, y, z, stone);
            });

            Instance inst = new Instance("tm-test") { path = gameDir };
            int worlds = RollbackService.BeginSession(inst, gameDir);
            Assert.Equal(1, worlds);

            // 会话里做两件事：房子（木板 + 门洞）和农田（耕地 + 小麦），相距 8 格不连通
            WriteChunk(worldDir, table, 0, 0, chunk =>
            {
                for (int y = -59; y <= -56; y++)
                for (int z = 2; z <= 7; z++)
                for (int x = 2; x <= 7; x++)
                    chunk.SetBlock(x, y, z, planks);
                for (int z = 10; z <= 14; z++)
                for (int x = 2; x <= 7; x++)
                {
                    chunk.SetBlock(x, -60, z, farmland);
                    chunk.SetBlock(x, -59, z, wheat);
                }
            });
            // 农田的第二块区块也要有（跨区块场景）
            WriteChunk(worldDir, table, 0, 0, chunk => chunk.SetBlock(8, -59, 2, dirt));

            List<SessionRecord> sessions = RollbackService.EndSession(inst, gameDir, s => { });
            Assert.Single(sessions);
            SessionRecord session = sessions[0];
            Assert.True(session.Analyzed);
            Assert.True(session.ChangeCount > 0, "应该检测到方块变化");
            Assert.True(session.Operations.Count >= 1, "应该至少聚出一个操作");

            // 房子和农田要被拆成两个操作，房子是建筑类
            Assert.True(session.Operations.Count >= 2, "房子与农田应该被拆成两个操作");
            WorldOperation? house = session.Operations.FirstOrDefault(o => o.Category == BlockCategory.Building);
            Assert.NotNull(house);
            Assert.True(session.Operations.Any(o => o.Category == BlockCategory.Farming), "农田应该单独成一类");

            // 三方比对：Head 等于 after，全部可写
            RollbackPlan plan = RollbackService.Preview(gameDir, worldName, new[] { house!.Id }, "skip");
            Assert.True(plan.Writes.Count > 0, "应该有待写入");
            Assert.Empty(plan.Conflicts);

            RollbackApplyResult applied = RollbackService.Apply(inst, worldName, plan, null, _ => { });
            Assert.True(applied.Ok, string.Join(";", applied.Errors));
            Assert.True(applied.BlocksWritten > 0);

            // 写回后：房子区域回到空气（房子盖在地面之上），农田保留
            int stateHouse = ReadBlock(worldDir, table, 4, -58, 4);
            Assert.Equal(air, stateHouse);
            int stateFarm = ReadBlock(worldDir, table, 4, -59, 12);
            Assert.Equal(wheat, stateFarm);
            int stateFarmland = ReadBlock(worldDir, table, 4, -60, 12);
            Assert.Equal(farmland, stateFarmland);

            // 回滚本身登记成了可撤销会话
            List<SessionRecord> after = RollbackService.Sessions(gameDir, worldName);
            Assert.Contains(after, s => s.IsRollback);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception) { }
        }
    }

    [Fact]
    public void 三方比对_Head已被改过_算冲突且skip不写()
    {
        string root = NewTempRoot();
        try
        {
            string gameDir = Path.Combine(root, "instance");
            string worldName = "w";
            string worldDir = Path.Combine(gameDir, "saves", worldName);
            Directory.CreateDirectory(worldDir);
            WriteLevelDat(worldDir);
            BlockStateTable table = new BlockStateTable();
            int stone = table.Intern("minecraft:stone");
            int planks = table.Intern("minecraft:oak_planks");
            int glass = table.Intern("minecraft:glass");
            WriteChunk(worldDir, table, 0, 0, c => c.SetBlock(1, -60, 1, stone));

            Instance inst = new Instance("tm-test2") { path = gameDir };
            RollbackService.BeginSession(inst, gameDir);
            WriteChunk(worldDir, table, 0, 0, c => c.SetBlock(1, -60, 1, planks));
            List<SessionRecord> sessions = RollbackService.EndSession(inst, gameDir, null);
            SessionRecord session = sessions[0];
            RollbackPlan plan = RollbackService.Preview(gameDir, worldName, session.Operations.Select(o => o.Id), "skip");
            Assert.Equal(1, plan.Writes.Count + plan.Conflicts.Count);

            // 之后又被改成玻璃 → 冲突
            WriteChunk(worldDir, table, 0, 0, c => c.SetBlock(1, -60, 1, glass));
            RollbackPlan plan2 = RollbackService.Preview(gameDir, worldName, session.Operations.Select(o => o.Id), "skip");
            Assert.Single(plan2.Conflicts);
            Assert.Empty(plan2.Writes);

            RollbackPlan forced = RollbackService.Preview(gameDir, worldName, session.Operations.Select(o => o.Id), "force");
            Assert.Single(forced.Writes);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (Exception) { }
        }
    }
}
