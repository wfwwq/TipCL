// 时光机纯逻辑层测试：聚类 / 伙伴修复 / 命名 / 三方比对。
// 全部用内存 IBlockReader 假实现，不碰真实存档。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

internal static class TmTestSetup
{
    // 分类断言不读跑测试这台机器上的用户覆盖表，避免结果随环境漂移。
    [ModuleInitializer]
    internal static void Init() => BlockCategories.RulesPath = string.Empty;
}

internal static class TmTestData
{
    public static BlockChange Place(BlockStateTable table, int x, int y, int z, string block)
        => New(table, x, y, z, "minecraft:air", block, null, null);

    public static BlockChange Remove(BlockStateTable table, int x, int y, int z, string block)
        => New(table, x, y, z, block, "minecraft:air", null, null);

    public static BlockChange New(BlockStateTable table, int x, int y, int z, string before, string after,
        byte[]? beBefore = null, byte[]? beAfter = null)
        => new BlockChange
        {
            Dimension = Dimensions.Overworld,
            X = x,
            Y = y,
            Z = z,
            Before = table.Intern(before),
            After = table.Intern(after),
            BeBefore = beBefore,
            BeAfter = beAfter,
        };

    public static void PlaceBox(List<BlockChange> list, BlockStateTable table, string block,
        int x0, int y0, int z0, int sx, int sy, int sz)
    {
        for (int x = 0; x < sx; x++)
            for (int y = 0; y < sy; y++)
                for (int z = 0; z < sz; z++)
                    list.Add(Place(table, x0 + x, y0 + y, z0 + z, block));
    }

    public static WorldOperation Op(params BlockChange[] changes)
    {
        WorldOperation op = new WorldOperation();
        foreach (BlockChange c in changes) op.Changes.Add(c);
        return op;
    }

}

public class ClusterTests
{
    [Fact]
    public void Cluster_SplitsAdjacentPlanksAndFarmlandByCategory()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        TmTestData.PlaceBox(changes, table, "minecraft:oak_planks", 0, 64, 0, 5, 4, 5);   // 100 块建筑
        TmTestData.PlaceBox(changes, table, "minecraft:farmland", 0, 64, 6, 5, 4, 5);      // 100 块农业，间隔 2 格仍连通

        List<WorldOperation> ops = ChangeClusterer.Cluster(changes, table, new RollbackOptions());

