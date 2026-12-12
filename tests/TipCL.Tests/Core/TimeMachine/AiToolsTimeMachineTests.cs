// 时光机 AI / MCP 工具的回归(AI-timemachine):
//   · 五个工具在 schema JSON / 元信息表 / 执行分发里,写工具的读写与「必须确认」口径正确;
//   · 用临时世界(照 TimeMachineFlowTests 的造法)跑 list_world_sessions / list_operations /
//     preview_rollback / rollback_operations / undo_rollback;
//   · Low 置信度的操作带「建议先预览」;
//   · 游戏运行中写工具返回 needs_game_closed(注入静态委托,断言不碰盘)。
//
// 全部走真实临时目录(测试程序集隔离的 TIPCL_HOME 下的实例目录),不 mock 文件系统;
// 唯一的假东西是「游戏正在运行」的判定(TimeMachineTools.GameRunningProbe)与_executor 的宿主门面。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class AiToolsTimeMachineTests : IDisposable
{
    private readonly string _instName = "tm-ai-" + Guid.NewGuid().ToString("N").Substring(0, 8);
    private readonly string _gameDir;
    private readonly BlockStateTable _table = new BlockStateTable();
    private readonly Func<bool> _savedProbe = TimeMachineTools.GameRunningProbe;
    private readonly object? _savedEnabled;

    private global::System.IDisposable? _pack;

    public AiToolsTimeMachineTests()
    {
        _pack = global::TipCL.Tests.ExtensionScope.Use(typeof(global::TipCL.Core.Launcher.Rollback.RollbackService).Assembly);
        _gameDir = Instances.GetInstancePath(_instName);
        Directory.CreateDirectory(_gameDir);
        File.WriteAllText(Path.Combine(_gameDir, ".instance.json"), "{}");
        _savedEnabled = Config.CONFIG.Get("timemachine.enabled");
        Config.CONFIG.Set("timemachine.enabled", true);
        _table.Intern("minecraft:stone");
        _table.Intern("minecraft:oak_planks");
        _table.Intern("minecraft:farmland[moisture=0]");
        _table.Intern("minecraft:wheat[age=0]");
        _table.Intern("minecraft:air");
    }

    public void Dispose()
    {
        _pack?.Dispose();
        TimeMachineTools.GameRunningProbe = _savedProbe;
        Config.CONFIG.Set("timemachine.enabled", _savedEnabled!);
        try { Directory.Delete(_gameDir, true); } catch (Exception) { }
    }

    // ───────────────────────────── 夹具(照 TimeMachineFlowTests)─────────────────────────────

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

    private void WriteChunk(string worldDir, int cx, int cz, Action<DecodedChunk> edit)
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
                chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), _table);
            }
            else
            {
                chunk = NewChunk(_table, cx, cz);
            }
            edit(chunk);
            region.SetChunk(lx, lz, NbtIo.Write(ChunkCodec.Encode(chunk, _table)), 2);
            region.Save();
        }
    }

    /// <summary>用服务自己的状态表读方块:名字与 id 的对应关系与回滚时完全一致。</summary>
    private string ReadBlockName(string worldName, int x, int y, int z)
    {
        BlockStateTable table = RollbackService.TableFor(RollbackService.StoreFor(_gameDir, worldName));
        string worldDir = Path.Combine(_gameDir, "saves", worldName);
        string path = Path.Combine(worldDir, "region", "r." + (x >> 9) + "." + (z >> 9) + ".mca");
        using RegionFile region = RegionFile.Open(path);
        int lx = (x >> 4) & 31, lz = (z >> 4) & 31;
        if (!region.HasChunk(lx, lz))
        {
            return "minecraft:air";
        }
        byte[] raw = region.ReadChunkRaw(lx, lz)!;
        DecodedChunk chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table);
        return table.NameOf(chunk.GetBlock(x & 15, y, z & 15));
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

    /// <summary>一个世界、一次会话:石头地基 → 房子(木板)+ 农田(耕地/小麦),两块相距 8 格。</summary>
    private List<SessionRecord> BuildWorld(string worldName)
    {
        string worldDir = Path.Combine(_gameDir, "saves", worldName);
        Directory.CreateDirectory(worldDir);
        WriteLevelDat(worldDir);
        int stone = _table.Intern("minecraft:stone");
        int planks = _table.Intern("minecraft:oak_planks");
        int farmland = _table.Intern("minecraft:farmland[moisture=0]");
        int wheat = _table.Intern("minecraft:wheat[age=0]");
        WriteChunk(worldDir, 0, 0, chunk =>
        {
            for (int y = -64; y <= -60; y++)
            for (int z = 0; z < 16; z++)
            for (int x = 0; x < 16; x++)
            {
                chunk.SetBlock(x, y, z, stone);
            }
        });
        Instance inst = new Instance(_instName);
        Assert.Equal(Path.GetFullPath(_gameDir), Path.GetFullPath(inst.path));
        Assert.Equal(1, RollbackService.BeginSession(inst, _gameDir));
        WriteChunk(worldDir, 0, 0, chunk =>
        {
            for (int y = -59; y <= -56; y++)
            for (int z = 2; z <= 7; z++)
            for (int x = 2; x <= 7; x++)
            {
                chunk.SetBlock(x, y, z, planks);
            }
            for (int z = 10; z <= 14; z++)
            for (int x = 2; x <= 7; x++)
            {
                chunk.SetBlock(x, -60, z, farmland);
                chunk.SetBlock(x, -59, z, wheat);
            }
        });
        return RollbackService.EndSession(inst, _gameDir, null);
    }

    private sealed class FakeBackend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
            => Task.FromResult<T?>(default);
    }

    private ToolRunner Runner() => new(new FakeBackend())
    {
        PermissionMode = "yolo", Instance = _instName,
        // Rollback and undo now require a per-call acknowledgement in every mode.
        Confirm = (_, _, _, _) => Task.FromResult((true, false)),
    };

    private static PyDict Json(string text) => Py.D(PyJson.Loads(text));

    private static List<string> Ids(PyDict row) => new() { Py.S(row.Get("id")) };

    // ───────────────────────────── 工具表 / 元信息 / 关键词 ─────────────────────────────

    [Fact]
    public void FiveTools_AreInSchemaAndMeta_WithWriteConfirmation()
    {
        List<string> names = Tools.Names();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.All(names, n => Assert.NotNull(ToolMeta.Get(n)));
        foreach (string name in TimeMachineTools.Names)
        {
            Assert.Contains(name, names);
            Assert.NotNull(ToolMeta.Get(name));
            // MCP 的 tools/list 现读 Tools.Schemas + ToolMeta,不在隐藏表里就自动可见(无需在 Mcp.cs 另写一份)
            Assert.False(McpServer.IsExposed(name), name + " 不应通过 MCP 暴露");
        }

        Assert.True(ToolMeta.Get("list_world_sessions")!.@readonly);
        Assert.True(ToolMeta.Get("list_operations")!.@readonly);
        Assert.True(ToolMeta.Get("preview_rollback")!.@readonly);
        Assert.False(ToolMeta.Get("rollback_operations")!.@readonly);
        Assert.False(ToolMeta.Get("undo_rollback")!.@readonly);
        Assert.Equal("write_local", ToolMeta.Get("rollback_operations")!.side_effect);
        Assert.Equal("high", ToolMeta.Get("rollback_operations")!.risk);
        Assert.Equal("write_local", ToolMeta.Get("undo_rollback")!.side_effect);
        Assert.Equal("high", ToolMeta.Get("undo_rollback")!.risk);
        // 每次都要确认:不给「本对话都允许」,执行器与确认卡两道都守
        Assert.True(ToolRunner.NeverAlwaysAllow("rollback_operations"));
        Assert.True(ToolRunner.NeverAlwaysAllow("undo_rollback"));
        Assert.False(ToolRunner.NeverAlwaysAllow("preview_rollback"));
        Assert.True(Tools.IsWriteTool("rollback_operations"));
        Assert.False(Tools.IsWriteTool("preview_rollback"));

        // 参数形状与文档一致
        PyDict schema = Schemas("rollback_operations");
        PyDict props = Py.D(schema.Get("properties"));
        Assert.Contains("instance", props.Keys);
        Assert.Contains("world", props.Keys);
        Assert.Contains("operations", props.Keys);
        Assert.Contains("mode", props.Keys);
        Assert.Contains("operations", Py.ListOr(schema.Get("required")).Select(Py.Str));
        PyDict previewProps = Py.D(Schemas("preview_rollback").Get("properties"));
        Assert.Equal(new[] { "instance", "mode", "operations", "version", "world" }, previewProps.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        PyDict sessions = Schemas("list_world_sessions");
        Assert.Equal(new[] { "instance", "version", "world" }, Py.D(sessions.Get("properties")).Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());

        // 「把昨天盖的房子撤了」要能带出这套工具(按需加载)
        List<string> picked = Tools.SelectToolSchemas(new List<object>
        {
            PyDict.Of("role", "user", "content", "把昨天盖的房子撤了，农田留着"),
        }).Select(Tools.SchemaName).ToList();
        Assert.Contains("list_operations", picked);
        Assert.Contains("rollback_operations", picked);
        Assert.Contains("时光机", AiData.SystemPrompt());
    }

    private static PyDict Schemas(string name)
        => Py.D(Py.D(Py.D(Tools.Schemas.First(s => Tools.SchemaName(s) == name)).Get("function")).Get("parameters"));

    // ───────────────────────────── 读:会话 / 操作 / 预览 ─────────────────────────────

    [Fact]
    public async Task SessionsOperationsAndPreview_ReturnRealData()
    {
        List<SessionRecord> sessions = BuildWorld("tmtest");
        Assert.Single(sessions);
        string sessionId = sessions[0].Id;
        ToolRunner runner = Runner();

        PyDict list = Json(await runner.RunAsync(new ToolCall("s1", "list_world_sessions",
            PyDict.Of("instance", _instName, "world", "tmtest"))));
        Assert.True(Py.Truthy(list.Get("ok")), PyJson.Dumps(list));
        List<object> rows = Py.ListOr(list.Get("sessions"));
        Assert.Single(rows);
        PyDict row = Py.D(rows[0]);
        Assert.Equal(sessionId, Py.S(row.Get("id")));
        Assert.Equal("tmtest", Py.S(row.Get("world")));
        Assert.Equal("SnapshotDiff", Py.S(row.Get("source")));
        Assert.Equal("Unverified", Py.S(row.Get("health")));
        Assert.True(Py.Int(row.Get("operations")) >= 2, PyJson.Dumps(row));
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}", Py.S(row.Get("start")));

        PyDict ops = Json(await runner.RunAsync(new ToolCall("s2", "list_operations",
            PyDict.Of("instance", _instName, "world", "tmtest", "session", sessionId))));
        List<object> opRows = Py.ListOr(ops.Get("operations"));
        Assert.True(opRows.Count >= 2, PyJson.Dumps(ops));
        Assert.All(opRows, o => Assert.StartsWith(sessionId + "#", Py.S(Py.D(o).Get("id"))));
        PyDict house = opRows.Select(Py.D).First(o => Py.S(o.Get("category")) == "Building");
        Assert.NotEqual("", Py.S(house.Get("name")));
        Assert.True(Py.Int(house.Get("blocks")) > 0);
        Assert.Equal("SnapshotDiff", Py.S(house.Get("source")));
        Assert.Equal("Medium", Py.S(house.Get("confidence")));
        Assert.Equal(6, Py.ListOr(house.Get("bbox")).Count);
        Assert.Equal(sessionId, Py.S(house.Get("session")));
        Assert.DoesNotContain("hint", house.Keys);

        PyDict preview = Json(await runner.RunAsync(new ToolCall("s3", "preview_rollback",
            PyDict.Of("instance", _instName, "world", "tmtest", "operations", Ids(house).Cast<object>().ToList()))));
        Assert.True(Py.Truthy(preview.Get("ok")), PyJson.Dumps(preview));
        Assert.Equal("tmtest", Py.S(preview.Get("world")));
        Assert.True(Py.Int(preview.Get("writes")) > 0);
        Assert.Equal(0L, Py.Int(preview.Get("conflicts")));
        Assert.True(Py.Int(preview.Get("affected_chunks")) >= 1);
        Assert.Equal("SnapshotDiff", Py.S(preview.Get("source")));
        Assert.Equal("Medium", Py.S(preview.Get("confidence")));
        Assert.Empty(Py.ListOr(preview.Get("conflicts_preview")));
        // 只读预览不写盘:房子还在
        Assert.Equal("minecraft:oak_planks", ReadBlockName("tmtest", 4, -58, 4));
    }

    // ───────────────────────────── 写:回滚 / 撤销回滚 ─────────────────────────────

    [Fact]
    public async Task RollbackAndUndo_RoundTripTheHouse()
    {
        List<SessionRecord> sessions = BuildWorld("tmtest");
        string sessionId = sessions[0].Id;
        TimeMachineTools.GameRunningProbe = () => false; // 不依赖本机有没有 javaw
        ToolRunner runner = Runner();

        PyDict ops = Json(await runner.RunAsync(new ToolCall("o1", "list_operations",
            PyDict.Of("instance", _instName, "world", "tmtest", "session", sessionId))));
        PyDict house = Py.ListOr(ops.Get("operations")).Select(Py.D).First(o => Py.S(o.Get("category")) == "Building");
        Assert.Equal("minecraft:oak_planks", ReadBlockName("tmtest", 4, -58, 4));

        PyDict rolled = Json(await runner.RunAsync(new ToolCall("r1", "rollback_operations",
            PyDict.Of("instance", _instName, "world", "tmtest", "operations", Ids(house).Cast<object>().ToList()))));
        Assert.True(Py.Truthy(rolled.Get("ok")), PyJson.Dumps(rolled));
        Assert.True(Py.Int(rolled.Get("blocks_written")) > 0);
        Assert.NotEqual("", Py.S(rolled.Get("undo_session")));
        Assert.True(Py.Truthy(rolled.Get("message")));
        // 房子回到空气,农田保留
        Assert.Equal("minecraft:air", ReadBlockName("tmtest", 4, -58, 4));
        Assert.Equal("minecraft:wheat", ReadBlockName("tmtest", 4, -59, 12));
        // 回滚前的整档备份落在 <实例>/backups
        string backupDir = Py.S(rolled.Get("backup_dir"));
        Assert.True(Directory.Exists(backupDir));
        Assert.NotEmpty(Directory.GetFiles(backupDir, "*.zip"));

        PyDict undone = Json(await runner.RunAsync(new ToolCall("u1", "undo_rollback",
            PyDict.Of("instance", _instName, "world", "tmtest"))));
        Assert.True(Py.Truthy(undone.Get("ok")), PyJson.Dumps(undone));
        Assert.Equal(Py.S(rolled.Get("undo_session")), Py.S(undone.Get("undone_session")));
        Assert.True(Py.Int(undone.Get("blocks_written")) > 0);
        // 房子回来了
        Assert.Equal("minecraft:oak_planks", ReadBlockName("tmtest", 4, -58, 4));
    }

    // ───────────────────────────── 确认卡预览 ─────────────────────────────

    [Fact]
    public async Task ConfirmPreview_SaysBlocksBackupConflictsAndGameRunning()
    {
        List<SessionRecord> sessions = BuildWorld("tmtest");
        string sessionId = sessions[0].Id;
        ToolRunner runner = Runner();
        PyDict ops = Json(await runner.RunAsync(new ToolCall("c0", "list_operations",
            PyDict.Of("instance", _instName, "world", "tmtest", "session", sessionId))));
        PyDict house = Py.ListOr(ops.Get("operations")).Select(Py.D).First(o => Py.S(o.Get("category")) == "Building");
        PyDict args = PyDict.Of("instance", _instName, "world", "tmtest",
            "operations", Ids(house).Cast<object>().ToList());

        PyDict? preview = Preview.ChangePreview("rollback_operations", args, _instName);
        Assert.NotNull(preview);
        string text = string.Join("\n", Preview.Flatten(preview));
        Assert.Contains("写回", text);
        Assert.Contains(Saves.BackupsDir(new Instance(_instName)), text);
        Assert.Contains("冲突处理", text);
        Assert.Contains("游戏运行中会失败：请先退出游戏", text);
        Assert.Contains("之后可以撤销", text);
        Assert.Equal("回滚方块操作", Tools.Label("rollback_operations"));
        Assert.Equal("撤销上次回滚", Tools.Label("undo_rollback"));

        // 撤销回滚的预览:没有回滚记录时给「不会执行」的说明,而不是 null
        PyDict? undoPreview = Preview.ChangePreview("undo_rollback",
            PyDict.Of("instance", _instName, "world", "tmtest"), _instName);
        Assert.NotNull(undoPreview);
        string undoText = string.Join("\n", Preview.Flatten(undoPreview));
        Assert.Contains("还没有回滚记录", undoText);
    }

    // ───────────────────────────── 低置信度提示 ─────────────────────────────

    [Fact]
    public async Task LowConfidence_Operation_CarriesPreviewHint()
    {
        List<SessionRecord> sessions = BuildWorld("tmtest");
        SessionRecord full = RollbackService.Session(_gameDir, "tmtest", sessions[0].Id)!;
        full.Operations[0].Confidence = Confidence.Low;
        TimelineStore.SaveFull(RollbackService.StoreFor(_gameDir, "tmtest"), full);
        ToolRunner runner = Runner();

        PyDict ops = Json(await runner.RunAsync(new ToolCall("l1", "list_operations",
            PyDict.Of("instance", _instName, "world", "tmtest", "session", full.Id))));
        PyDict low = Py.ListOr(ops.Get("operations")).Select(Py.D).First(o => Py.S(o.Get("confidence")) == "Low");
        Assert.Contains("这是自动识别/未记录的变化，建议先预览", Py.S(low.Get("hint")));

        PyDict preview = Json(await runner.RunAsync(new ToolCall("l2", "preview_rollback",
            PyDict.Of("instance", _instName, "world", "tmtest", "operations", Ids(low).Cast<object>().ToList()))));
        Assert.Equal("Low", Py.S(preview.Get("confidence")));
        Assert.Contains("建议先预览", Py.S(preview.Get("warning")));
    }

    // ───────────────────────────── 游戏运行中 ─────────────────────────────

    [Fact]
    public async Task WriteTools_ReturnNeedsGameClosed_AndDoNotTouchDisk()
    {
        List<SessionRecord> sessions = BuildWorld("tmtest");
        string sessionId = sessions[0].Id;
        string region = Path.Combine(_gameDir, "saves", "tmtest", "region", "r.0.0.mca");
        byte[] before = File.ReadAllBytes(region);
        ToolRunner runner = Runner();

        PyDict ops = Json(await runner.RunAsync(new ToolCall("g0", "list_operations",
            PyDict.Of("instance", _instName, "world", "tmtest", "session", sessionId))));
        PyDict house = Py.ListOr(ops.Get("operations")).Select(Py.D).First(o => Py.S(o.Get("category")) == "Building");

        TimeMachineTools.GameRunningProbe = () => true;
        try
        {
            PyDict rolled = Json(await runner.RunAsync(new ToolCall("g1", "rollback_operations",
                PyDict.Of("instance", _instName, "world", "tmtest", "operations", Ids(house).Cast<object>().ToList()))));
            Assert.False(Py.Truthy(rolled.Get("ok")));
            Assert.Equal(TimeMachineTools.NeedsGameClosed, Py.S(rolled.Get("error")));
            Assert.Contains("请先退出游戏", Py.S(rolled.Get("message")));

            PyDict undone = Json(await runner.RunAsync(new ToolCall("g2", "undo_rollback",
                PyDict.Of("instance", _instName, "world", "tmtest"))));
            Assert.Equal(TimeMachineTools.NeedsGameClosed, Py.S(undone.Get("error")));
        }
        finally
        {
            TimeMachineTools.GameRunningProbe = _savedProbe;
        }
        // 被拒绝的写工具没有碰存档
        Assert.Equal(before, File.ReadAllBytes(region));
        // 只读工具不受影响
        PyDict list = Json(await runner.RunAsync(new ToolCall("g3", "list_world_sessions",
            PyDict.Of("instance", _instName, "world", "tmtest"))));
        Assert.True(Py.Truthy(list.Get("ok")));
    }

    // ───────────────────────────── 找不到目标时的可操作错误 ─────────────────────────────

    [Fact]
    public async Task MissingWorldOrOperation_ErrorsListOptions()
    {
        BuildWorld("tmtest");
        ToolRunner runner = Runner();

        PyDict world = Json(await runner.RunAsync(new ToolCall("m1", "list_world_sessions",
            PyDict.Of("instance", _instName, "world", "nope"))));
        Assert.Equal("world_not_found", Py.S(world.Get("error")));
        Assert.Contains("tmtest", Py.ListOr(world.Get("worlds")).Select(Py.Str));

        PyDict op = Json(await runner.RunAsync(new ToolCall("m2", "preview_rollback",
            PyDict.Of("instance", _instName, "world", "tmtest", "operations", new List<object> { "op-999" }))));
        Assert.Equal("operations_not_found", Py.S(op.Get("error")));
        Assert.NotEmpty(Py.ListOr(op.Get("available")));
        Assert.Contains("list_operations", Py.S(op.Get("message")));

        PyDict noUndo = Json(await runner.RunAsync(new ToolCall("m3", "undo_rollback",
            PyDict.Of("instance", _instName, "world", "tmtest"))));
        Assert.Equal("no_rollback_session", Py.S(noUndo.Get("error")));
    }
}
