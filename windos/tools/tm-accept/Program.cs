// 时光机真机验收入口：在真实存档副本上跑「拍快照 → 改世界 → end/diff → 只回滚建筑 → 读回 → undo」。
// 只用 WPF 版 TipCL（net48）里已移植的 TipCL.Core.Launcher.Rollback 引擎，不复制引擎代码。
// 用法见 PrintUsage()；windos/tools/tm-accept.ps1 是带默认路径的包装。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Sync;

namespace TipCL.TmAccept;

public static class Program
{
    private static int _pass;
    private static int _fail;
    private static readonly List<string> _failures = new List<string>();

    public static int Main(string[] rawArgs)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch (Exception) { }
        if (rawArgs.Length == 0 || rawArgs[0] == "-h" || rawArgs[0] == "--help")
        {
            PrintUsage();
            return rawArgs.Length == 0 ? 2 : 0;
        }
        Args args = Args.Parse(rawArgs.Skip(1).ToArray());
        try
        {
            switch (rawArgs[0])
            {
                case "run": return Run(args);
                case "probe": return Probe(args);
                default:
                    Console.Error.WriteLine("未知命令: " + rawArgs[0]);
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
        Console.WriteLine(@"TmAccept —— WPF 版时光机真机验收（不依赖界面）

  run   --save <worldDir> [--instance <dir>] [--world <name>] [--server <server.jar>]
        [--java <java.exe>] [--ground <y>] [--house <x,z>] [--farm <x,z>]
        在存档副本上跑完整链路并逐项断言；退出码 0 = 全过。

  probe --save <worldDir> [--instance <dir>] [--world <name>] [--cx0 0 --cz0 0 --cx1 8 --cz1 8 --ground -61]
        列出区块是否已生成、地面以上有没有方块（选建房/农田坐标用；不改任何文件）。

默认：--instance %USERPROFILE%\.capy\work\tm-accept，--world 取存档目录名，
      --server 取存档上级目录的 server.jar，--java 取 %LOCALAPPDATA%\TipCL\java\...\java.exe。
原存档只读：工具只读它做副本与指纹，副本在 --instance 下。");
    }

    // ---------------------------------------------------------------- probe

    private static int Probe(Args a)
    {
        string save = a.Require("save");
        string instance = a.Get("instance", Path.Combine(Home(), ".capy", "work", "tm-accept"));
        string world = a.Get("world", Name(save));
        string worldDir = Path.Combine(instance, "saves", world);
        if (!Directory.Exists(worldDir))
        {
            Console.Error.WriteLine("副本不存在: " + worldDir + "（先跑一次 run，或把 --save 指到副本上）");
            return 2;
        }
        int cx0 = a.Int("cx0", 0), cz0 = a.Int("cz0", 0), cx1 = a.Int("cx1", 8), cz1 = a.Int("cz1", 8);
        int ground = a.Int("ground", -61);
        SnapshotStore store = RollbackService.StoreFor(instance, world);
        BlockStateTable table = RollbackService.TableFor(store);
        using HeadWorld head = new HeadWorld(worldDir, table);
        Console.WriteLine($"区块扫描 {cx0}..{cx1} × {cz0}..{cz1}，y={ground}..{ground + 4}");
        Console.WriteLine("chunk  已生成  地面以上非空气块  地面方块");
        for (int cz = cz0; cz <= cz1; cz++)
        {
            for (int cx = cx0; cx <= cx1; cx++)
            {
                try
                {
                    int groundId = head.GetBlock(Dimensions.Overworld, cx * 16 + 8, ground, cz * 16 + 8);
                    int nonAir = 0;
                    for (int y = ground + 1; y <= ground + 4; y++)
                    {
                        for (int z = 0; z < 16; z++)
                        {
                            for (int x = 0; x < 16; x++)
                            {
                                if (!string.Equals(table.Get(head.GetBlock(Dimensions.Overworld, cx * 16 + x, y, cz * 16 + z)), "minecraft:air", StringComparison.Ordinal)) nonAir++;
                            }
                        }
                    }
                    Console.WriteLine($"{cx,4},{cz,-4}  yes     {nonAir,-17}  {table.Get(groundId)}");
                }
                catch (RollbackChunkMissingException)
                {
                    Console.WriteLine($"{cx,4},{cz,-4}  no");
                }
            }
        }
        return 0;
    }

    // ---------------------------------------------------------------- run

    private static int Run(Args a)
    {
        string save = Path.GetFullPath(a.Require("save"));
        string instance = Path.GetFullPath(a.Get("instance", Path.Combine(Home(), ".capy", "work", "tm-accept")));
        string world = a.Get("world", Name(save));
        string saveParent = Path.GetDirectoryName(save.TrimEnd('\\', '/')) ?? ".";
        string server = Path.GetFullPath(a.Get("server", Path.Combine(saveParent, "server.jar")));
        string java = Path.GetFullPath(a.Get("java", DefaultJava()));
        int ground = a.Int("ground", -61);
        int[] house = Csv(a.Get("house", "48,48"));
        int[] farm = Csv(a.Get("farm", "64,64"));

        string gameDir = instance;
        string savesDir = Path.Combine(gameDir, "saves");
        string worldDir = Path.Combine(savesDir, world);
        int hx = house[0], hz = house[1], fx = farm[0], fz = farm[1];

        Console.WriteLine("== 时光机真机验收（WPF/net48 Core） ==");
        Console.WriteLine("存档源  : " + save);
        Console.WriteLine("工作副本: " + worldDir);
        Console.WriteLine("服务端  : " + server);
        Console.WriteLine("Java    : " + java);
        Console.WriteLine("坐标    : 房子 (" + hx + "," + (ground + 1) + "," + hz + ")..(" + (hx + 4) + "," + (ground + 4) + "," + (hz + 4)
                          + ")  农田 (" + fx + "," + ground + "," + fz + ")..(" + (fx + 6) + "," + (ground + 1) + "," + (fz + 6) + ")");
        Console.WriteLine();

        Step(1, "把真实存档复制到工作目录（原档只读）");
        PrepareWorld(save, savesDir, world, server);
        string sourceBefore = Fingerprint(save);
        Console.WriteLine("  原档文件指纹 " + sourceBefore + "（" + CountFiles(save) + " 个文件）");

        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        BlockStateTable table = RollbackService.TableFor(store);
        Instance inst = new Instance("tm-accept");
        inst.name = "tm-accept";
        inst.path = gameDir;
        Console.WriteLine("  副本 DataVersion=" + DataVersion(worldDir));

        Step(2, "拍基线快照（BeginSession）");
        int worlds = RollbackService.BeginSession(inst, gameDir, (n, d, t) =>
        {
            if (d == t) Console.WriteLine($"  [{d}/{t}] {n}");
        });
        Check("BeginSession 拍到 1 个世界", worlds == 1, "worlds=" + worlds);

        string preHouse = ReadBlock(worldDir, table, hx + 2, ground + 1, hz + 2);
        string preFarmSoil = ReadBlock(worldDir, table, fx + 3, ground, fz + 3);
        string preFarmCrop = ReadBlock(worldDir, table, fx + 3, ground + 1, fz + 3);
        Console.WriteLine($"  改动前读回: 房子中心={preHouse}  农田土={preFarmSoil}  农田作物={preFarmCrop}");
        Check("房子位置改动前是空气", preHouse == "minecraft:air", preHouse);

        Step(3, "用真实服务端盖房子 + 开农田，然后停服");
        List<string> build = new List<string>
        {
            "gamerule random_tick_speed 0",
            "gamerule spawn_mobs false",
            $"fill {hx} {ground + 1} {hz} {hx + 4} {ground + 4} {hz + 4} minecraft:stone_bricks",
            $"fill {fx} {ground} {fz} {fx + 6} {ground} {fz + 6} minecraft:farmland",
            $"fill {fx} {ground + 1} {fz} {fx + 6} {ground + 1} {fz + 6} minecraft:wheat[age=7]",
            $"execute if block {hx + 2} {ground + 1} {hz + 2} minecraft:stone_bricks run say A_HOUSE_PRESENT",
            $"execute if block {fx + 3} {ground + 1} {fz + 3} minecraft:wheat run say A_FARM_PRESENT",
        };
        List<string> logA = RunServer(java, server, savesDir, build, 180);
        Check("服务端建好房子", HasSay(logA, "A_HOUSE_PRESENT"));
        Check("服务端建好农田", HasSay(logA, "A_FARM_PRESENT"));

        string postHouse = ReadBlock(worldDir, table, hx + 2, ground + 1, hz + 2);
        string postFarmSoil = ReadBlock(worldDir, table, fx + 3, ground, fz + 3);
        string postFarmCrop = ReadBlock(worldDir, table, fx + 3, ground + 1, fz + 3);
        Console.WriteLine($"  改动后读回: 房子中心={postHouse}  农田土={postFarmSoil}  农田作物={postFarmCrop}");
        Check("引擎读到石头房子", postHouse == "minecraft:stone_bricks", postHouse);
        Check("引擎读到耕地", postFarmSoil.StartsWith("minecraft:farmland", StringComparison.Ordinal), postFarmSoil);
        Check("引擎读到小麦", postFarmCrop.StartsWith("minecraft:wheat", StringComparison.Ordinal), postFarmCrop);

        Step(4, "退服后算会话（EndSession → diff → 聚类）");
        List<SessionRecord> sessions = RollbackService.EndSession(inst, gameDir, s => Console.WriteLine("  " + s));
        Check("EndSession 产出 1 个会话", sessions.Count == 1, "sessions=" + sessions.Count);
        if (sessions.Count == 0) return Finish();
        SessionRecord session = sessions[0];
        Console.WriteLine($"  会话 {session.Id}: 变化 {session.ChangeCount} / 自然 {session.NaturalCount} / 新生成区块 {session.NewChunkCount} / source={session.Source}");
        foreach (WorldOperation op in session.Operations)
        {
            Console.WriteLine($"  {op.Id}  {op.Name}  类别={op.Category}  {op.BlockCount} 块  放{op.Placed}/挖{op.Removed}  " +
                              $"bbox=({op.MinX},{op.MinY},{op.MinZ})-({op.MaxX},{op.MaxY},{op.MaxZ})");
        }
        Check("会话算完了", session.Analyzed, session.Note);
        Check("检测到方块变化", session.ChangeCount > 0, "ChangeCount=" + session.ChangeCount);

        List<WorldOperation> building = session.Operations.Where(o => o.Category == BlockCategory.Building).ToList();
        List<WorldOperation> farming = session.Operations.Where(o => o.Category == BlockCategory.Farming).ToList();
        Check("聚类出建筑类操作", building.Count == 1, "count=" + building.Count + " ids=" + Join(building.Select(o => o.Id)));
        Check("聚类出农业类操作", farming.Count == 1, "count=" + farming.Count + " ids=" + Join(farming.Select(o => o.Id)));
        if (building.Count == 0) return Finish();
        WorldOperation houseOp = building[0];
        WorldOperation farmOp = farming.Count > 0 ? farming[0] : null;
        Check("建筑操作覆盖房子", Covers(houseOp, hx + 2, ground + 2, hz + 2),
            $"bbox=({houseOp.MinX},{houseOp.MinY},{houseOp.MinZ})-({houseOp.MaxX},{houseOp.MaxY},{houseOp.MaxZ})");
        Check("建筑操作不碰农田", !Covers(houseOp, fx + 3, ground + 1, fz + 3), "");
        if (farmOp != null)
        {
            Check("农业操作覆盖农田", Covers(farmOp, fx + 3, ground, fz + 3),
                $"bbox=({farmOp.MinX},{farmOp.MinY},{farmOp.MinZ})-({farmOp.MaxX},{farmOp.MaxY},{farmOp.MaxZ})");
            Check("农业操作不碰房子", !Covers(farmOp, hx + 2, ground + 2, hz + 2), "");
        }

        Step(5, "只回滚建筑（Preview → Apply）");
        RollbackPlan plan = RollbackService.Preview(gameDir, world, new[] { houseOp.Id }, "skip", session.Id);
        Console.WriteLine($"  计划: 写入 {plan.Writes.Count} / 已是目标 {plan.AlreadyDone} / 冲突 {plan.ConflictCount} / 影响区块 {plan.AffectedChunks}");
        Check("计划有写入", plan.Writes.Count > 0, "writes=" + plan.Writes.Count);
        Check("计划无冲突", plan.ConflictCount == 0, "conflicts=" + plan.ConflictCount);
        RollbackApplyResult applied = RollbackService.Apply(inst, world, plan, null, s => Console.WriteLine("  " + s));
        Console.WriteLine($"  结果: 写回 {applied.BlocksWritten} 块 / 方块实体 {applied.BlockEntitiesWritten} / 区域 {applied.RegionsTouched} / Ok={applied.Ok}");
        foreach (string e in applied.Errors) Console.WriteLine("  错误: " + e);
        Check("回滚写回成功", applied.Ok && applied.BlocksWritten > 0, "blocks=" + applied.BlocksWritten);
        Check("登记了可撤销会话", applied.UndoSessionId.Length > 0, applied.UndoSessionId);

        Step(6, "读回验证：房子没了，农田没变");
        string rbHouse = ReadBlock(worldDir, table, hx + 2, ground + 1, hz + 2);
        string rbSoil = ReadBlock(worldDir, table, fx + 3, ground, fz + 3);
        string rbCrop = ReadBlock(worldDir, table, fx + 3, ground + 1, fz + 3);
        Console.WriteLine($"  回滚后读回: 房子中心={rbHouse}  农田土={rbSoil}  农田作物={rbCrop}");
        Check("房子回到改动前", rbHouse == preHouse, rbHouse + " vs " + preHouse);
        Check("农田土没变", rbSoil == postFarmSoil, rbSoil + " vs " + postFarmSoil);
        Check("农田作物没变", rbCrop == postFarmCrop, rbCrop + " vs " + postFarmCrop);

        Step(7, "让游戏自己确认写回的区块能读（服务端 execute if block）");
        List<string> logB = RunServer(java, server, savesDir, new List<string>
        {
            $"execute if block {hx + 2} {ground + 1} {hz + 2} minecraft:air run say B_HOUSE_GONE",
            $"execute if block {fx + 3} {ground + 1} {fz + 3} minecraft:wheat run say B_FARM_KEPT",
            $"execute if block {fx + 3} {ground} {fz + 3} minecraft:farmland run say B_FARMLAND_KEPT",
        }, 180);
        Check("游戏确认房子已消失", HasSay(logB, "B_HOUSE_GONE"));
        Check("游戏确认小麦还在", HasSay(logB, "B_FARM_KEPT"));
        Check("游戏确认耕地还在", HasSay(logB, "B_FARMLAND_KEPT"));

        Step(8, "undo：撤销这次回滚");
        SessionRecord undoSession = RollbackService.Session(gameDir, world, applied.UndoSessionId);
        Check("撤销会话读得出来", undoSession != null, applied.UndoSessionId);
        if (undoSession == null) return Finish();
        RollbackPlan undoPlan = RollbackService.Preview(gameDir, world, undoSession.Operations.Select(o => o.Id), "skip", undoSession.Id);
        Console.WriteLine($"  撤销计划: 写入 {undoPlan.Writes.Count} / 已是目标 {undoPlan.AlreadyDone} / 冲突 {undoPlan.ConflictCount}");
        Check("撤销计划有写入", undoPlan.Writes.Count > 0, "writes=" + undoPlan.Writes.Count);
        RollbackApplyResult undone = RollbackService.Apply(inst, world, undoPlan, null, s => Console.WriteLine("  " + s));
        Console.WriteLine($"  结果: 写回 {undone.BlocksWritten} 块 / Ok={undone.Ok}");
        foreach (string e in undone.Errors) Console.WriteLine("  错误: " + e);
        Check("撤销写回成功", undone.Ok && undone.BlocksWritten > 0, "blocks=" + undone.BlocksWritten);

        Step(9, "读回验证：房子回来了，农田仍没变");
        string ubHouse = ReadBlock(worldDir, table, hx + 2, ground + 1, hz + 2);
        string ubSoil = ReadBlock(worldDir, table, fx + 3, ground, fz + 3);
        string ubCrop = ReadBlock(worldDir, table, fx + 3, ground + 1, fz + 3);
        Console.WriteLine($"  撤销后读回: 房子中心={ubHouse}  农田土={ubSoil}  农田作物={ubCrop}");
        Check("房子恢复成石头", ubHouse == postHouse, ubHouse + " vs " + postHouse);
        Check("农田土始终没变", ubSoil == postFarmSoil, ubSoil + " vs " + postFarmSoil);
        Check("农田作物始终没变", ubCrop == postFarmCrop, ubCrop + " vs " + postFarmCrop);

        Step(10, "游戏再确认一次，并核对原档没被改动");
        List<string> logC = RunServer(java, server, savesDir, new List<string>
        {
            $"execute if block {hx + 2} {ground + 1} {hz + 2} minecraft:stone_bricks run say C_HOUSE_BACK",
            $"execute if block {fx + 3} {ground + 1} {fz + 3} minecraft:wheat run say C_FARM_KEPT",
        }, 180);
        Check("游戏确认房子回来了", HasSay(logC, "C_HOUSE_BACK"));
        Check("游戏确认农田仍在", HasSay(logC, "C_FARM_KEPT"));
        string sourceAfter = Fingerprint(save);
        Check("原存档一字未改", sourceBefore == sourceAfter, sourceAfter);

        return Finish();
    }

    // ---------------------------------------------------------------- helpers

    private static int Finish()
    {
        Console.WriteLine();
        Console.WriteLine($"==== 结果: {_pass} 通过 / {_fail} 失败 ====");
        foreach (string f in _failures) Console.WriteLine("  失败: " + f);
        return _fail == 0 ? 0 : 1;
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++;
        else { _fail++; _failures.Add(name); }
        Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name + (string.IsNullOrEmpty(detail) ? "" : "  (" + detail + ")"));
    }

    private static void Step(int n, string what)
    {
        Console.WriteLine();
        Console.WriteLine("-- [" + n + "] " + what);
    }

    private static bool Covers(WorldOperation op, int x, int y, int z)
        => x >= op.MinX && x <= op.MaxX && y >= op.MinY && y <= op.MaxY && z >= op.MinZ && z <= op.MaxZ;

    private static bool HasSay(List<string> log, string marker)
        => log.Any(l => l.IndexOf("] " + marker, StringComparison.Ordinal) >= 0);

    private static string Join(IEnumerable<string> xs) => string.Join(",", xs);

    private static string ReadBlock(string worldDir, BlockStateTable table, int x, int y, int z)
    {
        try
        {
            using (HeadWorld head = new HeadWorld(worldDir, table))
            {
                return table.Get(head.GetBlock(Dimensions.Overworld, x, y, z));
            }
        }
        catch (RollbackChunkMissingException)
        {
            return "<区块不存在>";
        }
    }

    private static int DataVersion(string worldDir)
    {
        try
        {
            string path = Path.Combine(worldDir, "level.dat");
            if (!File.Exists(path)) return 0;
            LevelDat ld = LevelDat.ReadFile(path);
            return ld == null ? 0 : ld.DataVersion;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static void PrepareWorld(string save, string savesDir, string world, string server)
    {
        string dst = Path.Combine(savesDir, world);
        if (Directory.Exists(dst)) Directory.Delete(dst, true);
        CopyDir(save, dst);
        foreach (string f in Directory.GetFiles(dst, "*", SearchOption.AllDirectories))
            File.SetAttributes(f, FileAttributes.Normal);
        string props = Path.Combine(Path.GetDirectoryName(save.TrimEnd('\\', '/')) ?? ".", "server.properties");
        if (File.Exists(props)) File.Copy(props, Path.Combine(savesDir, "server.properties"), true);
        File.WriteAllText(Path.Combine(savesDir, "eula.txt"), "eula=true\n");
        if (!File.Exists(server)) Console.WriteLine("  警告: 服务端 jar 不存在: " + server);
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, dir.Substring(src.Length).TrimStart('\\', '/')));
        foreach (string file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(dst, file.Substring(src.Length).TrimStart('\\', '/')), true);
    }

    private static string Fingerprint(string dir)
    {
        StringBuilder sb = new StringBuilder();
        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(f))
            {
                string rel = f.Substring(dir.Length).Replace('\\', '/');
                sb.Append(rel).Append('=').Append(BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "")).Append('\n');
            }
        }
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()))).Replace("-", "").Substring(0, 32);
    }

    private static int CountFiles(string dir)
        => Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;

    private static List<string> RunServer(string java, string jar, string cwd, List<string> commands, int timeoutSec)
    {
        List<string> lines = new List<string>();
        ProcessStartInfo psi = new ProcessStartInfo
        {
            FileName = java,
            Arguments = "-Xmx2G -Xms1G -jar \"" + jar + "\" nogui",
            WorkingDirectory = cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        using (Process p = Process.Start(psi))
        {
            ManualResetEventSlim ready = new ManualResetEventSlim(false);
            Thread stdout = new Thread(() =>
            {
                try
                {
                    string line;
                    while ((line = p.StandardOutput.ReadLine()) != null)
                    {
                        lock (lines) lines.Add(line);
                        if (line.IndexOf("Done (", StringComparison.Ordinal) >= 0) ready.Set();
                    }
                }
                catch (Exception) { }
                ready.Set();
            });
            Thread stderr = new Thread(() =>
            {
                try
                {
                    string line;
                    while ((line = p.StandardError.ReadLine()) != null)
                        lock (lines) lines.Add("[stderr] " + line);
                }
                catch (Exception) { }
            });
            stdout.IsBackground = true;
            stderr.IsBackground = true;
            stdout.Start();
            stderr.Start();

            bool up = ready.Wait(TimeSpan.FromSeconds(timeoutSec));
            if (up && !p.HasExited)
            {
                foreach (string c in commands)
                {
                    Console.WriteLine("  >>> " + c);
                    p.StandardInput.WriteLine(c);
                    p.StandardInput.Flush();
                    Thread.Sleep(1200);
                }
                Console.WriteLine("  >>> stop");
                p.StandardInput.WriteLine("stop");
                p.StandardInput.Flush();
                stdout.Join(TimeSpan.FromSeconds(120));
                p.WaitForExit(120000);
            }
            else
            {
                Console.WriteLine("  服务端没有起来（" + (up ? "进程已退出" : "超时") + "），原始日志如下：");
                try { p.Kill(); } catch (Exception) { }
                stdout.Join(TimeSpan.FromSeconds(10));
            }

            lock (lines)
            {
                List<string> shown = lines.Where(l => !l.StartsWith("Unpacking ", StringComparison.Ordinal)
                                                   && !l.StartsWith("[stderr]", StringComparison.Ordinal)).ToList();
                Console.WriteLine("  -- 服务端原始输出（" + shown.Count + " 行，已略去 Unpacking/jvm 警告）--");
                foreach (string l in shown) Console.WriteLine("  | " + l);
            }
        }
        return lines;
    }

    private static string Home()
        => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string DefaultJava()
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TipCL", "java", "java-runtime-epsilon-windows-x64", "bin", "java.exe");

    private static string Name(string path)
        => new DirectoryInfo(path.TrimEnd('\\', '/')).Name;

    private static int[] Csv(string text)
    {
        string[] parts = text.Split(',');
        if (parts.Length != 2) throw new ArgumentException("坐标应为 x,z: " + text);
        return new[] { int.Parse(parts[0].Trim()), int.Parse(parts[1].Trim()) };
    }

    private sealed class Args
    {
        private readonly Dictionary<string, string> _map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static Args Parse(string[] raw)
        {
            Args a = new Args();
            for (int i = 0; i < raw.Length; i++)
            {
                if (!raw[i].StartsWith("--", StringComparison.Ordinal)) continue;
                string key = raw[i].Substring(2);
                string value = i + 1 < raw.Length && !raw[i + 1].StartsWith("--", StringComparison.Ordinal)
                    ? raw[++i] : "true";
                a._map[key] = value;
            }
            return a;
        }

        public string Get(string key, string fallback)
            => _map.TryGetValue(key, out string v) ? v : fallback;

        public string Require(string key)
        {
            if (!_map.TryGetValue(key, out string v) || v.Length == 0)
                throw new ArgumentException("缺少参数 --" + key);
            return v;
        }

        public int Int(string key, int fallback)
            => _map.TryGetValue(key, out string v) ? int.Parse(v) : fallback;
    }
}