        Assert.Equal(2, ops.Count);
        WorldOperation building = ops.Single(o => o.Category == BlockCategory.Building);
        WorldOperation farming = ops.Single(o => o.Category == BlockCategory.Farming);
        Assert.Equal(100, building.BlockCount);
        Assert.Equal(100, farming.BlockCount);
        Assert.Equal(100, building.Placed);
        Assert.Equal(100, farming.Placed);
        Assert.Equal("op-1", ops[0].Id);
        Assert.Equal("op-2", ops[1].Id);
    }

    [Fact]
    public void Cluster_HouseNextToFarm_KeepsBuildingAndFarmingSeparate()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        TmTestData.PlaceBox(changes, table, "minecraft:oak_planks", 0, 64, 0, 6, 3, 6);   // 108 块房子
        TmTestData.PlaceBox(changes, table, "minecraft:wheat", 0, 64, 7, 6, 1, 6);         // 36 块田，占比 25%

        List<WorldOperation> ops = ChangeClusterer.Cluster(changes, table, new RollbackOptions());

        Assert.Equal(2, ops.Count);
        WorldOperation house = ops.Single(o => o.Category == BlockCategory.Building);
        WorldOperation farm = ops.Single(o => o.Category == BlockCategory.Farming);
        Assert.Equal(108, house.BlockCount);
        Assert.Equal(36, farm.BlockCount);
        Assert.Equal("minecraft:oak_planks", house.TopBlocks[0].Key);
        Assert.Equal("minecraft:wheat", farm.TopBlocks[0].Key);
    }

    [Fact]
    public void Cluster_MergesSmallFragmentIntoNearbyBigOperation()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        TmTestData.PlaceBox(changes, table, "minecraft:oak_planks", 0, 64, 0, 10, 1, 10); // 100 块
        changes.Add(TmTestData.Place(table, 15, 64, 5, "minecraft:stone"));                // 3 块碎片，距大操作 6 格
        changes.Add(TmTestData.Place(table, 15, 64, 6, "minecraft:stone"));
        changes.Add(TmTestData.Place(table, 15, 64, 7, "minecraft:stone"));

        List<WorldOperation> ops = ChangeClusterer.Cluster(changes, table, new RollbackOptions());

        WorldOperation op = Assert.Single(ops);
        Assert.Equal(103, op.BlockCount);
        Assert.Equal(BlockCategory.Building, op.Category);
        Assert.Equal(103, op.Placed);
    }

    [Fact]
    public void Cluster_MergesIntoNearestOperation()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        TmTestData.PlaceBox(changes, table, "minecraft:oak_planks", 0, 64, 0, 10, 1, 10);  // A：100 块
        TmTestData.PlaceBox(changes, table, "minecraft:stone", 30, 64, 0, 10, 1, 10);     // B：100 块
        changes.Add(TmTestData.Place(table, 15, 64, 5, "minecraft:dirt"));                // 距 A 6 格、距 B 15 格
        changes.Add(TmTestData.Place(table, 15, 64, 6, "minecraft:dirt"));
        changes.Add(TmTestData.Place(table, 15, 64, 7, "minecraft:dirt"));

        List<WorldOperation> ops = ChangeClusterer.Cluster(changes, table, new RollbackOptions());

        Assert.Equal(2, ops.Count);
        Assert.Equal(103, ops.Single(o => o.Category == BlockCategory.Building).BlockCount);
        Assert.Equal(100, ops.Single(o => o.Category == BlockCategory.Terrain).BlockCount);
    }

    [Fact]
    public void Cluster_SubBlockBelowSplitRatio_IsNotCarvedOut()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        TmTestData.PlaceBox(changes, table, "minecraft:oak_planks", 0, 64, 0, 10, 3, 6);   // 180 块，60%
        TmTestData.PlaceBox(changes, table, "minecraft:farmland", 0, 64, 7, 10, 1, 6);      // 60 块，20%
        TmTestData.PlaceBox(changes, table, "minecraft:stone", 0, 64, 14, 10, 1, 6);        // 60 块，20%

        RollbackOptions options = new RollbackOptions { SplitMinRatio = 0.25 };
        List<WorldOperation> ops = ChangeClusterer.Cluster(changes, table, options);

        Assert.Equal(2, ops.Count);
        WorldOperation building = Assert.Single(ops, o => o.BlockCount == 180);
        Assert.Equal(BlockCategory.Building, building.Category);
        WorldOperation rest = Assert.Single(ops, o => o.BlockCount == 120);
        Assert.Equal(60, rest.CategoryCounts[BlockCategory.Farming]);
        Assert.Equal(60, rest.CategoryCounts[BlockCategory.Terrain]);
        Assert.Equal(BlockCategory.Farming, rest.Category); // 平票：Farming 优先于 Terrain
    }

    [Fact]
    public void Cluster_FarFragment_GoesToScatterBucket()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        TmTestData.PlaceBox(changes, table, "minecraft:oak_planks", 0, 64, 0, 10, 1, 10);
        changes.Add(TmTestData.Place(table, 16, 64, 5, "minecraft:stone")); // 距大操作 7 格，超出 MergeRadius
        changes.Add(TmTestData.Place(table, 16, 64, 6, "minecraft:stone"));

        List<WorldOperation> ops = ChangeClusterer.Cluster(changes, table, new RollbackOptions());

        Assert.Equal(2, ops.Count);
        WorldOperation scatter = Assert.Single(ops, o => o.Name == "零散改动");
        Assert.Equal(2, scatter.BlockCount);
        Assert.Equal(100, ops.Single(o => o.Name != "零散改动").BlockCount);
    }

    [Fact]
    public void Cluster_KeepsDoorHalvesTogetherEndToEnd()
    {
        BlockStateTable table = new BlockStateTable();
        int lower = table.Intern("minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]");
        int upper = table.Intern("minecraft:oak_door[facing=east,half=upper,hinge=left,open=false,powered=false]");
        List<BlockChange> changes = new List<BlockChange>
        {
            new BlockChange { X = 0, Y = 64, Z = 0, Before = table.Air, After = lower },
            new BlockChange { X = 0, Y = 65, Z = 0, Before = table.Air, After = upper },
        };

        List<WorldOperation> ops = ChangeClusterer.Cluster(changes, table, new RollbackOptions());

        WorldOperation op = Assert.Single(ops);
        Assert.Equal(2, op.BlockCount);
    }
}

