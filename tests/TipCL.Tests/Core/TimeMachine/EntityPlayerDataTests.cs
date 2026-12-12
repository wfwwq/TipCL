// 实体 / 玩家数据回滚：快照文件集、chunk 级实体 diff、文件级玩家数据 diff、plan → apply → undo。
// 全部用临时目录与自造 NBT/区域文件，不依赖真实游戏。
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public sealed class EntityPlayerDataTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tipcl-tm-ep-" + Guid.NewGuid().ToString("N").Substring(0, 10));

    public EntityPlayerDataTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // —────────────────────────────── 夹具 —──────────────────────────────

    private string NewWorld(string name, out string gameDir, out string worldDir, out Instance inst)
    {
        gameDir = Path.Combine(_root, name);
        worldDir = Path.Combine(gameDir, "saves", name);
        Directory.CreateDirectory(worldDir);
        WriteLevelDat(worldDir);
        inst = new Instance("tm-" + name) { path = gameDir };
        return worldDir;
    }

    private static void WriteLevelDat(string worldDir)
    {
        NbtCompound root = new NbtCompound();
        NbtCompound data = new NbtCompound();
        data.Set("DataVersion", new NbtInt(3955));
        data.Set("LevelName", new NbtString(Path.GetFileName(worldDir)));
        data.Set("LastPlayed", new NbtLong(1700000000000));
        NbtCompound version = new NbtCompound();
        version.Set("Name", new NbtString("26.3"));
        data.Set("Version", version);
        root.Set("Data", data);
        File.WriteAllBytes(Path.Combine(worldDir, "level.dat"), NbtIo.WriteGzip(root));
    }

    private static NbtCompound Entity(string id, int uuid, double x, double y, double z)
    {
        NbtCompound e = new NbtCompound();
        e.Set("id", new NbtString("minecraft:" + id));
        // A naturally despawning mob is noise, unlike a persistent player-kept entity.
        if (id == "zombie") e.Set("PersistenceRequired", new NbtByte(1));
        e.Set("UUID", new NbtIntArray(new[] { uuid, 0, 0, 1 }));
        NbtList pos = new NbtList(NbtTagType.Double);
        pos.Add(new NbtDouble(x));
        pos.Add(new NbtDouble(y));
        pos.Add(new NbtDouble(z));
        e.Set("Pos", pos);
        NbtList motion = new NbtList(NbtTagType.Double);
        motion.Add(new NbtDouble(0));
        motion.Add(new NbtDouble(0));
        motion.Add(new NbtDouble(0));
        e.Set("Motion", motion);
        e.Set("Rotation", new NbtList(NbtTagType.Float));
        return e;
    }

    private static NbtCompound EntityChunk(int cx, int cz, params NbtCompound[] entities)
    {
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(3955));
        root.Set("xPos", new NbtInt(cx));
        root.Set("zPos", new NbtInt(cz));
        root.Set("Status", new NbtString("minecraft:full"));
        NbtList list = new NbtList(NbtTagType.Compound);
        foreach (NbtCompound e in entities) list.Items.Add(e);
        root.Set("Entities", list);
        return root;
    }

    /// <summary>dimRel 为空 = 主世界（entities/ 在存档根下）。</summary>
    private static void WriteEntityChunk(string worldDir, string dimRel, int cx, int cz, NbtCompound root)
    {
        string dir = dimRel.Length == 0
            ? Path.Combine(worldDir, "entities")
            : Path.Combine(worldDir, dimRel.Replace('/', Path.DirectorySeparatorChar), "entities");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "r." + (cx >> 5) + "." + (cz >> 5) + ".mca");
        using RegionFile region = RegionFile.Open(path);
        region.SetChunk(cx & 31, cz & 31, NbtIo.Write(root), 2);
        region.Save();
    }

    private static NbtList ReadEntityChunk(string worldDir, string dimRel, int cx, int cz)
    {
        string dir = dimRel.Length == 0
            ? Path.Combine(worldDir, "entities")
            : Path.Combine(worldDir, dimRel.Replace('/', Path.DirectorySeparatorChar), "entities");
        string path = Path.Combine(dir, "r." + (cx >> 5) + "." + (cz >> 5) + ".mca");
        using RegionFile region = RegionFile.Open(path);
        byte[]? raw = region.ReadChunkRaw(cx & 31, cz & 31);
        Assert.NotNull(raw);
        return ((NbtCompound)NbtIo.Read(raw!)).GetList("Entities")!;
    }

    private static string EntityIds(NbtList list)
        => string.Join(",", list.Items.OfType<NbtCompound>().Select(e => e.GetString("id")).OrderBy(x => x, StringComparer.Ordinal));

    private static void WriteChunk(string worldDir, BlockStateTable table, int cx, int cz, int x, int y, int z, int state)
    {
        string regionDir = Path.Combine(worldDir, "region");
        Directory.CreateDirectory(regionDir);
        string path = Path.Combine(regionDir, "r." + (cx >> 5) + "." + (cz >> 5) + ".mca");
        using RegionFile region = RegionFile.Open(path);
        NbtCompound root = new NbtCompound();
        root.Set("DataVersion", new NbtInt(3955));
        root.Set("Status", new NbtString("minecraft:full"));
        root.Set("xPos", new NbtInt(cx));
        root.Set("zPos", new NbtInt(cz));
        root.Set("sections", new NbtList(NbtTagType.Compound));
        root.Set("block_entities", new NbtList(NbtTagType.Compound));
        root.Set("isLightOn", new NbtByte(1));
        DecodedChunk chunk = new DecodedChunk { Root = root, Table = table, DataVersion = 3955, Status = "minecraft:full" };
        chunk.SetBlock(x & 15, y, z & 15, state);
        region.SetChunk(cx & 31, cz & 31, NbtIo.Write(ChunkCodec.Encode(chunk, table)), 2);
        region.Save();
    }

    private static int ReadBlock(string worldDir, BlockStateTable table, int x, int y, int z)
    {
        string path = Path.Combine(worldDir, "region", "r." + (x >> 9) + "." + (z >> 9) + ".mca");
        using RegionFile region = RegionFile.Open(path);
        byte[]? raw = region.ReadChunkRaw((x >> 4) & 31, (z >> 4) & 31);
        if (raw == null) return -1;
        return ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table).GetBlock(x & 15, y, z & 15);
    }

    private static void WritePlayerFile(string worldDir, string rel, string text)
    {
        string path = Path.Combine(worldDir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string ReadPlayerFile(string worldDir, string rel)
    {
        string path = Path.Combine(worldDir, rel.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    // —────────────────────────────── 用例 —──────────────────────────────

    [Fact]
    public void 快照文件集_包含实体与玩家数据_旧快照按空集处理()
    {
        string worldDir = NewWorld("files", out string gameDir, out _, out Instance inst);
        Directory.CreateDirectory(Path.Combine(worldDir, "region"));
        File.WriteAllBytes(Path.Combine(worldDir, "region", "r.0.0.mca"), Array.Empty<byte>());
        WriteEntityChunk(worldDir, "", 0, 0, EntityChunk(0, 0, Entity("zombie", 1, 1, 2, 3)));
        WriteEntityChunk(worldDir, "DIM-1", 0, 0, EntityChunk(0, 0, Entity("pig", 2, 4, 5, 6)));
        WriteEntityChunk(worldDir, "dimensions/minecraft/the_end", 0, 0, EntityChunk(0, 0, Entity("enderman", 3, 7, 8, 9)));
        WritePlayerFile(worldDir, "playerdata/aaaaaaaa-0000-0000-0000-000000000001.dat", "player");
        WritePlayerFile(worldDir, "advancements/aaaaaaaa-0000-0000-0000-000000000001.json", "{}");
        WritePlayerFile(worldDir, "stats/aaaaaaaa-0000-0000-0000-000000000001.json", "{}");
        WritePlayerFile(worldDir, "tipcl/world-id", "not-in-snapshot");

        List<string> files = SnapshotStore.EnumerateWorldFiles(worldDir);
        Assert.Contains("level.dat", files);
        Assert.Contains("entities/r.0.0.mca", files);
        Assert.Contains("DIM-1/entities/r.0.0.mca", files);
        Assert.Contains("dimensions/minecraft/the_end/entities/r.0.0.mca", files);
        Assert.Contains("playerdata/aaaaaaaa-0000-0000-0000-000000000001.dat", files);
        Assert.Contains("advancements/aaaaaaaa-0000-0000-0000-000000000001.json", files);
        Assert.Contains("stats/aaaaaaaa-0000-0000-0000-000000000001.json", files);
        Assert.DoesNotContain(files, f => f.StartsWith("tipcl/", StringComparison.Ordinal));

        SnapshotStore store = RollbackService.StoreFor(gameDir, "files");
        SnapshotManifest snap = store.TakeSnapshot(worldDir, "base-files", null);
        Assert.Equal(SnapshotStore.CurrentFormat, snap.FormatVersion);
        Assert.Contains("playerdata/aaaaaaaa-0000-0000-0000-000000000001.dat", snap.Files.Keys);
        Assert.Contains("entities/r.0.0.mca", snap.Files.Keys);

        // 旧清单（没有 format 键、没有实体/玩家数据）→ 版本 0，两类 diff 都跳过，不炸。
        SnapshotManifest legacy = SnapshotManifest.FromJson(PyDict.Of(
            "id", "old", "world", "files", "world_path", worldDir,
            "files", PyDict.Of("level.dat", PyDict.Of("sha", "00", "size", 1L, "mtime", 1L))));
        Assert.Equal(0, legacy.FormatVersion);
        EntityDiffResult entityDiff = EntityDiff.Diff(legacy, store, worldDir);
        PlayerDataDiffResult playerDiff = PlayerDataDiff.Diff(legacy, store, worldDir);
        Assert.True(entityDiff.SkippedLegacy);
        Assert.True(playerDiff.SkippedLegacy);
        Assert.Empty(entityDiff.Changes);
        Assert.Empty(playerDiff.Changes);
        Assert.Equal(0, WorldDiff.Diff(legacy, store, worldDir, new BlockStateTable()).Changes.Count);
    }

    [Fact]
    public void 实体_diff_plan_apply_undo_全链路()
    {
        string worldDir = NewWorld("entity", out string gameDir, out _, out Instance inst);
        BlockStateTable table = new BlockStateTable();
        WriteEntityChunk(worldDir, "", 0, 0, EntityChunk(0, 0, Entity("zombie", 11, 1.5, 64, 1.5)));

        Assert.Equal(1, RollbackService.BeginSession(inst, gameDir));
        WriteEntityChunk(worldDir, "", 0, 0, EntityChunk(0, 0, Entity("cow", 12, 1.5, 64, 1.5)));

        List<SessionRecord> sessions = RollbackService.EndSession(inst, gameDir, null);
        Assert.Single(sessions);
        SessionRecord session = sessions[0];
        WorldOperation entityOp = Assert.Single(session.Operations.Where(o => o.Category == BlockCategory.Entity));
        Assert.Equal(2, entityOp.EntityCount);
        Assert.StartsWith("实体 · ", entityOp.Name);
        Assert.Contains("只", entityOp.Name);
        Assert.True(entityOp.DefaultSelected);

        RollbackPlan plan = RollbackService.Preview(gameDir, "entity", new[] { entityOp.Id }, "skip");
        Assert.Single(plan.EntityWrites);
        Assert.Empty(plan.Writes);
        Assert.True(plan.HasWork);
        Assert.Equal(1, plan.AffectedChunks);

        RollbackApplyResult applied = RollbackService.Apply(inst, "entity", plan, null, null);
        Assert.True(applied.Ok, string.Join(";", applied.Errors));
        Assert.Equal(1, applied.EntityChunksWritten);
        Assert.Equal(1, applied.EntityRegionsTouched);
        Assert.Contains("minecraft:zombie", EntityIds(ReadEntityChunk(worldDir, "", 0, 0)));
        Assert.DoesNotContain("minecraft:cow", EntityIds(ReadEntityChunk(worldDir, "", 0, 0)));

        SessionRecord undoSession = Assert.Single(RollbackService.Sessions(gameDir, "entity").Where(s => s.IsRollback));
        SessionRecord undoFull = RollbackService.Session(gameDir, "entity", undoSession.Id)!;
        WorldOperation undoOp = Assert.Single(undoFull.Operations.Where(o => o.Category == BlockCategory.Entity));
        RollbackPlan undoPlan = RollbackService.Preview(gameDir, "entity", new[] { undoOp.Id }, "skip", undoSession.Id);
        Assert.Single(undoPlan.EntityWrites);
        RollbackApplyResult undone = RollbackService.Apply(inst, "entity", undoPlan, null, null);
        Assert.True(undone.Ok, string.Join(";", undone.Errors));
        Assert.Contains("minecraft:cow", EntityIds(ReadEntityChunk(worldDir, "", 0, 0)));
        Assert.DoesNotContain("minecraft:zombie", EntityIds(ReadEntityChunk(worldDir, "", 0, 0)));
    }

    [Fact]
    public void 实体噪声_只动位置不产操作_并有上限合并()
    {
        string worldDir = NewWorld("noise", out string gameDir, out _, out Instance inst);
        WriteEntityChunk(worldDir, "", 0, 0, EntityChunk(0, 0, Entity("zombie", 21, 1.5, 64, 1.5)));
        RollbackService.BeginSession(inst, gameDir);

        // 同一只僵尸只挪了位置：位置是易变字段，应判为噪声。
        WriteEntityChunk(worldDir, "", 0, 0, EntityChunk(0, 0, Entity("zombie", 21, 2.5, 64, 1.5)));
        SessionRecord session = Assert.Single(RollbackService.EndSession(inst, gameDir, null));
        Assert.DoesNotContain(session.Operations, o => o.Category == BlockCategory.Entity);
        Assert.Single(session.NaturalEntityChanges);
        Assert.True(session.NaturalEntityChanges[0].Natural);

        // 上限：250 个区块各 1 只，最多只出 10 个操作，但实体总数不丢。
        List<EntityChange> changes = new List<EntityChange>();
        for (int i = 0; i < 250; i++)
        {
            changes.Add(new EntityChange { ChunkX = i * 3, ChunkZ = 0, Added = 1, TopType = "minecraft:zombie" });
        }
        RollbackOptions options = new RollbackOptions { EntityMaxPerOp = 40, EntityMaxOps = 10 };
        List<WorldOperation> ops = EntityClusterer.Cluster(changes, options);
        Assert.True(ops.Count <= 10, "操作数应被上限压住，实际 " + ops.Count);
        Assert.Equal(250, ops.Sum(o => o.EntityCount));
    }

    [Fact]
    public void 玩家数据_快照_修改_回滚_还原_且整档备份覆盖()
    {
        string worldDir = NewWorld("player", out string gameDir, out _, out Instance inst);
        const string player = "playerdata/aaaaaaaa-0000-0000-0000-000000000002.dat";
        const string adv = "advancements/aaaaaaaa-0000-0000-0000-000000000002.json";
        const string stats = "stats/aaaaaaaa-0000-0000-0000-000000000002.json";
        WritePlayerFile(worldDir, player, "inventory-v1");
        WritePlayerFile(worldDir, adv, "{\"adv\":1}");
        WritePlayerFile(worldDir, stats, "{\"stat\":1}");

        RollbackService.BeginSession(inst, gameDir);
        WritePlayerFile(worldDir, player, "inventory-v2");
        WritePlayerFile(worldDir, adv, "{\"adv\":2}");
        File.Delete(Path.Combine(worldDir, stats.Replace('/', Path.DirectorySeparatorChar)));
        WritePlayerFile(worldDir, "stats/aaaaaaaa-0000-0000-0000-000000000003.json", "{\"stat\":2}");

        SessionRecord session = Assert.Single(RollbackService.EndSession(inst, gameDir, null));
        List<WorldOperation> playerOps = session.Operations.Where(o => o.Category == BlockCategory.PlayerData).ToList();
        Assert.Equal(3, playerOps.Count); // 背包 / 进度 / 统计
        Assert.All(playerOps, o => Assert.False(o.DefaultSelected));
        Assert.All(playerOps, o => Assert.Contains("玩家数据", o.Name));
        Assert.Contains(playerOps, o => o.FileCount >= 2);

        // 整档备份：Saves.BackupSave 是整目录递归，必须把 playerdata 也打进去。
        PyDict backup = Saves.BackupSave(inst, "player");
        using (ZipArchive zip = ZipFile.OpenRead(Py.Str(backup["path"])))
        {
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith(player, StringComparison.Ordinal));
            Assert.Contains(zip.Entries, e => e.FullName.EndsWith(adv, StringComparison.Ordinal));
        }

        RollbackPlan plan = RollbackService.Preview(gameDir, "player", playerOps.Select(o => o.Id), "skip");
        Assert.Equal(4, plan.FileWrites.Count);
        Assert.Empty(plan.Writes);
        Assert.True(plan.HasWork);

        RollbackApplyResult applied = RollbackService.Apply(inst, "player", plan, null, null);
        Assert.True(applied.Ok, string.Join(";", applied.Errors));
        Assert.Equal(4, applied.FilesWritten);
        Assert.Equal("inventory-v1", ReadPlayerFile(worldDir, player));
        Assert.Equal("{\"adv\":1}", ReadPlayerFile(worldDir, adv));
        Assert.Equal("{\"stat\":1}", ReadPlayerFile(worldDir, stats));
        Assert.Equal("", ReadPlayerFile(worldDir, "stats/aaaaaaaa-0000-0000-0000-000000000003.json"));
    }

    [Fact]
    public void 同一区块_方块与实体同时回滚_互不干扰()
    {
        string worldDir = NewWorld("mixed", out string gameDir, out _, out Instance inst);
        BlockStateTable table = new BlockStateTable();
        int stone = table.Intern("minecraft:stone");
        int planks = table.Intern("minecraft:oak_planks");
        WriteChunk(worldDir, table, 0, 0, 3, 64, 3, stone);
        WriteEntityChunk(worldDir, "", 0, 0, EntityChunk(0, 0, Entity("zombie", 31, 3.5, 64, 3.5)));

        RollbackService.BeginSession(inst, gameDir);
        WriteChunk(worldDir, table, 0, 0, 3, 64, 3, planks);
        WriteEntityChunk(worldDir, "", 0, 0, EntityChunk(0, 0, Entity("cow", 32, 3.5, 64, 3.5)));

        SessionRecord session = Assert.Single(RollbackService.EndSession(inst, gameDir, null));
        WorldOperation blockOp = Assert.Single(session.Operations.Where(o => o.Category != BlockCategory.Entity && o.Category != BlockCategory.PlayerData));
        WorldOperation entityOp = Assert.Single(session.Operations.Where(o => o.Category == BlockCategory.Entity));
        Assert.NotEqual(blockOp.Id, entityOp.Id);

        RollbackPlan plan = RollbackService.Preview(gameDir, "mixed", new[] { blockOp.Id, entityOp.Id }, "skip");
        Assert.Single(plan.Writes);
        Assert.Single(plan.EntityWrites);
        Assert.Equal(1, plan.AffectedChunks);

        RollbackApplyResult applied = RollbackService.Apply(inst, "mixed", plan, null, null);
        Assert.True(applied.Ok, string.Join(";", applied.Errors));
        Assert.Equal(1, applied.BlocksWritten);
        Assert.Equal(1, applied.EntityChunksWritten);
        Assert.Equal(stone, ReadBlock(worldDir, table, 3, 64, 3));
        Assert.Contains("minecraft:zombie", EntityIds(ReadEntityChunk(worldDir, "", 0, 0)));
        Assert.NotEqual(
            Path.Combine(worldDir, "region", "r.0.0.mca"),
            Path.Combine(worldDir, "entities", "r.0.0.mca"));
        Assert.True(File.Exists(Path.Combine(worldDir, "region", "r.0.0.mca")));
        Assert.True(File.Exists(Path.Combine(worldDir, "entities", "r.0.0.mca")));
    }

    [Fact]
    public void 实体操作名_英文界面下不含中文()
    {
        string prev = I18nCore.CurrentLang;
        try
        {
            I18nCore.CurrentLang = "en";
            WorldOperation op = new WorldOperation
            {
                Category = BlockCategory.Entity,
                EntityCountHint = 3,
            };
            op.TopBlocks.Add(new KeyValuePair<string, int>("minecraft:zombie", 3));
            string name = OperationNamer.Name(op, new BlockStateTable());
            Assert.Contains("Zombie", name);
            Assert.DoesNotContain(name, ch => ch >= '一' && ch <= '鿿');
        }
        finally
        {
            I18nCore.CurrentLang = prev;
        }
    }
}
