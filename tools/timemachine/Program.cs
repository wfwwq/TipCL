// 时光机命令行：不经过界面就能跑「拍快照 → 出操作 → 回滚 → 撤销」，用来做真机验收与排障。
// 用法见 PrintUsage()。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Nbt;
using TipCL.Core.Launcher.Sync;

namespace TipCL.Tm;

public static class Program
{
    public static int Main(string[] rawArgs)
    {
        if (rawArgs.Length == 0 || rawArgs[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return rawArgs.Length == 0 ? 2 : 0;
        }
        string cmd = rawArgs[0];
        string[] args = rawArgs.Skip(1).ToArray();
        try
        {
            switch (cmd)
            {
                case "snapshot": return Snapshot(args);
                case "end": return End(args);
                case "list": return ListSessions(args);
                case "ops": return Ops(args);
                case "plan": return PlanCmd(args);
                case "apply": return ApplyCmd(args);
                case "undo": return UndoCmd(args);
                case "dump": return Dump(args);
                case "analyze": return AnalyzeCmd(args);
                case "chunks": return ChunksCmd(args);
                case "block": return BlockCmd(args);
                case "rawchunk": return RawChunkCmd(args);
                case "verify": return VerifyCmd(args);
                default:
                    Console.Error.WriteLine("未知命令: " + cmd);
                    PrintUsage();
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("失败: " + ex);
            return 1;
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine(@"tipcl-tm —— TipCL 时光机命令行

  snapshot <gameDir>                         启动前：给 gameDir/saves 下每个世界拍基线
  end      <gameDir>  [world]                退出后：算 diff / 聚类 / 落时间线（不给 world 就全部）
  list     <gameDir>  <world>                列出会话
  ops      <gameDir>  <world> [sessionId]    列出某会话的操作
  plan     <gameDir>  <world> <sessionId> <opId,opId> [skip|force]
  apply    <gameDir>  <world> <sessionId> <opId,opId> [skip|force]
  undo     <gameDir>  <world>                撤销最近一次回滚
  dump     <gameDir>  <world>                打印 level.dat 里的版本信息与各维度 region 文件数
  verify   <regionDir>                       逐区块做 解码→改一块→编码→再解码 的全量比对

gameDir = 实例目录（含 saves/），例如 E:\.minecraft\probe");
    }

    private static Instance MakeInstance(string gameDir)
    {
        Instance inst = new Instance("timemachine-cli");
        inst.name = Path.GetFileName(gameDir.TrimEnd('\\', '/'));
        inst.path = Path.GetFullPath(gameDir);
        return inst;
    }

    private static int Snapshot(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        Instance inst = MakeInstance(gameDir);
        Console.WriteLine("拍基线快照: " + gameDir);
        int n = RollbackService.BeginSession(inst, inst.path, (name, done, total) =>
        {
            if (done == total || done % 25 == 0) Console.WriteLine($"  [{done}/{total}] {name}");
        });
        Console.WriteLine("完成，共 " + n + " 个世界");
        return 0;
    }

    private static int End(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        Instance inst = MakeInstance(gameDir);
        List<SessionRecord> sessions = RollbackService.EndSession(inst, inst.path, Console.WriteLine);
        if (sessions.Count == 0)
        {
            Console.WriteLine("没有待处理的会话（先跑 snapshot）");
            return 0;
        }
        foreach (SessionRecord s in sessions) PrintSession(s);
        return 0;
    }

    private static int ListSessions(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        List<SessionRecord> sessions = RollbackService.Sessions(gameDir, world);
        if (sessions.Count == 0) Console.WriteLine("（没有会话）");
        foreach (SessionRecord s in sessions)
        {
            string flag = s.IsRollback ? " [回滚]" : "";
            Console.WriteLine($"{s.Id}  操作 {s.Operations.Count}  变化 {s.ChangeCount}  自然 {s.NaturalCount}{flag}  {s.Note}");
        }
        return 0;
    }

    private static int Ops(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        string? sessionId = args.Length > 2 ? args[2] : null;
        List<SessionRecord> sessions = RollbackService.Sessions(gameDir, world);
        if (sessionId != null) sessions = sessions.Where(s => s.Id == sessionId).ToList();
        foreach (SessionRecord index in sessions)
        {
            SessionRecord? s = RollbackService.Session(gameDir, world, index.Id);
            if (s == null) continue;
            Console.WriteLine($"== {s.Id}  {s.ChangeCount} 变化 / {s.NaturalCount} 自然 / 新生成 {s.NewChunkCount} 区块  {s.Note}");
            foreach (WorldOperation op in s.Operations)
            {
                Console.WriteLine($"  {op.Id}  {op.Name}  类别={op.Category}  {op.BlockCount} 块  放{op.Placed}/挖{op.Removed}  " +
                                  $"bbox=({op.MinX},{op.MinY},{op.MinZ})-({op.MaxX},{op.MaxY},{op.MaxZ})  dim={op.Dimension}");
                if (op.TopBlocks.Count > 0)
                {
                    Console.WriteLine("      主要方块: " + string.Join(", ", op.TopBlocks.Select(kv => kv.Key + "×" + kv.Value)));
                }
            }
        }
        return 0;
    }

    private static int PlanCmd(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        string sessionId = Need(args, 2, "<sessionId>");
        string[] ids = Need(args, 3, "<opId,opId>").Split(',', StringSplitOptions.RemoveEmptyEntries);
        string mode = args.Length > 4 ? args[4] : "skip";

        SessionRecord? s = RollbackService.Session(gameDir, world, sessionId);
        if (s == null)
        {
            Console.Error.WriteLine("找不到会话: " + sessionId);
            return 1;
        }
        List<BlockChange> changes = s.Operations.Where(o => ids.Contains(o.Id)).SelectMany(o => o.Changes).ToList();
        Console.WriteLine($"选中 {changes.Count} 个变化，生成计划（{mode}）");
        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        BlockStateTable table = RollbackService.TableFor(store);
        using HeadWorld head = new HeadWorld(store.WorldPath, table);
        RollbackPlan plan = RollbackPlanner.Plan(changes, head, mode);
        Console.WriteLine($"写入 {plan.Writes.Count} / 已是目标 {plan.AlreadyDone} / 冲突 {plan.Conflicts.Count} / 影响区块 {plan.AffectedChunks}");
        foreach (RollbackConflict c in plan.Conflicts.Take(20))
        {
            Console.WriteLine($"  冲突 {c.Change.Dimension} {c.Change.X},{c.Change.Y},{c.Change.Z}  " +
                              $"head={table.Get(c.HeadState)}  before={table.Get(c.Change.Before)}  after={table.Get(c.Change.After)}");
        }
        return 0;
    }

    private static int ApplyCmd(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        string sessionId = Need(args, 2, "<sessionId>");
        string[] ids = Need(args, 3, "<opId,opId>").Split(',', StringSplitOptions.RemoveEmptyEntries);
        string mode = args.Length > 4 ? args[4] : "skip";
        Instance inst = MakeInstance(gameDir);

        SessionRecord? s = RollbackService.Session(gameDir, world, sessionId);
        if (s == null)
        {
            Console.Error.WriteLine("找不到会话: " + sessionId);
            return 1;
        }
        List<BlockChange> changes = s.Operations.Where(o => ids.Contains(o.Id)).SelectMany(o => o.Changes).ToList();
        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        BlockStateTable table = RollbackService.TableFor(store);
        RollbackPlan plan;
        using (HeadWorld head = new HeadWorld(store.WorldPath, table))
        {
            plan = RollbackPlanner.Plan(changes, head, mode);
        }
        plan.OperationIds = ids.ToList();
        Console.WriteLine($"计划: 写入 {plan.Writes.Count} / 已是目标 {plan.AlreadyDone} / 冲突 {plan.Conflicts.Count}");
        RollbackApplyResult result = RollbackService.Apply(inst, world, plan, (m, d, t) => Console.WriteLine($"  {m} [{d}/{t}]"), Console.WriteLine);
        Console.WriteLine($"结果: 写回 {result.BlocksWritten} 块，方块实体 {result.BlockEntitiesWritten}，区域 {result.RegionsTouched}");
        foreach (string e in result.Errors) Console.Error.WriteLine("  错误: " + e);
        return result.Ok ? 0 : 1;
    }

    private static int UndoCmd(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        Instance inst = MakeInstance(gameDir);
        List<SessionRecord> sessions = RollbackService.Sessions(gameDir, world);
        SessionRecord? last = sessions.FirstOrDefault(s => s.IsRollback);
        if (last == null)
        {
            Console.Error.WriteLine("没有可撤销的回滚");
            return 1;
        }
        SessionRecord? full = RollbackService.Session(gameDir, world, last.Id);
        if (full == null)
        {
            Console.Error.WriteLine("回滚会话读不出来");
            return 1;
        }
        List<BlockChange> changes = full.Operations.SelectMany(o => o.Changes).ToList();
        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        BlockStateTable table = RollbackService.TableFor(store);
        RollbackPlan plan;
        using (HeadWorld head = new HeadWorld(store.WorldPath, table))
        {
            plan = RollbackPlanner.Plan(changes, head, "skip");
        }
        plan.OperationIds = full.Operations.Select(o => o.Id).ToList();
        Console.WriteLine($"撤销 {last.Id}: 写入 {plan.Writes.Count} / 冲突 {plan.Conflicts.Count}");
        RollbackApplyResult result = RollbackService.Apply(inst, world, plan, null, Console.WriteLine);
        Console.WriteLine($"结果: 写回 {result.BlocksWritten} 块");
        foreach (string e in result.Errors) Console.Error.WriteLine("  错误: " + e);
        return result.Ok ? 0 : 1;
    }

    private static int RawChunkCmd(string[] args)
    {
        string file = Need(args, 0, "<mca>");
        int lx = int.Parse(Need(args, 1, "<lx>")), lz = int.Parse(Need(args, 2, "<lz>"));
        using RegionFile region = RegionFile.Open(file);
        Console.WriteLine($"hasChunk={region.HasChunk(lx,lz)} compression={region.CompressionType(lx,lz)}");
        byte[]? raw = region.ReadChunkRaw(lx, lz);
        if (raw == null) { Console.WriteLine("raw=null"); return 0; }
        Console.WriteLine($"raw bytes={raw.Length}");
        var table = new BlockStateTable();
        var root = (TipCL.Core.Launcher.Rollback.Nbt.NbtCompound)TipCL.Core.Launcher.Rollback.Nbt.NbtIo.Read(raw);
        Console.WriteLine("root keys: " + string.Join(",", root.Keys));
        var lightOn = root.Get("isLightOn");
        Console.WriteLine("isLightOn=" + (lightOn == null ? "(无)"
            : lightOn.Type + ":" + (lightOn is TipCL.Core.Launcher.Rollback.Nbt.NbtByte lb ? lb.Value.ToString() : lightOn.ToString())));
        var heightmaps = root.GetCompound("Heightmaps") ?? root.GetCompound("heightmaps");
        if (heightmaps == null) Console.WriteLine("Heightmaps=(无)");
        else
        {
            foreach (var kv in heightmaps)
            {
                var la = kv.Value as TipCL.Core.Launcher.Rollback.Nbt.NbtLongArray;
                string first = la == null || la.Value.Length < 2 ? "" : $" first2={la.Value[0]},{la.Value[1]}";
                Console.WriteLine($"  {kv.Key}={(la == null ? kv.Value.Type.ToString() : la.Value.Length + " longs")}{first}");
            }
        }
        var sections = root.GetList("sections");
        Console.WriteLine($"sections={sections?.Count}");
        if (sections != null)
        {
            foreach (var t in sections.Items)
            {
                if (t is not TipCL.Core.Launcher.Rollback.Nbt.NbtCompound sec) continue;
                var st = sec.GetCompound("block_states");
                var pl = st?.GetList("palette");
                var da = st?.GetLongArray("data");
                int sy = sec.Get("Y") is TipCL.Core.Launcher.Rollback.Nbt.NbtByte yb ? yb.Value : sec.GetInt("Y", -99);
                string pal0 = pl == null || pl.Count == 0 ? "" : string.Join("|", pl.Items.Select(x => x is TipCL.Core.Launcher.Rollback.Nbt.NbtString ns ? ns.Value : (x is TipCL.Core.Launcher.Rollback.Nbt.NbtCompound c2 ? "C:" + c2.GetString("Name", "?") : "?")));
                Console.WriteLine($"  raw Y={sy} paletteN={pl?.Count} dataLongs={da?.Length} pal={pal0}");
                if (sy == -4 && pl != null)
                {
                    foreach (var it in pl.Items.Take(7))
                    {
                        if (it is TipCL.Core.Launcher.Rollback.Nbt.NbtCompound cc)
                            Console.WriteLine("    entry keys=" + string.Join(",", cc.Keys) + " => " + string.Join(" ", cc.Select(kv => kv.Key + "=" + (kv.Value is TipCL.Core.Launcher.Rollback.Nbt.NbtString ss ? ss.Value : kv.Value.Type.ToString()))));
                        else Console.WriteLine("    entry type=" + it.Type);
                    }
                }
            }
        }
        var chunk = ChunkCodec.Decode(root, table);
        int lightSections = 0;
        if (sections != null)
        {
            foreach (var t in sections.Items)
            {
                if (t is TipCL.Core.Launcher.Rollback.Nbt.NbtCompound ls && (ls.Has("SkyLight") || ls.Has("BlockLight")))
                    lightSections++;
            }
        }
        Console.WriteLine($"sectionsWithLight={lightSections}/{sections?.Count}");
        foreach (var kv in chunk.Sections.OrderBy(k => k.Key))
        {
            var sd = kv.Value;
            int nonAir = 0;
            for (int i = 0; i < 4096; i++) if (sd.Blocks[i] != 0) nonAir++;
            Console.WriteLine($"  Y={sd.Y} palette={sd.PaletteIds.Length} nonAirIdx={nonAir} sample={string.Join("|", sd.PaletteIds.Take(3).Select(id => table.Get(id)))}");
        }
        Console.WriteLine($"PaletteAsString={chunk.PaletteAsString}");
        return 0;
    }

    /// <summary>
    /// 逐区块验证 ChunkCodec：解码 → 每段改一个方块 → 编码（NBT 落一遍）→ 再解码，
    /// 逐格比较 4096×N 个状态 id；同时检查写出的字符串 palette 里不能出现带属性的规范串
    /// （26.3 会把 "minecraft:wheat[age=7]" 当资源名解析失败 → 空气）。
    /// 任何不一致都打印 区域/区块/段/坐标/改前改后。
    /// </summary>
    private static int VerifyCmd(string[] args)
    {
        string regionDir = Need(args, 0, "<regionDir>");
        if (!Directory.Exists(regionDir))
        {
            Console.Error.WriteLine("目录不存在: " + regionDir);
            return 1;
        }
        BlockStateTable table = new BlockStateTable();
        int farmlandWet = table.Intern("minecraft:farmland[moisture=7]");
        int gold = table.Intern("minecraft:gold_block");
        long files = 0, chunks = 0, sections = 0, blocks = 0;
        int mismatches = 0, propertyStrings = 0;
        List<string> examples = new List<string>();

        foreach (string file in Directory.EnumerateFiles(regionDir, "*.mca").OrderBy(x => x, StringComparer.Ordinal))
        {
            files++;
            using RegionFile region = RegionFile.Open(file);
            for (int lz = 0; lz < 32; lz++)
            {
                for (int lx = 0; lx < 32; lx++)
                {
                    if (!region.HasChunk(lx, lz)) continue;
                    string at = Path.GetFileName(file) + " 区块 " + lx + "," + lz;
                    byte[]? raw = region.ReadChunkRaw(lx, lz);
                    if (raw == null)
                    {
                        mismatches++;
                        examples.Add(at + ": 读不出来");
                        continue;
                    }
                    DecodedChunk chunk;
                    try
                    {
                        chunk = ChunkCodec.Decode((NbtCompound)NbtIo.Read(raw), table);
                    }
                    catch (Exception ex)
                    {
                        mismatches++;
                        examples.Add(at + ": 解码失败 " + ex.Message);
                        continue;
                    }
                    chunks++;

                    // 期望值：先在改块前把每段的 4096 格状态拍下来，改完再把目标格换成新 id。
                    Dictionary<int, int[]> expected = new Dictionary<int, int[]>();
                    foreach (KeyValuePair<int, SectionData> kv in chunk.Sections)
                    {
                        int[] states = new int[4096];
                        for (int i = 0; i < 4096; i++) states[i] = kv.Value.PaletteIds[kv.Value.Blocks[i]];
                        expected[kv.Key] = states;
                        int y = kv.Key * 16;
                        int current = chunk.GetBlock(0, y, 0);
                        int next = current == farmlandWet ? gold : farmlandWet;
                        chunk.SetBlock(0, y, 0, next);
                        states[0] = next;
                        sections++;
                    }

                    NbtCompound encoded = ChunkCodec.Encode(chunk, table);
                    // 26.3 的字符串 palette 条目只接受资源名；带属性的规范串必须走复合写法。
                    NbtList? outSections = encoded.GetList("sections");
                    if (outSections != null)
                    {
                        foreach (NbtTag t in outSections.Items)
                        {
                            if (t is not NbtCompound sec) continue;
                            NbtList? palette = sec.GetCompound("block_states")?.GetList("palette");
                            if (palette == null) continue;
                            foreach (NbtTag entry in palette.Items)
                            {
                                if (entry is NbtString s && s.Value.IndexOf('[') >= 0)
                                {
                                    propertyStrings++;
                                    if (examples.Count < 40) examples.Add(at + ": 字符串 palette 里出现带属性的状态 " + s.Value);
                                }
                            }
                        }
                    }

                    DecodedChunk again = ChunkCodec.Decode((NbtCompound)NbtIo.Read(NbtIo.Write(encoded)), table);
                    foreach (KeyValuePair<int, int[]> kv in expected)
                    {
                        if (!again.Sections.TryGetValue(kv.Key, out SectionData? sec))
                        {
                            mismatches++;
                            examples.Add(at + " Y=" + kv.Key + ": 编码后整段丢失");
                            continue;
                        }
                        for (int i = 0; i < 4096; i++)
                        {
                            blocks++;
                            int got = sec.PaletteIds[sec.Blocks[i]];
                            int want = kv.Value[i];
                            if (got == want) continue;
                            mismatches++;
                            if (examples.Count < 40)
                            {
                                int y = kv.Key * 16 + ((i >> 8) & 15);
                                int z = (i >> 4) & 15;
                                int x = i & 15;
                                examples.Add(at + " Y=" + kv.Key + " (" + x + "," + y + "," + z + "): 改前 " +
                                    table.Get(want) + " → 改后 " + table.Get(got));
                            }
                        }
                    }
                }
            }
        }

        Console.WriteLine($"文件 {files} 个，区块 {chunks} 个，段 {sections} 个，逐格比较 {blocks} 格；" +
            $"不一致 {mismatches} 处，字符串 palette 带属性 {propertyStrings} 处");
        foreach (string e in examples) Console.WriteLine("  " + e);
        return mismatches == 0 && propertyStrings == 0 ? 0 : 1;
    }

    private static int BlockCmd(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        int x = int.Parse(Need(args, 2, "<x>")), y = int.Parse(Need(args, 3, "<y>")), z = int.Parse(Need(args, 4, "<z>"));
        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        BlockStateTable table = RollbackService.TableFor(store);
        using HeadWorld head = new HeadWorld(store.WorldPath, table);
        int id = head.GetBlock(Dimensions.Overworld, x, y, z);
        Console.WriteLine($"{x},{y},{z} = {table.Get(id)}");
        return 0;
    }

    private static int ChunksCmd(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        string snapshotId = Need(args, 2, "<snapshotId>");
        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        BlockStateTable table = RollbackService.TableFor(store);
        SnapshotManifest? manifest = store.LoadManifest(snapshotId);
        if (manifest == null) { Console.Error.WriteLine("没有清单"); return 1; }
        DiffResult diff = WorldDiff.Diff(manifest, store, store.WorldPath, table, Console.WriteLine);
        Console.WriteLine($"总变化 {diff.Changes.Count}，区块 {diff.ChangedChunks}，比对 {diff.ComparedChunks}");
        foreach (var g in diff.Changes.GroupBy(c => (c.Dimension, c.ChunkX, c.ChunkZ)).OrderByDescending(g => g.Count()).Take(12))
        {
            Console.WriteLine($"  {g.Key.Dimension} chunk {g.Key.ChunkX},{g.Key.ChunkZ}: {g.Count()} 块");
        }
        Console.WriteLine("样例:");
        foreach (var c in diff.Changes.Take(8))
            Console.WriteLine($"  {c.X},{c.Y},{c.Z}: {table.Get(c.Before)} -> {table.Get(c.After)} natural={c.Natural}");
        return 0;
    }

    private static int AnalyzeCmd(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        string snapshotId = Need(args, 2, "<snapshotId>");
        SessionRecord? s = RollbackService.Analyze(gameDir, world, snapshotId, 0, Console.WriteLine);
        if (s == null)
        {
            Console.Error.WriteLine("找不到基线快照: " + snapshotId);
            return 1;
        }
        PrintSession(s);
        return 0;
    }

    private static int Dump(string[] args)
    {
        string gameDir = Need(args, 0, "<gameDir>");
        string world = Need(args, 1, "<world>");
        string worldDir = Path.Combine(gameDir, "saves", world);
        Console.WriteLine("世界目录: " + worldDir);
        if (!Directory.Exists(worldDir))
        {
            Console.Error.WriteLine("不存在");
            return 1;
        }
        SnapshotSyncPublic.ReadLevelDat(worldDir, out int dv, out string gv);
        Console.WriteLine($"DataVersion={dv}  Version={gv}");
        foreach (string d in new[] { "", "DIM-1", "DIM1" })
        {
            string dir = d.Length == 0 ? Path.Combine(worldDir, "region") : Path.Combine(worldDir, d, "region");
            if (!Directory.Exists(dir)) continue;
            int files = Directory.EnumerateFiles(dir, "*.mca").Count();
            Console.WriteLine($"  {(d.Length == 0 ? "overworld" : d)}: {files} 个 region");
        }
        return 0;
    }

    private static void PrintSession(SessionRecord s)
    {
        string flag = s.IsRollback ? " [回滚]" : "";
        Console.WriteLine($"会话 {s.Id}{flag}  {s.ChangeCount} 变化 / {s.NaturalCount} 自然 / 新生成 {s.NewChunkCount} 区块  {s.Note}");
        foreach (WorldOperation op in s.Operations)
        {
            Console.WriteLine($"  {op.Id}  {op.Name}  {op.BlockCount} 块  ({op.MinX},{op.MinY},{op.MinZ})-({op.MaxX},{op.MaxY},{op.MaxZ})");
        }
    }

    private static string Need(string[] args, int i, string what)
    {
        if (args.Length <= i || string.IsNullOrWhiteSpace(args[i]))
        {
            Console.Error.WriteLine("缺少参数 " + what);
            PrintUsage();
            Environment.Exit(2);
        }
        return args[i];
    }
}

/// <summary>暴露给命令行的小工具。</summary>
internal static class SnapshotSyncPublic
{
    public static void ReadLevelDat(string worldDir, out int dataVersion, out string gameVersion)
    {
        dataVersion = 0;
        gameVersion = "";
        string path = Path.Combine(worldDir, "level.dat");
        if (!File.Exists(path)) return;
        LevelDat? ld = LevelDat.ReadFile(path);
        if (ld == null) return;
        dataVersion = ld.DataVersion;
        gameVersion = ld.VersionName ?? "";
    }
}