public class PartnerRepairTests
{
    [Fact]
    public void PartnerRepair_KeepsDoorHalvesTogether()
    {
        BlockStateTable table = new BlockStateTable();
        BlockChange lower = TmTestData.New(table, 4, 64, 4, "minecraft:air",
            "minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]");
        BlockChange upper = TmTestData.New(table, 4, 65, 4, "minecraft:air",
            "minecraft:oak_door[facing=east,half=upper,hinge=left,open=false,powered=false]");
        List<WorldOperation> ops = new List<WorldOperation>
        {
            TmTestData.Op(lower),
            TmTestData.Op(upper),
        };

        ChangeClusterer.RepairPartnerOperations(ops, table, null);

        WorldOperation op = Assert.Single(ops);
        Assert.Equal(2, op.BlockCount);
    }

    [Fact]
    public void PartnerRepair_KeepsBedHeadAndFootTogether()
    {
        BlockStateTable table = new BlockStateTable();
        BlockChange foot = TmTestData.New(table, 4, 64, 4, "minecraft:air",
            "minecraft:red_bed[facing=east,occupied=false,part=foot]");
        BlockChange head = TmTestData.New(table, 5, 64, 4, "minecraft:air",
            "minecraft:red_bed[facing=east,occupied=false,part=head]");
        List<WorldOperation> ops = new List<WorldOperation>
        {
            TmTestData.Op(foot),
            TmTestData.Op(head),
        };

        ChangeClusterer.RepairPartnerOperations(ops, table, null);

        WorldOperation op = Assert.Single(ops);
        Assert.Equal(2, op.BlockCount);
    }

    [Fact]
    public void PartnerRepair_KeepsDoubleChestHalvesTogether()
    {
        BlockStateTable table = new BlockStateTable();
        BlockChange left = TmTestData.New(table, 4, 64, 4, "minecraft:air",
            "minecraft:chest[facing=north,type=left,waterlogged=false]");
        BlockChange right = TmTestData.New(table, 5, 64, 4, "minecraft:air",
            "minecraft:chest[facing=north,type=right,waterlogged=false]");
        List<WorldOperation> ops = new List<WorldOperation>
        {
            TmTestData.Op(left),
            TmTestData.Op(right),
        };

        ChangeClusterer.RepairPartnerOperations(ops, table, null);

        WorldOperation op = Assert.Single(ops);
        Assert.Equal(2, op.BlockCount);
    }

    [Fact]
    public void PartnerRepair_FromScatterBucketMovesOnlyPairedChange()
    {
        BlockStateTable table = new BlockStateTable();
        BlockChange lower = TmTestData.New(table, 4, 64, 4, "minecraft:air",
            "minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]");
        BlockChange upper = TmTestData.New(table, 4, 65, 4, "minecraft:air",
            "minecraft:oak_door[facing=east,half=upper,hinge=left,open=false,powered=false]");
        BlockChange stray = TmTestData.Place(table, 30, 70, 30, "minecraft:stone");

        WorldOperation target = TmTestData.Op(upper);
        WorldOperation scatter = TmTestData.Op(lower, stray);
        scatter.Name = "零散改动";
        List<WorldOperation> ops = new List<WorldOperation> { target, scatter };
        HashSet<WorldOperation> scatterSet = new HashSet<WorldOperation> { scatter };

        ChangeClusterer.RepairPartnerOperations(ops, table, scatterSet);

        Assert.Equal(2, ops.Count);
        WorldOperation merged = ops.Single(o => o.Name != "零散改动");
        WorldOperation bucket = ops.Single(o => o.Name == "零散改动");
        Assert.Equal(2, merged.BlockCount);   // 上半 + 被搬回的下半
        Assert.Equal(1, bucket.BlockCount);   // 只搬门，不拖走零散改动
        Assert.Single(bucket.Changes, c => c == stray);
    }

    [Fact]
    public void PartnerRepair_MergesPistonAndHead()
    {
        BlockStateTable table = new BlockStateTable();
        BlockChange baseBlock = TmTestData.New(table, 4, 64, 4, "minecraft:air",
            "minecraft:piston[facing=north,extended=true]");
        BlockChange head = TmTestData.New(table, 4, 64, 3, "minecraft:air",
            "minecraft:piston_head[facing=north,short=false,type=normal]");
        List<WorldOperation> ops = new List<WorldOperation>
        {
            TmTestData.Op(baseBlock),
            TmTestData.Op(head),
        };

        ChangeClusterer.RepairPartnerOperations(ops, table, null);

        WorldOperation op = Assert.Single(ops);
        Assert.Equal(2, op.BlockCount);
    }

    [Fact]
    public void PartnerRepair_MergesWholeNetherPortal()
    {
        BlockStateTable table = new BlockStateTable();
        BlockChange a = TmTestData.New(table, 0, 64, 0, "minecraft:air", "minecraft:nether_portal[axis=x]");
        BlockChange b = TmTestData.New(table, 1, 64, 0, "minecraft:air", "minecraft:nether_portal[axis=x]");
        BlockChange c = TmTestData.New(table, 2, 65, 0, "minecraft:air", "minecraft:nether_portal[axis=x]");
        List<WorldOperation> ops = new List<WorldOperation>
        {
            TmTestData.Op(a),
            TmTestData.Op(b),
            TmTestData.Op(c),
        };

        ChangeClusterer.RepairPartnerOperations(ops, table, null);

        WorldOperation op = Assert.Single(ops);
        Assert.Equal(3, op.BlockCount);
    }
}

[Collection(GlobalStateCollection.Name)]
public class CategoryTests
{
    [Fact]
    public void Classify_CoversCoreCategories()
    {
        BlockStateTable table = new BlockStateTable();
        Assert.Equal(BlockCategory.Building, BlockCategories.Classify(table, table.Intern("minecraft:oak_planks")));
        Assert.Equal(BlockCategory.Building, BlockCategories.Classify(table, table.Intern("minecraft:stone_bricks")));
        Assert.Equal(BlockCategory.Building, BlockCategories.Classify(table, table.Intern("minecraft:blackstone")));
        Assert.Equal(BlockCategory.Farming, BlockCategories.Classify(table, table.Intern("minecraft:farmland")));
        Assert.Equal(BlockCategory.Farming, BlockCategories.Classify(table, table.Intern("minecraft:wheat")));
        Assert.Equal(BlockCategory.Redstone, BlockCategories.Classify(table, table.Intern("minecraft:redstone_wire")));
        Assert.Equal(BlockCategory.Redstone, BlockCategories.Classify(table, table.Intern("minecraft:piston_head[facing=north]")));
        Assert.Equal(BlockCategory.Terrain, BlockCategories.Classify(table, table.Intern("minecraft:dirt")));
        Assert.Equal(BlockCategory.Terrain, BlockCategories.Classify(table, table.Intern("minecraft:deepslate_iron_ore")));
        Assert.Equal(BlockCategory.Decor, BlockCategories.Classify(table, table.Intern("minecraft:lantern")));
        Assert.Equal(BlockCategory.Other, BlockCategories.Classify(table, table.Intern("mymod:magic_block")));
    }

    [Fact]
    public void Classify_JsonOverrideWinsOverBuiltin()
    {
        BlockStateTable table = new BlockStateTable();
        Assert.Equal(BlockCategory.Terrain, BlockCategories.Classify(table, table.Intern("minecraft:dirt")));

        string path = Path.Combine(Path.GetTempPath(), "tipcl_block_categories_" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{ \"建筑\": [\"minecraft:dirt\"] }");
        string old = BlockCategories.RulesPath;
        try
        {
            BlockCategories.RulesPath = path;
            Assert.Equal(BlockCategory.Building, BlockCategories.Classify(table, table.Intern("minecraft:dirt")));
            // 文件里没写的类别继续走内置表。
            Assert.Equal(BlockCategory.Farming, BlockCategories.Classify(table, table.Intern("minecraft:farmland")));
        }
        finally
        {
            BlockCategories.RulesPath = old;
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WildcardMatch_HandlesPrefixSuffixAndMiddle()
    {
        Assert.True(BlockCategories.WildcardMatch("minecraft:oak_planks", "*_planks"));
        Assert.True(BlockCategories.WildcardMatch("minecraft:deepslate_iron_ore", "*_ore"));
        Assert.True(BlockCategories.WildcardMatch("minecraft:white_stained_glass", "minecraft:*_glass"));
        Assert.False(BlockCategories.WildcardMatch("minecraft:glass", "*_glass"));
    }
}

public class NamerTests
{
    [Fact]
    public void Name_BuildingPlaced()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        for (int i = 0; i < 412; i++)
            changes.Add(TmTestData.Place(table, i % 40, 64, i / 40, "minecraft:oak_planks"));

        Assert.Equal("建造 · 橡木木板为主 · 412 块", OperationNamer.Name(TmTestData.Op(changes.ToArray()), table));
    }

    [Fact]
    public void Name_Farming()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        for (int i = 0; i < 96; i++)
            changes.Add(TmTestData.Place(table, i % 16, 64, i / 16, "minecraft:wheat"));

        Assert.Equal("农田 · 小麦 · 96 块", OperationNamer.Name(TmTestData.Op(changes.ToArray()), table));
    }

    [Fact]
    public void Name_TerrainRemoved_UsesThousandsSeparator()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        for (int i = 0; i < 1203; i++)
            changes.Add(TmTestData.Remove(table, i % 40, 64, i / 40, "minecraft:dirt"));

        Assert.Equal("挖掘 · 1,203 块", OperationNamer.Name(TmTestData.Op(changes.ToArray()), table));
    }

    [Fact]
    public void Name_BuildingPureRemoval_IsDemolition()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        for (int i = 0; i < 50; i++)
            changes.Add(TmTestData.Remove(table, i, 64, 0, "minecraft:oak_planks"));

        Assert.Equal("拆除 · 50 块", OperationNamer.Name(TmTestData.Op(changes.ToArray()), table));
    }

    [Fact]
    public void Name_RedstoneAndDecorTemplates()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> redstone = new List<BlockChange>();
        for (int i = 0; i < 12; i++) redstone.Add(TmTestData.Place(table, i, 64, 0, "minecraft:redstone_wire"));
        List<BlockChange> decor = new List<BlockChange>();
        for (int i = 0; i < 10; i++) decor.Add(TmTestData.Place(table, i, 64, 0, "minecraft:lantern"));

        Assert.Equal("红石 · 红石线 · 12 块", OperationNamer.Name(TmTestData.Op(redstone.ToArray()), table));
        Assert.Equal("布置 · 灯笼 · 10 块", OperationNamer.Name(TmTestData.Op(decor.ToArray()), table));
    }

    [Fact]
    public void Name_UnknownBlock_FallsBackToRegistryName()
    {
        BlockStateTable table = new BlockStateTable();
        List<BlockChange> changes = new List<BlockChange>();
        for (int i = 0; i < 7; i++) changes.Add(TmTestData.Place(table, i, 64, 0, "minecraft:strange_block"));
        for (int i = 0; i < 3; i++) changes.Add(TmTestData.Place(table, i, 65, 0, "mymod:magic_stone"));

        Assert.Equal("改动 · strange_block · 10 块", OperationNamer.Name(TmTestData.Op(changes.ToArray()), table));
    }

    [Fact]
    public void Name_PresetNameIsKept()
    {
        BlockStateTable table = new BlockStateTable();
        WorldOperation op = TmTestData.Op(TmTestData.Place(table, 0, 64, 0, "minecraft:stone"));
        op.Name = "零散改动";

        Assert.Equal("零散改动", OperationNamer.Name(op, table));
    }
}

public class RollbackPlannerTests
{
    private static BlockChange Change(BlockStateTable table, int x, int z, int before, int after,
        byte[]? beBefore = null, byte[]? beAfter = null)
        => new BlockChange
        {
            Dimension = Dimensions.Overworld,
            X = x,
            Y = 64,
            Z = z,
            Before = before,
            After = after,
            BeBefore = beBefore,
            BeAfter = beAfter,
        };

    [Fact]
    public void Plan_HeadEqualsAfter_WritesBefore()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        MemoryHead head = new MemoryHead(table.Air);
        head.SetBlock(Dimensions.Overworld, 1, 64, 1, planks);

        RollbackPlan plan = RollbackPlanner.Plan(new[] { Change(table, 1, 1, stone, planks) }, head);

        PlannedWrite write = Assert.Single(plan.Writes);
        Assert.Equal(stone, write.Change.Before);
        Assert.Equal(planks, write.HeadState);
        Assert.False(write.WriteBe);
        Assert.Empty(plan.Conflicts);
        Assert.Equal(0, plan.AlreadyDone);
        Assert.Equal(1, plan.AffectedChunks);
    }

    [Fact]
    public void Plan_HeadEqualsBefore_IsAlreadyDone()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        MemoryHead head = new MemoryHead(table.Air);
        head.SetBlock(Dimensions.Overworld, 1, 64, 1, stone);

        RollbackPlan plan = RollbackPlanner.Plan(new[] { Change(table, 1, 1, stone, planks) }, head);

        Assert.Empty(plan.Writes);
        Assert.Empty(plan.Conflicts);
        Assert.Equal(1, plan.AlreadyDone);
        Assert.Equal(0, plan.AffectedChunks);
    }

    [Fact]
    public void Plan_ThirdState_IsConflict()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        int dirt = table.Intern("minecraft:dirt");
        MemoryHead head = new MemoryHead(table.Air);
        head.SetBlock(Dimensions.Overworld, 1, 64, 1, dirt);

        RollbackPlan plan = RollbackPlanner.Plan(new[] { Change(table, 1, 1, stone, planks) }, head);

        RollbackConflict conflict = Assert.Single(plan.Conflicts);
        Assert.Equal(dirt, conflict.HeadState);
        Assert.Empty(plan.Writes);
        Assert.Equal("skip", plan.ConflictMode);
    }

    [Fact]
    public void Plan_ForceMode_WritesConflicts()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        int dirt = table.Intern("minecraft:dirt");
        MemoryHead head = new MemoryHead(table.Air);
        head.SetBlock(Dimensions.Overworld, 1, 64, 1, dirt);

        RollbackPlan plan = RollbackPlanner.Plan(new[] { Change(table, 1, 1, stone, planks) }, head, "force");

        PlannedWrite write = Assert.Single(plan.Writes);
        Assert.Equal(dirt, write.HeadState);
        Assert.Empty(plan.Conflicts);
        Assert.Equal("force", plan.ConflictMode);
    }

    [Fact]
    public void Plan_MissingChunk_IsConflictWithMinusOne()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        MemoryHead head = new MemoryHead(table.Air);
        head.MissingChunk(Dimensions.Overworld, 0, 0);

        RollbackPlan plan = RollbackPlanner.Plan(new[] { Change(table, 1, 1, stone, planks) }, head);

        RollbackConflict conflict = Assert.Single(plan.Conflicts);
        Assert.Equal(-1, conflict.HeadState);
        Assert.Null(conflict.HeadBe);
    }

    [Fact]
    public void Plan_BlockEntityChange_SetsWriteBe()
    {
        BlockStateTable table = new BlockStateTable();
        int chest = table.Intern("minecraft:chest[facing=north,type=single,waterlogged=false]");
        byte[] beBefore = new byte[] { 1, 2, 3 };
        byte[] beAfter = new byte[] { 4, 5, 6 };
        MemoryHead head = new MemoryHead(table.Air);
        head.SetBlock(Dimensions.Overworld, 1, 64, 1, chest);
        head.SetBlockEntity(Dimensions.Overworld, 1, 64, 1, beAfter);

        RollbackPlan plan = RollbackPlanner.Plan(new[] { Change(table, 1, 1, chest, chest, beBefore, beAfter) }, head);

        PlannedWrite write = Assert.Single(plan.Writes);
        Assert.True(write.WriteBe);
        Assert.Empty(plan.Conflicts);
    }

    [Fact]
    public void Plan_BlockEntityChangedAgain_IsConflict()
    {
        BlockStateTable table = new BlockStateTable();
        int chest = table.Intern("minecraft:chest[facing=north,type=single,waterlogged=false]");
        MemoryHead head = new MemoryHead(table.Air);
        head.SetBlock(Dimensions.Overworld, 1, 64, 1, chest);
        head.SetBlockEntity(Dimensions.Overworld, 1, 64, 1, new byte[] { 9, 9, 9 });

        RollbackPlan plan = RollbackPlanner.Plan(new[]
        {
            Change(table, 1, 1, chest, chest, new byte[] { 1, 2, 3 }, new byte[] { 4, 5, 6 }),
        }, head);

        Assert.Single(plan.Conflicts);
        Assert.Empty(plan.Writes);
    }

    [Fact]
    public void Plan_StopsAtMaxConflicts()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        int dirt = table.Intern("minecraft:dirt");
        MemoryHead head = new MemoryHead(table.Air);
        List<BlockChange> changes = new List<BlockChange>();
        for (int i = 0; i < 10; i++)
        {
            changes.Add(Change(table, i, 1, stone, planks));
            head.SetBlock(Dimensions.Overworld, i, 64, 1, dirt);
        }

        RollbackPlan plan = RollbackPlanner.Plan(changes, head, "skip", 3);

        Assert.Equal(3, plan.Conflicts.Count);
        Assert.Empty(plan.Writes);
    }

    [Fact]
    public void Plan_AffectedChunksAreDeduplicated()
    {
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        MemoryHead head = new MemoryHead(table.Air);
        head.SetBlock(Dimensions.Overworld, 1, 64, 1, planks);
        head.SetBlock(Dimensions.Overworld, 2, 64, 2, planks);
        head.SetBlock(Dimensions.Overworld, 20, 64, 1, planks);

        RollbackPlan plan = RollbackPlanner.Plan(new[]
        {
            Change(table, 1, 1, stone, planks),
            Change(table, 2, 2, stone, planks),
            Change(table, 20, 1, stone, planks),
        }, head);

        Assert.Equal(3, plan.Writes.Count);
        Assert.Equal(2, plan.AffectedChunks);
    }
}

/// <summary>内存版 Head：没有写过的坐标一律返回空气；可按区块模拟缺失。</summary>
internal sealed class MemoryHead : IBlockReader
{
    private readonly Dictionary<(string Dim, int X, int Y, int Z), int> _blocks = new Dictionary<(string, int, int, int), int>();
    private readonly Dictionary<(string Dim, int X, int Y, int Z), byte[]> _entities = new Dictionary<(string, int, int, int), byte[]>();
    private readonly HashSet<(string Dim, int ChunkX, int ChunkZ)> _missing = new HashSet<(string, int, int)>();
    private readonly int _air;

    public MemoryHead(int air)
    {
        _air = air;
    }

    public void SetBlock(string dim, int x, int y, int z, int id) => _blocks[(dim, x, y, z)] = id;

    public void SetBlockEntity(string dim, int x, int y, int z, byte[]? nbt)
    {
        if (nbt == null) _entities.Remove((dim, x, y, z));
        else _entities[(dim, x, y, z)] = nbt;
    }

    public void MissingChunk(string dim, int chunkX, int chunkZ) => _missing.Add((dim, chunkX, chunkZ));

    public int GetBlock(string dimension, int x, int y, int z)
    {
        if (_missing.Contains((dimension, x >> 4, z >> 4))) throw new RollbackChunkMissingException("chunk missing");
        return _blocks.TryGetValue((dimension, x, y, z), out int id) ? id : _air;
    }

    public byte[]? GetBlockEntity(string dimension, int x, int y, int z)
    {
        if (_missing.Contains((dimension, x >> 4, z >> 4))) throw new RollbackChunkMissingException("chunk missing");
        return _entities.TryGetValue((dimension, x, y, z), out byte[]? nbt) ? nbt : null;
    }
}
