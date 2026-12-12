// 对外门面（§4 RollbackService）：UI、AI 工具、MCP、命令行验收都只走这里。
// 启动前 BeginLaunch/BeginSession 拍基线；退出后 EndLaunch/EndSession 算 diff、过滤噪声、聚类成操作并落时间线。
//
// 并发与生命周期：
//   · 每个世界的「拍基线 / 整理时间线 / 分析 / 清理 / 回滚写回」都在 WorldLocks 下串行；启动时上一局还在整理就等它。
//   · 游戏退出的那一刻由启动流程同步 ReserveEnd 占住世界，后台 EndLaunch 接手（中间没有空档可以插队回滚 / 重启）。
//   · pending.json 里可以同时有多局未结束的会话（多开 / 启动器崩溃），按 launch 区分；
//     发现主人已不在的遗留条目先整理掉再拍新基线；整理成功后才删条目（中途崩溃下次还能接着整理）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Companion;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>一次游戏启动的时光机上下文（BeginLaunch 返回，EndLaunch 用它只整理这一局拍的基线）。</summary>
public sealed class TimeMachineLaunch
{
    public string Id = "";
    public string GameDir = "";
    public Instance? Instance;

    /// <summary>这一局拍了基线的世界目录。</summary>
    public List<string> WorldDirs = new List<string>();

    /// <summary>没拍成的世界与原因（启动日志醒目提示 / 界面 toast 用）。</summary>
    public List<KeyValuePair<string, string>> Failures = new List<KeyValuePair<string, string>>();

    /// <summary>其它要提醒用户的事（如「上次回滚未完成」）。</summary>
    public List<string> Warnings = new List<string>();

    /// <summary>启动前整理掉的遗留会话（上一局启动器崩溃 / 没来得及整理）。</summary>
    public List<SessionRecord> Recovered = new List<SessionRecord>();

    public int Worlds => WorldDirs.Count;
}

public sealed partial class RollbackService
{
    private const string PendingName = "pending.json";
    private const int MaxEndAttempts = 3;
    private const string RehashMarker = "timemachine-rehash";

    /// <summary>WorldLocks 的用途文案（界面会显示）。</summary>
    public static string PurposeEndSession => I18nCore.Tr("整理上一局的时间线");

    public static string PurposeBaseline => I18nCore.Tr("拍启动前基线");

    public static string PurposePrune => I18nCore.Tr("清理旧的时间线");

    public static string PurposeAnalyze => I18nCore.Tr("分析时间线");

    public static string TimeMachineRoot(string instanceDir) => Path.Combine(instanceDir, "backups", "timemachine");

    /// <summary>
    /// 按世界目录的真实路径定位时光机根：真实世界目录在 &lt;游戏目录&gt;/saves/&lt;世界&gt; 下时返回 &lt;游戏目录&gt;/backups/timemachine；
    /// 版本隔离时 versions/&lt;id&gt;/saves 是指向实例 saves 的 junction，结果就是实例目录下的那一个。
    /// 父目录不叫 saves 时：有 <paramref name="fallbackGameDir"/> 就用它，否则用世界目录的祖父目录。
    /// </summary>
    public static string TimeMachineRootForWorld(string worldDir, string? fallbackGameDir = null)
    {
        string real = WorldLocks.RealPath(worldDir ?? "");
        string? saves = Path.GetDirectoryName(real);
        if (!string.IsNullOrEmpty(saves) && string.Equals(Path.GetFileName(saves), "saves", StringComparison.OrdinalIgnoreCase))
        {
            string? game = Path.GetDirectoryName(saves);
            if (!string.IsNullOrEmpty(game)) return TimeMachineRoot(game!);
        }
        if (!string.IsNullOrEmpty(fallbackGameDir)) return TimeMachineRoot(fallbackGameDir!);
        string? grand = string.IsNullOrEmpty(saves) ? null : Path.GetDirectoryName(saves);
        return TimeMachineRoot(string.IsNullOrEmpty(grand) ? real : grand!);
    }

    public static bool Enabled => RollbackOptions.FromConfig().Enabled;

    public static List<string> ListWorlds(string gameDir)
    {
        List<string> list = new List<string>();
        string saves = Path.Combine(gameDir, "saves");
        if (!Directory.Exists(saves)) return list;
        foreach (string dir in Directory.EnumerateDirectories(saves))
        {
            if (File.Exists(Path.Combine(dir, "level.dat"))) list.Add(Path.GetFileName(dir));
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static SnapshotStore StoreFor(string gameDir, string worldName)
        => new SnapshotStore(gameDir, worldName, Path.Combine(gameDir, "saves", worldName));

    /// <summary>
    /// 方块状态表（时间线里存的是它的 id，跨进程要靠 states.idx 保持一致）。
    /// 同一个仓库进程内始终是同一个实例（BlockStateTable.Load 缓存）。顺带设成 Shared 兜底，但调用方应显式传表。
    /// </summary>
    public static Anvil.BlockStateTable TableFor(SnapshotStore store)
    {
        Anvil.BlockStateTable table = Anvil.BlockStateTable.Load(store.StatesPath);
        Anvil.BlockStateTable.UseShared(table);
        return table;
    }

    /// <summary>快照 id：前缀-年月日-时分秒-毫秒-随机（同一秒两次拍、不同世界都不撞）。</summary>
    public static string NewSnapshotId(string prefix)
        => prefix + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);

    internal static string NewSessionId()
        => "s" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);

    /// <summary>快照 diff 来源的会话 id 只到秒（SnapshotDiffSource 生成）：补上毫秒与随机后缀，跨世界也不撞。旧数据的 id 原样保留。</summary>
    private static void MakeSessionIdUnique(SessionRecord session)
    {
        string old = session.Id ?? "";
        string fresh = (old.Length > 0 ? old : DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture))
            + "-" + DateTime.Now.ToString("fff", CultureInfo.InvariantCulture) + Guid.NewGuid().ToString("N").Substring(0, 4);
        session.Id = fresh;
        foreach (WorldOperation op in session.Operations.Concat(session.Unrecorded))
        {
            if (op.SessionId == old) op.SessionId = fresh;
        }
    }

    /// <summary>往会话备注后面追加一句（空串不加，已有同样的不重复加）。</summary>
    private static void AppendNote(SessionRecord session, string? note)
    {
        if (string.IsNullOrEmpty(note)) return;
        string cur = session.Note ?? "";
        if (cur.IndexOf(note!, StringComparison.Ordinal) >= 0) return;
        session.Note = cur.Length == 0 ? note! : cur + "; " + note;
    }

    /// <summary>去掉来源选择原因里的「不允许强制覆盖」机读标记（只对日志来源的会话有意义，RC-14）。</summary>
    internal static string WithoutNoForce(string? reason)
    {
        string s = reason ?? "";
        int i = s.IndexOf(SourceSelector.NoForceNote, StringComparison.Ordinal);
        if (i < 0) return s;
        s = s.Replace(SourceSelector.NoForceNote, "");
        // 标记前后的分隔符一起收拾掉：「…；」「（…；）」
        s = s.Replace("；）", "）").Replace("；；", "；").Replace("（）", "");
        return s.TrimEnd('；', ';', ' ', '，');
    }

    /// <summary>
    /// 这个会话的变化能不能被 force 覆盖冲突：只有日志来源的会话看 <see cref="SourceSelector.ForceAllowed(SessionRecord)"/>；
    /// 快照来源（含日志不可用退回快照的）Before 来自快照，总是允许（RC-14：旧数据备注里残留的标记不再误伤）。
    /// </summary>
    internal static bool ForceAllowedFor(SessionRecord session)
        => session == null || session.Source != SourceKind.CompanionLog || SourceSelector.ForceAllowed(session);

    // ————— pending.json：未结束的会话 —————

    private sealed class PendingWorld
    {
        public string World = "";
        public string WorldPath = "";
        public string SnapshotId = "";
        public long StartedAt;
        public string WorldId = "";
        public string SessionId = "";
        public bool Companion;
        public string Launch = "";
        public int Pid;
        public long PidStart;
        public int Attempts;

        /// <summary>启动参数拼装时传给模组的 launch 令牌（companion-launch.json，拍基线时读下来钉住，下一次启动会覆盖那个文件）。</summary>
        public string LaunchToken = "";

        /// <summary>没注入伴生模组的原因（同上）。</summary>
        public string CompanionReason = "";

        public PyDict ToJson() => PyDict.Of("world", World, "world_path", WorldPath, "snapshot", SnapshotId,
            "started", StartedAt, "world_id", WorldId, "session", SessionId, "companion", Companion,
            "launch", Launch, "pid", (long)Pid, "pid_start", PidStart, "attempts", (long)Attempts,
            "launch_token", LaunchToken, "companion_reason", CompanionReason);

        public static PendingWorld FromJson(PyDict wd) => new PendingWorld
        {
            World = Py.Str(Py.Or(wd.Get("world"), "")),
            WorldPath = Py.Str(Py.Or(wd.Get("world_path"), "")),
            SnapshotId = Py.Str(Py.Or(wd.Get("snapshot"), "")),
            StartedAt = (long)Py.Int(Py.Or(wd.Get("started"), 0L)),
            WorldId = Py.Str(Py.Or(wd.Get("world_id"), "")),
            SessionId = Py.Str(Py.Or(wd.Get("session"), "")),
            Companion = Py.Truthy(wd.Get("companion")),
            Launch = Py.Str(Py.Or(wd.Get("launch"), "")),
            Pid = (int)Py.Int(Py.Or(wd.Get("pid"), 0L)),
            PidStart = Py.Int(Py.Or(wd.Get("pid_start"), 0L)),
            Attempts = (int)Py.Int(Py.Or(wd.Get("attempts"), 0L)),
            LaunchToken = Py.Str(Py.Or(wd.Get("launch_token"), "")),
            CompanionReason = Py.Str(Py.Or(wd.Get("companion_reason"), "")),
        };

        public bool Same(PendingWorld o) => o.Launch == Launch && o.World == World && o.SnapshotId == SnapshotId;
    }

    private static readonly object _pendingLock = new object();
    private static readonly HashSet<string> _activeLaunches = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// pending.json 的位置（RC-06）：按 &lt;游戏目录&gt;/saves 的真实路径定位的仓库根（与快照仓库同一套规则）。
    /// 版本隔离=mods 时 versions/&lt;id&gt;/saves 指向实例 saves，从哪个版本启动都写同一份 pending，
    /// 另一个版本启动时的清理就能看到这一局还在跑的基线，不会把它 GC 掉。
    /// </summary>
    private static string PendingPath(string gameDir) => Path.Combine(TimeMachineRoot(RealGameDir(gameDir)), PendingName);

    /// <summary>旧版按启动目录存的 pending.json（与新位置相同时返回 null）：读时一并读进来，写回时迁到新位置。</summary>
    private static string? LegacyPendingPath(string gameDir)
    {
        string legacy = Path.Combine(TimeMachineRoot(gameDir), PendingName);
        return SnapshotStore.SamePath(legacy, PendingPath(gameDir)) ? null : legacy;
    }

    /// <summary>&lt;游戏目录&gt;/saves 真实所在的游戏目录（saves 是指向别处 saves 的链接时取那边的父目录）。</summary>
    internal static string RealGameDir(string gameDir)
    {
        try
        {
            string realSaves = WorldLocks.RealPath(Path.Combine(gameDir ?? "", "saves"));
            if (string.Equals(Path.GetFileName(realSaves), "saves", StringComparison.OrdinalIgnoreCase))
            {
                string? parent = Path.GetDirectoryName(realSaves);
                if (!string.IsNullOrEmpty(parent)) return parent!;
            }
        }
        catch (Exception)
        {
        }
        return gameDir ?? "";
    }

    private static List<PendingWorld> ReadPendingLocked(string gameDir)
    {
        List<PendingWorld> list = ReadPendingFile(PendingPath(gameDir));
        string? legacy = LegacyPendingPath(gameDir);
        if (legacy != null)
        {
            foreach (PendingWorld p in ReadPendingFile(legacy))
            {
                if (!list.Any(x => x.Same(p))) list.Add(p);
            }
        }
        return list;
    }

    private static List<PendingWorld> ReadPendingFile(string path)
    {
        List<PendingWorld> list = new List<PendingWorld>();
        if (!File.Exists(path)) return list;
        SaveSafety.RejectLink(path);
        if (new FileInfo(path).Length > 8 * 1024 * 1024)
            throw new InvalidDataException("Pending timeline data is too large.");
        object? raw = Utils.ReadJson(path);
        // A damaged list is not an empty list. Keep its bytes and every possible baseline
        // intact: callers either skip pruning or skip this optional capture, not game launch.
        if (raw is not PyDict d || d.Get("worlds") is not IEnumerable<object> worlds)
            throw new InvalidDataException("Invalid pending timeline data.");
        foreach (object o in worlds)
        {
            if (o is not PyDict wd) throw new InvalidDataException("Invalid pending timeline record.");
            PendingWorld p = PendingWorld.FromJson(wd);
            if (SaveManager.ValidateFolderName(p.World).Length != 0 || !SnapshotStore.IsSafeId(p.SnapshotId) ||
                (p.SessionId.Length != 0 && !SnapshotStore.IsSafeId(p.SessionId)))
                throw new InvalidDataException("Invalid pending timeline entry.");
            list.Add(p);
        }
        return list;
    }

    private static void WritePendingLocked(string gameDir, List<PendingWorld> list)
    {
        string path = PendingPath(gameDir);
        if (list.Count == 0)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
        }
        else
        {
            List<object> arr = list.Select(p => (object)p.ToJson()).ToList();
            long started = list.Max(p => p.StartedAt);
            Utils.WriteJson(path, PyDict.Of("started", started, "worlds", arr));
        }
        // 旧位置的条目已经合并进 list、写到新位置了：删掉旧文件（删不掉也无妨，读时按 Same 去重）
        string? legacy = LegacyPendingPath(gameDir);
        if (legacy != null)
        {
            try { if (File.Exists(legacy)) File.Delete(legacy); } catch (Exception) { }
        }
    }

    private static void MutatePending(string gameDir, Action<List<PendingWorld>> mutate)
    {
        lock (_pendingLock)
        {
            List<PendingWorld> list = ReadPendingLocked(gameDir);
            mutate(list);
            WritePendingLocked(gameDir, list);
        }
    }

    private static List<PendingWorld> SnapshotPending(string gameDir)
    {
        lock (_pendingLock)
        {
            return ReadPendingLocked(gameDir);
        }
    }

    /// <summary>这条 pending 的主人还在（本进程里仍在运行的那一局，或另一个还活着的启动器进程）。</summary>
    private static bool IsOwnerAlive(PendingWorld p)
    {
        lock (_pendingLock)
        {
            if (p.Launch.Length > 0 && _activeLaunches.Contains(p.Launch)) return true;
        }
        if (p.Pid <= 0) return false; // 旧格式：没有主人信息
        if (p.Pid == WorldLocks.CurrentPid && (p.PidStart == 0 || WorldLocks.CurrentStartTicks == 0
                || Math.Abs(p.PidStart - WorldLocks.CurrentStartTicks) < TimeSpan.TicksPerSecond * 2))
        {
            return false; // 本进程的、但不在运行的局里（EndSession 没跑 / 失败了）
        }
        return WorldLocks.IsProcessAlive(p.Pid, p.PidStart);
    }

    /// <summary>重写世界目录后（覆盖还原等）调用：下一次拍基线不复用 size+mtime，全部重算哈希。</summary>
    public static void MarkNeedsRehash(string worldDir)
    {
        try
        {
            string dir = Path.Combine(worldDir, "tipcl");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, RehashMarker), DateTime.UtcNow.ToString("o"));
        }
        catch (Exception)
        {
        }
    }

    /// <summary>engine 的 Apply 在写回前登记的意图文件里的 before 快照（没有返回空串）。</summary>
    private static string ApplyIntentBefore(SnapshotStore store, out bool exists)
    {
        exists = false;
        foreach (string root in store.ReadRoots)
        {
            string path = Path.Combine(root, "apply-intent.json");
            if (!File.Exists(path)) continue;
            exists = true;
            try
            {
                if (Utils.ReadJson(path) is PyDict d) return Py.Str(Py.Or(d.Get("before"), ""));
            }
            catch (Exception)
            {
            }
            return "";
        }
        return "";
    }

    // ————— 启动 —————

    /// <summary>
    /// 启动前：给每个世界拍一份基线。大存档第一次会慢（要复制整个 region），之后只复制变化的文件。返回拍了几个世界。
    /// 兼容入口：不登记「运行中」，配套 <see cref="EndSession(Instance, string, Action{string}, SourcePreference)"/>。
    /// 启动器挂接请用 <see cref="BeginLaunch"/> + <see cref="ReserveEnd"/> + <see cref="EndLaunch"/>。
    /// </summary>
    internal static int BeginSession(Instance instance, string gameDir, Action<string, long, long>? progress, string? linkedSession)
        => BeginLaunchCore(instance, gameDir, progress, null, null, false, null, linkedSession).Worlds;

    public static int BeginSession(Instance instance, string gameDir, Action<string, long, long>? progress = null)
        => BeginLaunchCore(instance, gameDir, progress, null, null, register: false, null).Worlds;

    /// <summary>
    /// 启动前（启动器挂接）：先整理主人已不在的遗留会话，再给每个世界拍基线；世界正忙（上一局还在整理 / 回滚进行中）时等它，
    /// 进度里显示「等待上一局时间线整理完成」。<paramref name="cancelled"/> 返回 true 时抛 <see cref="OperationCanceledException"/>。
    /// 总开关关闭时不拍基线，但仍然整理遗留会话并按保留策略清理。
    /// </summary>
    public static TimeMachineLaunch BeginLaunch(Instance instance, string gameDir, Action<string, long, long>? progress = null,
        Action<string>? log = null, Func<bool>? cancelled = null, RollbackOptions? options = null)
        => BeginLaunchCore(instance, gameDir, progress, log, cancelled, register: true, options);

    internal static TimeMachineLaunch BeginLaunchCore(Instance instance, string gameDir, Action<string, long, long>? progress,
        Action<string>? log, Func<bool>? cancelled, bool register, RollbackOptions? optionsOverride, string? linkedSession = null)
    {
        RollbackOptions options = optionsOverride ?? RollbackOptions.FromConfig();
        TimeMachineLaunch launch = new TimeMachineLaunch
        {
            Id = "L" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6),
            GameDir = gameDir,
            Instance = instance,
        };
        if (register)
        {
            lock (_pendingLock) _activeLaunches.Add(launch.Id);
        }
        try
        {
            // 1) 遗留会话：先整理（不覆盖、不丢）
            foreach (PendingWorld p in SnapshotPending(gameDir).Where(x => !IsOwnerAlive(x)).ToList())
            {
                ThrowIfCancelled(cancelled);
                try
                {
                    progress?.Invoke(PurposeEndSession + ": " + p.World, 0, 1);
                    SessionRecord? s = EndEntry(instance, gameDir, p, log, SourcePreference.Auto, options, crashed: true, progress, cancelled, leftover: true);
                    if (s != null) launch.Recovered.Add(s);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    log?.Invoke("[时光机] 整理遗留会话失败（下次再试）: " + p.World + ": " + ex.Message); // i18n:ignore(日志)
                }
            }
            if (!options.Enabled)
            {
                AbandonLaunch(launch);
                return launch;
            }

            // 2) 拍基线
            long startedAt = (long)Py.Time();
            // Only an actual journal proves that a companion was active. The
            // launcher never loads a JAR named in a mutable local index.
            foreach (string world in ListWorlds(gameDir))
            {
                ThrowIfCancelled(cancelled);
                string worldDir = SaveSafety.Child(Path.Combine(gameDir, "saves"), world);
                try
                {
                    // 存档管理里关掉了这个世界的时光机（tipcl/timemachine.json enabled=false）：不拍基线
                    if (!SaveManager.IsTimeMachineEnabledFor(worldDir)) continue;
                    using IDisposable worldLock = AcquireWithWait(worldDir, PurposeBaseline, progress, cancelled);
                    // 先保证 world-id 存在（世界改名 / 复制都不丢时间线），再建按 id 的仓库。
                    string worldId = WorldId.Ensure(worldDir);
                    SnapshotStore store = StoreFor(gameDir, world);
                    _ = TableFor(store);
                    ApplyIntentBefore(store, out bool intent);
                    if (intent)
                    {
                        string warn = I18nCore.Tr("上次回滚未完成：{world}，回滚前的快照与备份已保留，请在时光机里检查").Replace("{world}", world);
                        launch.Warnings.Add(warn);
                        log?.Invoke("[时光机] " + warn); // i18n:ignore(日志前缀)
                    }
                    string rehashPath = Path.Combine(worldDir, "tipcl", RehashMarker);
                    bool rehash = File.Exists(rehashPath);
                    SnapshotManifest? previous = rehash ? null : store.Latest();
                    string? space = SpaceProblem(store, worldDir, previous);
                    if (space != null)
                    {
                        launch.Failures.Add(new KeyValuePair<string, string>(world, space));
                        log?.Invoke("[时光机] " + world + ": " + space); // i18n:ignore(日志前缀)
                        continue;
                    }
                    string id = NewSnapshotId("base");
                    store.TakeSnapshot(store.WorldPath, id, previous, progress, forceRehash: rehash);
                    PendingWorld entry = new PendingWorld
                    {
                        World = world,
                        WorldPath = store.WorldPath,
                        SnapshotId = id,
                        StartedAt = startedAt,
                        WorldId = worldId,
                        SessionId = linkedSession ?? NewSessionId(),
                        Launch = launch.Id,
                        Pid = WorldLocks.CurrentPid,
                        PidStart = WorldLocks.CurrentStartTicks,
                        Companion = linkedSession != null,
                        LaunchToken = "",
                        CompanionReason = "",
                    };
                    MutatePending(gameDir, list => list.Add(entry));
                    launch.WorldDirs.Add(worldDir);
                    if (rehash)
                    {
                        try { File.Delete(rehashPath); } catch (Exception) { }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // 单个世界坏了不该挡住启动，但要说出来
                    launch.Failures.Add(new KeyValuePair<string, string>(world, ex.Message));
                    log?.Invoke("[时光机] 拍基线失败: " + world + ": " + ex.Message); // i18n:ignore(日志)
                }
            }
            PruneOldSessions(gameDir, options);
            if (launch.Worlds == 0) AbandonLaunch(launch);
            return launch;
        }
        catch (OperationCanceledException)
        {
            // 取消启动：这一局登记的 pending 没有意义了
            DiscardLaunch(launch);
            throw;
        }
        catch { AbandonLaunch(launch); throw; }
    }

    private static void ThrowIfCancelled(Func<bool>? cancelled)
    {
        if (cancelled != null && cancelled()) throw new OperationCanceledException();
    }

    /// <summary>放弃一局（启动取消 / 游戏没起来）：删掉它的 pending，不整理。</summary>
    public static void DiscardLaunch(TimeMachineLaunch launch)
    {
        if (launch == null) return;
        try
        {
            MutatePending(launch.GameDir, list => list.RemoveAll(p => p.Launch == launch.Id));
        }
        catch (Exception)
        {
        }
        lock (_pendingLock) _activeLaunches.Remove(launch.Id);
        launch.WorldDirs.Clear();
    }

    /// <summary>
    /// 启动流程在游戏起来之后、等待退出之前出错（插件钩子、读输出线程……，RC-19）：这一局不再当成「仍在运行」，
    /// 但基线与 pending 都保留 —— 下次启动按遗留会话补整理（世界还被游戏占着就继续留着）。
    /// </summary>
    public static void AbandonLaunch(TimeMachineLaunch launch)
    {
        if (launch == null) return;
        lock (_pendingLock) _activeLaunches.Remove(launch.Id);
    }

    /// <summary>剩余空间预检：这次要复制进仓库的字节数 + 512MB 余量放不下时返回原因（不要把磁盘填满让游戏自己存不了档）。</summary>
    private static string? SpaceProblem(SnapshotStore store, string worldDir, SnapshotManifest? previous)
    {
        try
        {
            long need = store.EstimateCopyBytes(worldDir, previous);
            if (need <= 0) return null;
            string? root = Path.GetPathRoot(Path.GetFullPath(store.Root));
            if (string.IsNullOrEmpty(root) || root!.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            long free = new DriveInfo(root).AvailableFreeSpace;
            const long margin = 512L * 1024 * 1024;
            if (free >= need + margin) return null;
            return I18nCore.Tr("磁盘空间不足，本次跳过时光机基线（需要约 {need} MB，剩余 {free} MB）")
                .Replace("{need}", ((need + margin) / (1024 * 1024)).ToString(CultureInfo.InvariantCulture))
                .Replace("{free}", (free / (1024 * 1024)).ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>拿世界锁；忙的话在进度里说明在等什么，每 0.5 秒看一次是否取消。</summary>
    private static IDisposable AcquireWithWait(string worldDir, string purpose, Action<string, long, long>? progress, Func<bool>? cancelled)
    {
        if (WorldLocks.TryAcquire(worldDir, purpose, TimeSpan.Zero, out IDisposable? handle) && handle != null) return handle;
        string busy = WorldLocks.BusyPurpose(worldDir);
        string msg = busy.Length == 0 || busy == PurposeEndSession
            ? I18nCore.Tr("等待上一局时间线整理完成")
            : I18nCore.Tr("等待「{purpose}」完成").Replace("{purpose}", busy);
        progress?.Invoke(msg, 0, 1);
        while (true)
        {
            ThrowIfCancelled(cancelled);
            if (WorldLocks.TryAcquire(worldDir, purpose, TimeSpan.FromMilliseconds(500), out handle) && handle != null) return handle;
        }
    }

    // ————— 退出 —————

    /// <summary>
    /// 游戏刚退出、还没切到后台线程时同步调用：尽力立刻占住这一局的所有世界（不等待，占不到的由 EndLaunch 自己去等），
    /// 这样「游戏已退出」事件一发出，界面查忙碌就是「整理上一局的时间线」，回滚 / 重启都会等。返回值交给 EndLaunch。
    /// </summary>
    public static IDisposable ReserveEnd(TimeMachineLaunch launch)
    {
        List<IDisposable> held = new List<IDisposable>();
        if (launch != null)
        {
            foreach (string worldDir in launch.WorldDirs)
            {
                try
                {
                    if (WorldLocks.TryAcquire(worldDir, PurposeEndSession, TimeSpan.Zero, out IDisposable? h) && h != null)
                    {
                        // RC-08：占住后转成「已预留、无主」：在 EndLaunch Adopt 之前，本线程（插件钩子 / 线程池复用）
                        // 再 Acquire 不再被当成重入放行，只有接手方能认领。
                        WorldLocks.Detach(h);
                        held.Add(h);
                    }
                }
                catch (Exception)
                {
                }
            }
        }
        return WorldLocks.Combine(held);
    }

    /// <summary>
    /// 退出后（启动器挂接，后台线程）：只整理 <paramref name="launch"/> 这一局拍的基线。<paramref name="reservation"/> 是 ReserveEnd 的返回值（转到本线程、整理完释放）。
    /// <paramref name="crashed"/>：本局异常退出（崩溃 / 被杀），会话会被固定保留。
    /// </summary>
    public static List<SessionRecord> EndLaunch(TimeMachineLaunch launch, Action<string>? log = null,
        SourcePreference source = SourcePreference.Auto, IDisposable? reservation = null, bool crashed = false)
    {
        List<SessionRecord> result = new List<SessionRecord>();
        try
        {
            WorldLocks.Adopt(reservation);
            if (launch == null) return result;
            RollbackOptions options = RollbackOptions.FromConfig();
            foreach (PendingWorld p in SnapshotPending(launch.GameDir).Where(x => x.Launch == launch.Id).ToList())
            {
                try
                {
                    SessionRecord? s = EndEntry(launch.Instance, launch.GameDir, p, log, source, options, crashed, null, null);
                    if (s != null) result.Add(s);
                }
                catch (Exception ex)
                {
                    log?.Invoke("时光机: 分析 " + p.World + " 失败（下次启动会再试）: " + ex.Message); // i18n:ignore(日志)
                }
            }
        }
        finally
        {
            try { reservation?.Dispose(); } catch (Exception) { }
            if (launch != null)
            {
                lock (_pendingLock) _activeLaunches.Remove(launch.Id);
            }
        }
        return result;
    }

    /// <summary>
    /// 退出后（兼容入口）：整理这个游戏目录里所有「主人已不在」的未结束会话（不碰本进程里仍在运行的局、不碰其它活着的启动器）。
    /// 拍 Head 快照，按 SourceSelector 选来源（auto：有可用日志用日志，否则快照），日志来源再对账，最后落时间线。
    /// </summary>
    public static List<SessionRecord> EndSession(Instance instance, string gameDir, Action<string>? log = null,
        SourcePreference source = SourcePreference.Auto)
    {
        List<SessionRecord> result = new List<SessionRecord>();
        RollbackOptions options = RollbackOptions.FromConfig();
        foreach (PendingWorld p in SnapshotPending(gameDir).Where(x => !IsOwnerAlive(x)).ToList())
        {
            try
            {
                SessionRecord? s = EndEntry(instance, gameDir, p, log, source, options, crashed: false, null, null, leftover: true);
                if (s != null) result.Add(s);
            }
            catch (Exception ex)
            {
                log?.Invoke("时光机: 分析 " + p.World + " 失败: " + ex.Message); // i18n:ignore(日志)
            }
        }
        return result;
    }

    /// <summary>
    /// 整理一条 pending：拍 Head → 分析 → 落时间线 → 成功后才删 pending。
    /// 已经整理过（崩溃在删 pending 之前）就只删 pending；连续失败 <see cref="MaxEndAttempts"/> 次放弃（不能每次启动都卡在它上面）。
    /// 异常向外抛（pending 保留，下次再试）。
    /// </summary>
    private static SessionRecord? EndEntry(Instance? instance, string gameDir, PendingWorld p, Action<string>? log,
        SourcePreference source, RollbackOptions options, bool crashed, Action<string, long, long>? progress, Func<bool>? cancelled,
        bool leftover = false)
    {
        string world = p.World;
        string worldDir = SaveSafety.Child(Path.Combine(gameDir, "saves"), world);
        if (!Directory.Exists(worldDir))
        {
            MutatePending(gameDir, list => list.RemoveAll(x => x.Same(p)));
            return null; // 世界已被删除 / 改名
        }
        using IDisposable worldLock = AcquireWithWait(worldDir, PurposeEndSession, progress, cancelled);
        SnapshotStore store = StoreFor(gameDir, world);
        SessionRecord? done = TimelineStore.LoadSessions(store).FirstOrDefault(s => !s.IsRollback && s.SnapshotId == p.SnapshotId);
        if (done != null)
        {
            MutatePending(gameDir, list => list.RemoveAll(x => x.Same(p)));
            return done;
        }
        // RC-12：补整理遗留会话（主人已不在）时世界可能还开着 —— 启动器崩溃了但游戏还在跑。
        // 这时拍 Head / 算 diff 会读到写到一半的 region，还会把记录删掉：留着下次再整理（不计失败次数）。
        if (leftover && WorldInUse.Check(worldDir, null, out string busyWhy))
        {
            log?.Invoke("时光机: " + world + " 仍被占用（" + busyWhy + "），遗留会话留到下次再整理"); // i18n:ignore(日志)
            return null;
        }
        if (p.Attempts >= MaxEndAttempts)
        {
            log?.Invoke("时光机: " + world + " 的会话连续 " + p.Attempts + " 次整理失败，放弃（基线快照保留到下次清理）"); // i18n:ignore(日志)
            MutatePending(gameDir, list => list.RemoveAll(x => x.Same(p)));
            return null;
        }
        MutatePending(gameDir, list =>
        {
            foreach (PendingWorld x in list)
            {
                if (x.Same(p)) x.Attempts++;
            }
        });

        string worldId = p.WorldId.Length > 0 ? p.WorldId : WorldId.Ensure(worldDir);
        _ = TableFor(store);
        // 混合方案 §4：退出时也拍 Head，对账和事后切来源都靠它。
        string headId = "";
        try
        {
            SnapshotManifest head = store.TakeSnapshot(store.WorldPath, NewSnapshotId("head"), store.Latest());
            headId = head.Id;
        }
        catch (Exception ex)
        {
            log?.Invoke("时光机: 拍 Head 快照失败: " + ex.Message); // i18n:ignore(日志)
        }

        bool companion = p.Companion;
        if (!companion)
        {
            // 启动挂接没记注入标记时，以「本次会话有日志」为准（模组在跑就是证据）。
            companion = JournalReader.HasJournal(JournalReader.JournalDir(worldDir), p.SessionId);
        }
        SessionStub stub = new SessionStub
        {
            SessionId = p.SessionId,
            WorldId = worldId,
            WorldName = world,
            WorldPath = worldDir,
            StartMs = p.StartedAt,
            BaseSnapshot = p.SnapshotId,
            HeadSnapshot = headId,
            LaunchToken = p.LaunchToken,
            CompanionInjected = companion,
            CompanionReason = companion ? "" : p.CompanionReason.Length > 0 ? p.CompanionReason : I18nCore.Tr("没有伴生模组日志"),
        };
        SessionRecord? session = AnalyzeWithSource(gameDir, world, p.SnapshotId, p.StartedAt, log, options, source, stub, crashed: crashed);
        MutatePending(gameDir, list => list.RemoveAll(x => x.Same(p)));
        return session;
    }

    /// <summary>算一个世界的会话（快照 diff → 噪声过滤 → 聚类 → 命名 → 落盘）。行为与旧版一致。</summary>
    public static SessionRecord? Analyze(string gameDir, string world, string snapshotId, long startedAt,
        Action<string>? log, RollbackOptions? options = null)
    {
        options ??= RollbackOptions.FromConfig();
        string worldDir = SaveSafety.Child(Path.Combine(gameDir, "saves"), world);
        using IDisposable worldLock = WorldLocks.Acquire(worldDir, PurposeAnalyze);
        SnapshotStore store = StoreFor(gameDir, world);
        _ = TableFor(store);
        SnapshotManifest? manifest = store.LoadManifest(snapshotId);
        if (manifest == null) return null;
        SessionRecord? session = SnapshotDiffSource.BuildSession(store, world, manifest, startedAt, log, options);
        if (session == null) return null;
        MakeSessionIdUnique(session);
        TimelineStore.SaveFull(store, session);
        return session;
    }


    /// <summary>
    /// 按来源选择（§5）算一个会话：auto 时日志优先、不可用退回快照；
    /// 日志来源会再做一次对账（§6），未记录的变化放进 Unrecorded。
    /// </summary>
    public static SessionRecord? AnalyzeWithSource(string gameDir, string world, string snapshotId, long startedAt,
        Action<string>? log, RollbackOptions? options = null, SourcePreference preference = SourcePreference.Auto,
        SessionStub? stub = null, string? headSnapshotId = null, bool crashed = false)
    {
        options ??= RollbackOptions.FromConfig();
        string worldDir = SaveSafety.Child(Path.Combine(gameDir, "saves"), world);
        using IDisposable worldLock = WorldLocks.Acquire(worldDir, PurposeAnalyze);
        string worldId = WorldId.TryRead(worldDir) ?? "";
        stub ??= new SessionStub

        {
            WorldName = world,
            WorldPath = worldDir,
            WorldId = worldId,
            StartMs = startedAt,
            BaseSnapshot = snapshotId,
            HeadSnapshot = headSnapshotId ?? "",
        };
        if (string.IsNullOrEmpty(stub.WorldId)) stub.WorldId = worldId;
        if (string.IsNullOrEmpty(stub.WorldPath)) stub.WorldPath = worldDir;
        if (string.IsNullOrEmpty(stub.WorldName)) stub.WorldName = world;
        if (stub.StartMs <= 0) stub.StartMs = startedAt;
        if (string.IsNullOrEmpty(stub.HeadSnapshot) && !string.IsNullOrEmpty(headSnapshotId)) stub.HeadSnapshot = headSnapshotId!;

        WorldRef worldRef = new WorldRef
        {
            GameDir = gameDir,
            WorldName = world,
            WorldPath = stub.WorldPath,
            WorldId = stub.WorldId,
        };
        SnapshotStore store = StoreFor(gameDir, world);
        Anvil.BlockStateTable table = TableFor(store);

        SourceSelection selection = SourceSelector.Select(worldRef, stub, preference, table);
        log?.Invoke("时光机: " + world + " 来源=" + selection.Source + " 状态=" + selection.Health + "（" + selection.Reason + "）");

        SessionRecord? session = null;
        if (selection.UseCompanion)
            session = CompanionLogSource.BuildSession(worldRef, stub, table, null, null, default, log);
        SourceKind chosen = SourceKind.SnapshotDiff;
        SessionHealth health = SessionHealth.Unverified;
        bool external = selection.External;
        if (session != null)
        {
            chosen = SourceKind.CompanionLog;
            health = selection.Health;
        }
        else
        {
            SnapshotManifest? manifest = store.LoadManifest(snapshotId);
            if (manifest == null) return null;
            session = SnapshotDiffSource.BuildSession(store, world, manifest, startedAt, log, options);
            if (session == null) return null;
            MakeSessionIdUnique(session);
            if (selection.UseCompanion)
            {
                log?.Invoke("时光机: 日志不可用，本次退回快照识别");
                AppendNote(session, I18nCore.Tr("日志不可用，退回快照识别：{reason}").Replace("{reason}", WithoutNoForce(selection.Reason)));
            }
            else if (selection.Journal != null || stub.CompanionInjected)
            {
                // 有日志 / 注入了模组却选了快照（模组报错、版本不认识、找不到本次的日志……）：原因写进备注给界面看
                // RC-14：去掉「不允许强制覆盖」标记 —— 退回快照的会话 Before 来自快照，可以 force。
                AppendNote(session, WithoutNoForce(selection.Reason));
            }
            external = false;
        }

        session.Source = chosen;
        session.Health = health;
        session.External = external;
        session.HeadSnapshotId = stub.HeadSnapshot ?? "";
        if (crashed) session.Crashed = true;
        if (string.IsNullOrEmpty(session.WorldId)) session.WorldId = stub.WorldId;
        if (chosen == SourceKind.CompanionLog)
        {
            // 用到的模组会话（清理过期会话时一并删它们的日志段，只删确定属于本会话的）
            List<string> parts = selection.Journal?.Parts ?? new List<string>();
            if (parts.Count == 0)
            {
                try { parts = SourceSelector.LocateJournalSessions(worldRef, stub); } catch (Exception) { }
            }
            session.JournalSessions = parts.Where(JournalReader.IsSafeSessionId).Distinct(StringComparer.Ordinal).ToList();
        }

        if (chosen == SourceKind.CompanionLog)
        {
            SnapshotManifest? baseManifest = store.LoadManifest(snapshotId);
            if (baseManifest != null)
            {
                // 日志只记方块；实体与玩家数据仍然从快照 diff 补进来，单独成操作。
                try
                {
                    EntityDiffResult entityDiff = EntityDiff.Diff(baseManifest, store, store.WorldPath);
                    PlayerDataDiffResult playerDiff = PlayerDataDiff.Diff(baseManifest, store, store.WorldPath);
                    List<WorldOperation> extras = SnapshotDiffSource.BuildExtraOps(entityDiff, playerDiff, table, options, 0);
                    int n = 1;
                    foreach (WorldOperation op in extras) op.Id = session.Id + "#x" + n++;
                    session.Operations.AddRange(extras);
                    session.NaturalEntityChanges = entityDiff.Changes.Where(c => c.Natural).ToList();
                }
                catch (Exception ex)
                {
                    log?.Invoke("时光机: 实体/玩家数据比对失败（不影响日志切分）: " + ex.Message); // i18n:ignore(日志,不面向用户)
                }
                try
                {
                    ReconcileResult reconciled = Reconciler.Reconcile(session, store, baseManifest, store.WorldPath, table, options, log);
                    session.Unrecorded = reconciled.Unrecorded;
                    // RV-07：未记录的变化不能按操作回档，默认不勾选
                    foreach (WorldOperation op in session.Unrecorded) op.DefaultSelected = false;
                    // 完整日志对账后是 Reconciled；不完整日志保持 Incomplete（对账只是补差）。
                    if (session.Health == SessionHealth.Complete) session.Health = SessionHealth.Reconciled;
                    if (reconciled.Diagnostics.Count > 0)
                    {
                        string note = I18nCore.Tr("对账: {n} 处日志与快照不一致").Replace("{n}", reconciled.Diagnostics.Count.ToString());
                        session.Note = session.Note.Length == 0 ? note : session.Note + "; " + note;
                    }
                }
                catch (Exception ex)
                {
                    log?.Invoke("时光机: 对账失败（不影响日志切分）: " + ex.Message);
                }
            }
        }

        TimelineStore.SaveFull(store, session);
        return session;
    }

    public static List<SessionRecord> Sessions(string gameDir, string world)
        => TimelineStore.LoadSessions(StoreFor(gameDir, world));

    public static SessionRecord? Session(string gameDir, string world, string sessionId)
        => TimelineStore.LoadFull(StoreFor(gameDir, world), sessionId);

    /// <summary>
    /// 生成回滚计划（三方比对），不写盘。
    /// <paramref name="sessionId"/> 非空时只在该会话里找操作。为空时：每个 id 只在一个会话里出现才认；
    /// 快照来源每个会话都从 op-1 编起，同一个 id 出现在多个会话里时直接抛 <see cref="InvalidOperationException"/>，
    /// 不去猜（以前按时间倒序取第一个，会静默回滚错的会话）。跨会话请用 <see cref="PreviewSelection(string, string, IEnumerable{ValueTuple{string, string}}, string)"/>。
    /// 内部与 PreviewSelection 走同一套净变化合并。
    /// </summary>
    public static RollbackPlan Preview(string gameDir, string world, IEnumerable<string> operationIds, string conflictMode = "skip",
        string? sessionId = null)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, PurposeAnalyze);
        Anvil.BlockStateTable table = TableFor(store);
        List<SessionRecord> sessions = TimelineStore.LoadSessions(store);
        List<string> ids = (operationIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        List<(string SessionId, string OperationId)> pairs = new List<(string, string)>();
        if (!string.IsNullOrEmpty(sessionId))
        {
            foreach (string id in ids) pairs.Add((sessionId!, id));
        }
        else
        {
            foreach (string id in ids)
            {
                List<SessionRecord> hits = sessions
                    .Where(s => s.Operations.Any(o => o.Id == id) || s.Unrecorded.Any(o => o.Id == id))
                    .ToList();
                if (hits.Count > 1)
                {
                    throw new InvalidOperationException(
                        I18nCore.Tr("操作「{id}」在多个会话里都有（{sessions}），不知道回滚哪一个；请按会话指定")
                            .Replace("{id}", id)
                            .Replace("{sessions}", string.Join("、", hits.Select(s => s.Id).Take(5))));
                }
                if (hits.Count == 1) pairs.Add((hits[0].Id, id));
            }
        }
        RollbackPlan plan = PreviewCore(store, table, sessions, pairs, conflictMode, out _);
        plan.OperationIds = ids;
        return plan;
    }

    /// <summary>
    /// 跨会话预览：按 (会话 id, 操作 id) 选操作，一次算出一份计划。
    /// 所选变化先按位置合并成净变化（会话按开始时间从早到晚、同会话内按 Seq / TimeMs / 原始顺序；
    /// Before 取最早、After 取最晚，首尾相同的丢弃），再与 Head 三方比对。结果与参数顺序无关。
    /// 找不到的会话 / 操作跳过；<see cref="RollbackPlan.OperationIds"/> 是实际选中的「会话id#操作id」。
    /// </summary>
    public static RollbackPlan PreviewSelection(string gameDir, string world,
        IEnumerable<(string SessionId, string OperationId)> ops, string conflictMode = "skip")
        => PreviewSelection(gameDir, world, ops, conflictMode, out _);

    /// <summary>同上，另给出合并统计（<see cref="NetChangeSet.Overlaps"/> = 被多个所选操作改过、合并成一条的位置数）。</summary>
    public static RollbackPlan PreviewSelection(string gameDir, string world,
        IEnumerable<(string SessionId, string OperationId)> ops, string conflictMode, out NetChangeSet merged)
    {
        SnapshotStore store = StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, PurposeAnalyze);
        Anvil.BlockStateTable table = TableFor(store);
        List<SessionRecord> sessions = TimelineStore.LoadSessions(store);
        return PreviewCore(store, table, sessions, ops ?? Array.Empty<(string, string)>(), conflictMode, out merged);
    }

    /// <summary>会话开始时间（秒）。日志来源的 StartMs 可能是毫秒写进来的（FINDINGS C-P1-5），统一成秒再排序。</summary>
    private static long StartSeconds(SessionRecord s) => TimeUnits.ToSeconds(s.StartedAt);

    private static RollbackPlan PreviewCore(SnapshotStore store, Anvil.BlockStateTable table, List<SessionRecord> index,
        IEnumerable<(string SessionId, string OperationId)> ops, string conflictMode, out NetChangeSet merged)
    {
        Dictionary<string, HashSet<string>> wanted = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach ((string sid, string opId) in ops)
        {
            if (string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(opId)) continue;
            if (!wanted.TryGetValue(sid, out HashSet<string>? set))
            {
                wanted[sid] = set = new HashSet<string>(StringComparer.Ordinal);
            }
            set.Add(opId);
        }

        // 时间线索引是新的在前；同一秒开始的会话按结束时间、再按索引里的先后（越靠后越早）。
        List<(SessionRecord Index, int Pos)> picked = index
            .Select((s, i) => (s, i))
            .Where(t => wanted.ContainsKey(t.s.Id))
            .OrderBy(t => StartSeconds(t.s))
            .ThenBy(t => t.s.EndedAt)
            .ThenByDescending(t => t.i)
            .ToList();

        List<RollbackPlanner.ChangeBatch> batches = new List<RollbackPlanner.ChangeBatch>();
        List<string> selected = new List<string>();
        bool snapshotRestoreUndo = false;
        foreach ((SessionRecord Index, int Pos) pick in picked)
        {
            SessionRecord idx = pick.Index;
            // 手里已有索引记录：直接读明细，不再每个会话重读一遍 timeline.json
            SessionRecord full = TimelineStore.LoadFull(store, idx);
            HashSet<string> ids = wanted[idx.Id];
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            List<BlockChange> blocks = new List<BlockChange>();
            List<EntityChange> entities = new List<EntityChange>();
            List<PlayerDataChange> files = new List<PlayerDataChange>();
            foreach (WorldOperation op in full.Operations.Concat(full.Unrecorded))
            {
                if (!ids.Contains(op.Id) || !seen.Add(op.Id)) continue;
                // RV-07：「未记录的变化」只是对账发现的差异（没拆容器、没过滤噪声），界面也写明不能回档：明确拒绝。
                if (IsUnrecordedOp(full, op))
                {
                    throw new InvalidOperationException(
                        I18nCore.Tr("「{name}」是日志没记到、对账才发现的变化，不能按操作回滚；需要的话请用整体还原到快照")
                            .Replace("{name}", op.Name.Length > 0 ? op.Name : op.Id));
                }
                selected.Add(full.Id + "#" + op.Id);
                blocks.AddRange(op.Changes);
                entities.AddRange(op.EntityChanges);
                files.AddRange(op.FileChanges);
            }
            if (full.IsSnapshotRestore && seen.Count > 0) snapshotRestoreUndo = true;
            // 日志不完整的会话不允许 force（Before 可能不对）：这些位置在 force 模式下仍按 skip 处理，计划里写明。
            batches.Add(new RollbackPlanner.ChangeBatch { Blocks = blocks, Entities = entities, Files = files, ForceAllowed = ForceAllowedFor(full) });
        }

        merged = RollbackPlanner.MergeNet(batches);
        RollbackPlan plan;
        if (merged.Blocks.Count == 0 && merged.Entities.Count == 0 && merged.Files.Count == 0)
        {
            plan = RollbackPlanner.PlanNet(merged, null, null, null, conflictMode);
        }
        else
        {
            using HeadWorld head = new HeadWorld(store.WorldPath, table);
            plan = RollbackPlanner.PlanNet(merged, head, head, store, conflictMode);
        }
        plan.OperationIds = selected;
        if (snapshotRestoreUndo)
        {
            plan.Notes.Add(I18nCore.Tr("所选操作来自一次整体还原的撤销记录：按操作撤销可能漏掉还原时新增的区块，建议用「撤销上次回滚」整体还原回写前快照"));
        }
        return plan;
    }

    /// <summary>「未记录的变化」组的操作（对账产物）：在会话的 Unrecorded 里、id 以 #unrecorded 结尾或带 unrecorded 标签。</summary>
    private static bool IsUnrecordedOp(SessionRecord session, WorldOperation op)
    {
        if (op == null) return false;
        if (session.Unrecorded.Contains(op)) return true;
        if (op.Id.EndsWith("#unrecorded", StringComparison.Ordinal)) return true;
        return op.Tags.Contains(UnrecordedTag);
    }

    /// <summary>与 OperationTags.Unrecorded（fu-comp 新增）同值；集成后可改用那个常量。</summary>
    private const string UnrecordedTag = "unrecorded";

    /// <summary>
    /// 执行回滚。整个过程在 <see cref="WorldLocks"/> 里（与整理时间线 / 拍快照串行）：
    /// 占用探测 → 整档备份 → 抢 session.lock → 拍写前快照并记下还原点 → 写回 → 登记撤销会话。
    /// 写回失败或抛异常：用写前快照把本次动过的每个文件原子地还原（<see cref="RollbackApplyResult.Restored"/>），
    /// 还原也失败就在 Errors 里写明整档备份 zip 的完整路径（也在 <see cref="RollbackApplyResult.BackupPath"/>）。
    /// </summary>
    public static RollbackApplyResult Apply(Instance instance, string world, RollbackPlan plan,
        Action<string, long, long>? progress = null, Action<string>? log = null)
        => Apply(instance, instance.path, world, plan, progress, log);

    /// <summary>
    /// 同上，但世界在显式给出的游戏目录 <paramref name="gameDir"/> 下（版本隔离时是 versions/&lt;id&gt;，
    /// 快照仓库、整档备份也都按它走）。<paramref name="instance"/> 只用来标识实例名。
    /// </summary>
    public static RollbackApplyResult Apply(Instance instance, string gameDir, string world, RollbackPlan plan,
        Action<string, long, long>? progress = null, Action<string>? log = null)
    {
        instance = InstanceAt(instance, gameDir);
        RollbackApplyResult result = new RollbackApplyResult();
        if (!plan.HasWork)
        {
            result.Errors.Add(I18nCore.Tr("没有可写入的改动"));
            return result;
        }
        string worldDir = Path.Combine(instance.path, "saves", world);
        if (!Directory.Exists(worldDir))
        {
            result.Errors.Add(I18nCore.Tr("存档不存在: {world}").Replace("{world}", world));
            return result;
        }
        using (WorldLocks.Acquire(worldDir, I18nCore.Tr("回滚写回")))
        {
            ApplyLocked(instance, world, worldDir, plan, progress, log, result);
        }
        return result;
    }

    private static void ApplyLocked(Instance instance, string world, string worldDir, RollbackPlan plan,
        Action<string, long, long>? progress, Action<string>? log, RollbackApplyResult result)
    {
        if (RefusePendingIntent(StoreFor(instance.path, world), world, result)) return;
        List<string> targets = RollbackApplier.TargetFiles(plan, worldDir, out List<string> rejected);
        if (rejected.Count > 0)
        {
            result.Errors.Add(I18nCore.Tr("玩家数据路径不合法，已拒绝写入：{path}").Replace("{path}", string.Join(", ", rejected)));
            return;
        }
        // A5：写任何东西之前先确认没人开着这个世界（游戏常驻打开 region；Linux 上还要扫 /proc）。
        if (WorldInUse.Check(worldDir, targets, out string busy))
        {
            result.Errors.Add(InUseMessage(busy));
            return;
        }

        // 顺序：先整档备份，再抢 session.lock，最后才动 region。
        // 反过来会把 session.lock 自己锁住，备份的 zip 读不了它（实测：FileShare.None 下 Saves.BackupSave 直接失败）。
        try
        {
            // 回滚前整档备份：文件名带回滚标记，按 keep_rollback_backups 只留最近几份（手动备份不受影响）
            PyDict? info = Saves.BackupBeforeRollback(instance, world, null, (Action<string, long, long>)((msg, d, t) => progress?.Invoke("备份: " + msg, d, t)));
            result.BackupPath = info == null ? "" : Py.Str(Py.Or(info.Get("path"), ""));
        }
        catch (Exception ex)
        {
            result.Errors.Add(I18nCore.Tr("回滚前备份失败: {error}").Replace("{error}", ex.Message));
            return;
        }
        using FileStream? lockStream = TryAcquireWorldLock(worldDir);
        if (lockStream == null)
        {
            result.Errors.Add(I18nCore.Tr("存档正被游戏占用（session.lock 锁不住），请先退出游戏"));
            return;
        }

        SnapshotStore store = StoreFor(instance.path, world);
        Anvil.BlockStateTable table = TableFor(store);
        SnapshotManifest before;
        RollbackRestorePoint restorePoint;
        UndoPre pre;
        SessionRecord inverse;
        try
        {
            // forceRehash：size+mtime 只到秒，同一秒内的改动会被误判成「没变」，还原与撤销就会记错内容。
            before = store.TakeSnapshot(worldDir, NewSnapshotId("base"), store.Latest(), null, forceRehash: true);
            store.RequireVerified(before);
            restorePoint = RollbackRestorePoint.Capture(store, before, worldDir, targets);
            pre = CaptureUndoPre(plan, worldDir, table);
            inverse = BuildUndoSession(plan, pre, worldDir, table, store, before, world, (long)Py.Time(), planned: true);
            TimelineStore.SaveDraft(store, inverse);
            // FL-05：开始写之前落「回滚进行中」标记；进程被杀 / 断电后凭它和 before 快照还原（RecoverPendingApply）。
            WriteApplyIntent(store, world, worldDir, before.Id, result.BackupPath, restorePoint.RelativePaths);
            TransactionCheckpoint?.Invoke("prepared");
        }
        catch (Exception ex)
        {
            result.Errors.Add(I18nCore.Tr("写回前拍快照失败，未改动任何文件：{error}").Replace("{error}", ex.Message));
            return;
        }
        // 拍快照期间游戏可能刚好启动了：写之前再探一次（session.lock 现在是自己拿着的，不探它）。
        if (WorldInUse.Check(worldDir, targets, out busy, checkSessionLock: false))
        {
            DeleteApplyIntent(store);
            result.Errors.Add(InUseMessage(busy));
            return;
        }
        long startedAt = (long)Py.Time();

        List<string> touched = new List<string>();
        RollbackApplyResult applied;
        bool unexpected = false;
        try
        {
            applied = RollbackApplier.Apply(plan, worldDir, table, progress, store: store, touched: touched);
        }
        catch (Exception ex)
        {
            applied = new RollbackApplyResult();
            applied.Errors.Add(ex.Message);
            unexpected = true;
        }
        result.BlocksWritten = applied.BlocksWritten;
        result.BlockEntitiesWritten = applied.BlockEntitiesWritten;
        result.RegionsTouched = applied.RegionsTouched;
        result.EntitiesWritten = applied.EntitiesWritten;
        result.EntityChunksWritten = applied.EntityChunksWritten;
        result.EntityRegionsTouched = applied.EntityRegionsTouched;
        result.FilesWritten = applied.FilesWritten;
        result.Errors.AddRange(applied.Errors);
        if (!applied.Ok)
        {
            if (touched.Count == 0 && !unexpected)
            {
                DeleteApplyIntent(store);
                result.Errors.Add(I18nCore.Tr("未改动任何文件。"));
                return;
            }
            // A4：写到一半失败 → 把动过的文件逐个还原成写前的样子（写前不存在的删掉）。
            List<string> restoreErrors = restorePoint.Restore(unexpected ? null : touched);
            if (restoreErrors.Count == 0)
            {
                result.Restored = true;
                DeleteApplyIntent(store);
                result.Errors.Add(I18nCore.Tr("写回失败，已自动还原到写回前的状态（存档未被改动）。"));
                log?.Invoke("时光机: 写回失败，已自动还原；整档备份在 " + result.BackupPath); // i18n:ignore(日志)
            }
            else
            {
                result.Errors.AddRange(restoreErrors);
                string zip = result.BackupPath.Length > 0 ? result.BackupPath : Saves.BackupsDir(instance);
                result.Errors.Add(I18nCore.Tr("自动还原失败，请用回滚前的整档备份恢复：{path}").Replace("{path}", zip));
                log?.Invoke("时光机: 写回失败且自动还原失败，整档备份在 " + zip); // i18n:ignore(日志)
                // apply-intent.json 留着：下次可用 RecoverPendingApply 再试
            }
            return;
        }
        // 撤销会话直接由这次实际写入生成（SV-06）：以前走 Analyze → 噪声过滤，
        // 「树叶→空气」一类规则会把回滚自己写的变化标成自然、不进操作，撤销就恢复不了。
        try
        {
            VerifyUndoResult(inverse, worldDir, table);
            CompleteTransaction(store, inverse, result);
        }
        catch (Exception ex)
        {
            result.Errors.Add(I18nCore.Tr("回档已写入，事务尚未完成；请恢复事务后继续：") + ex.Message);
            log?.Invoke(result.Errors.Last());
        }
    }

    private static string InUseMessage(string reason)
    {
        string msg = I18nCore.Tr("存档正被占用，请先退出游戏");
        return string.IsNullOrEmpty(reason) ? msg : msg + "（" + reason + "）";
    }

    /// <summary>
    /// RC-04：上次写回中途中断留下的 apply-intent 还在时拒绝新的写回 / 整体还原 —— 直接覆盖 intent 会丢掉它记的写前快照
    /// （随后被 GC），中断那次就再也还原不了。要先 <see cref="RecoverPendingApply(Instance, string, string, Action{string, long, long})"/>。
    /// </summary>
    private static bool RefusePendingIntent(SnapshotStore store, string world, RollbackApplyResult result)
    {
        PendingApplyInfo? pending = ReadApplyIntent(store);
        if (pending == null) return false;
        result.Errors.Add(I18nCore.Tr("上次回滚未完成（{world}）：请先在时光机里恢复未完成的回滚，再进行新的回滚或还原").Replace("{world}", world));
        return true;
    }

    /// <summary>
    /// 指向 <paramref name="gameDir"/> 的同名实例视图（Saves 的备份 / 备份目录都按 instance.path 算）。
    /// 不走 Instance 构造函数：那会读配置、解析实例名。gameDir 与 instance.path 相同时原样返回。
    /// </summary>
    private static Instance InstanceAt(Instance instance, string gameDir)
    {
        if (instance == null) throw new ArgumentNullException(nameof(instance));
        if (string.IsNullOrEmpty(gameDir) || string.Equals(gameDir, instance.path, StringComparison.Ordinal)) return instance;
        Instance alias = (Instance)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Instance));
        alias.name = instance.name;
        alias.path = gameDir;
        alias.is_root = instance.is_root;
        return alias;
    }

    /// <summary>写前各目标位置的真实状态（撤销会话的 Before）。</summary>
    private sealed class UndoPre
    {
        public readonly Dictionary<PlannedWrite, (int State, byte[]? Be)> Blocks = new Dictionary<PlannedWrite, (int, byte[]?)>();
        public readonly Dictionary<PlannedEntityWrite, byte[]?> Entities = new Dictionary<PlannedEntityWrite, byte[]?>();
        public readonly Dictionary<PlannedFileWrite, string> Files = new Dictionary<PlannedFileWrite, string>();
    }

    private static UndoPre CaptureUndoPre(RollbackPlan plan, string worldDir, Anvil.BlockStateTable table)
    {
        UndoPre pre = new UndoPre();
        using HeadWorld head = new HeadWorld(worldDir, table);
        foreach (PlannedWrite w in plan.Writes)
        {
            try
            {
                int state = head.GetBlock(w.Change.Dimension, w.Change.X, w.Change.Y, w.Change.Z);
                pre.Blocks[w] = (state, head.GetBlockEntity(w.Change.Dimension, w.Change.X, w.Change.Y, w.Change.Z));
            }
            catch (RollbackChunkMissingException)
            {
                // 写回时会报错并还原，这里不用记
            }
        }
        foreach (PlannedEntityWrite w in plan.EntityWrites)
        {
            pre.Entities[w] = head.GetEntityChunk(w.Change.Dimension, w.Change.ChunkX, w.Change.ChunkZ);
        }
        foreach (PlannedFileWrite w in plan.FileWrites)
        {
            string? path = RollbackPlanner.ResolvePlayerDataPath(worldDir, w.Change.RelativePath);
            if (path == null) continue;
            pre.Files[w] = File.Exists(path) ? SnapshotStore.Sha256File(path) : "";
        }
        return pre;
    }

    /// <summary>
    /// 把这次写回登记成一个「回滚」会话：每条变化 = 写前真实状态 → 写后真实状态（方块 + 方块实体、实体区块、玩家文件），
    /// 不经噪声过滤。撤销回滚 = 再回滚这个会话的全部操作。玩家文件的写前内容已在写前快照的对象库里。
    /// </summary>
    private static SessionRecord BuildUndoSession(RollbackPlan plan, UndoPre pre, string worldDir, Anvil.BlockStateTable table,
        SnapshotStore store, SnapshotManifest before, string world, long startedAt, bool planned = false)
    {
        List<BlockChange> blocks = new List<BlockChange>();
        List<EntityChange> entities = new List<EntityChange>();
        List<PlayerDataChange> files = new List<PlayerDataChange>();
        using (HeadWorld head = new HeadWorld(worldDir, table))
        {
            foreach (PlannedWrite w in plan.Writes)
            {
                if (!pre.Blocks.TryGetValue(w, out (int State, byte[]? Be) was)) continue;
                BlockChange c = w.Change;
                int now = planned ? c.Before : head.GetBlock(c.Dimension, c.X, c.Y, c.Z);
                byte[]? nowBe = planned ? (w.WriteBe || (c.HasBeInfo && c.BeBefore == null) ? c.BeBefore : was.Be) : head.GetBlockEntity(c.Dimension, c.X, c.Y, c.Z);
                if (now == was.State && BlockChange.ByteEq(nowBe, was.Be)) continue;
                blocks.Add(new BlockChange
                {
                    Dimension = c.Dimension ?? Dimensions.Overworld,
                    X = c.X,
                    Y = c.Y,
                    Z = c.Z,
                    Before = was.State,
                    BeBefore = was.Be,
                    After = now,
                    BeAfter = nowBe,
                    BeRecorded = true, // 两端都是读出来的真实 BE：null = 确实没有
                    Cause = "rollback",
                });
            }
            foreach (PlannedEntityWrite w in plan.EntityWrites)
            {
                pre.Entities.TryGetValue(w, out byte[]? was);
                byte[]? now = planned ? w.Change.Before : head.GetEntityChunk(w.Change.Dimension, w.Change.ChunkX, w.Change.ChunkZ);
                if (EntityChange.ByteEq(was, now)) continue;
                EntityChange o = w.Change;
                entities.Add(new EntityChange
                {
                    Dimension = o.Dimension ?? Dimensions.Overworld,
                    ChunkX = o.ChunkX,
                    ChunkZ = o.ChunkZ,
                    Before = was,
                    After = now,
                    Added = o.Removed,
                    Removed = o.Added,
                    Modified = o.Modified,
                    TopType = o.TopType,
                    MinX = o.MinX, MinY = o.MinY, MinZ = o.MinZ,
                    MaxX = o.MaxX, MaxY = o.MaxY, MaxZ = o.MaxZ,
                });
            }
        }
        foreach (PlannedFileWrite w in plan.FileWrites)
        {
            if (!pre.Files.TryGetValue(w, out string? was)) continue;
            string? path = RollbackPlanner.ResolvePlayerDataPath(worldDir, w.Change.RelativePath);
            if (path == null) continue;
            string now = planned ? w.Change.BeforeSha : (File.Exists(path) ? SnapshotStore.Sha256File(path) : "");
            if (string.Equals(was, now, StringComparison.Ordinal)) continue;
            files.Add(new PlayerDataChange
            {
                RelativePath = w.Change.RelativePath.Replace('\\', '/'),
                BeforeSha = was,
                BeforeSize = was.Length == 0 ? 0 : SizeOf(store, was),
                AfterSha = now,
                AfterSize = now.Length == 0 ? 0 : (planned ? w.Change.BeforeSize : new FileInfo(path).Length),
                Kind = w.Change.Kind,
            });
        }

        return MakeRollbackSession(blocks, entities, files, table, before, world, worldDir, startedAt, string.Join(",", plan.OperationIds));
    }

    /// <summary>由变化列表组装「回滚」会话（IsRollback；操作不过滤噪声、全部默认勾选）。</summary>
    private static SessionRecord MakeRollbackSession(List<BlockChange> blocks, List<EntityChange> entities, List<PlayerDataChange> files,
        Anvil.BlockStateTable table, SnapshotManifest before, string world, string worldDir, long startedAt, string rollbackOf)
    {
        RollbackOptions options = RollbackOptions.FromConfig();
        List<WorldOperation> ops = new List<WorldOperation>();
        if (blocks.Count > 0)
        {
            foreach (WorldOperation op in ChangeClusterer.Cluster(blocks, table, options))
            {
                op.Name = OperationNamer.Name(op, table);
                ops.Add(op);
            }
        }
        if (entities.Count > 0)
        {
            foreach (WorldOperation op in EntityClusterer.Cluster(entities, options))
            {
                op.Name = OperationNamer.Name(op, table);
                ops.Add(op);
            }
        }
        if (files.Count > 0) ops.AddRange(PlayerDataDiff.BuildOperations(files));
        for (int i = 0; i < ops.Count; i++)
        {
            ops[i].Id = "op-" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            ops[i].Source = SourceKind.SnapshotDiff;
            ops[i].Confidence = Confidence.High;
            // 撤销是整体撤销：玩家数据也要一起回来
            ops[i].DefaultSelected = true;
        }

        string worldId = WorldId.TryRead(worldDir) ?? "";
        return new SessionRecord
        {
            // 与普通会话同一套 id（毫秒 + 随机后缀，跨世界 / 同一秒都不撞）
            Id = NewSessionId(),
            WorldName = world,
            WorldPath = worldDir,
            WorldId = worldId,
            StartedAt = startedAt,
            EndedAt = (long)Py.Time(),
            DataVersion = before.DataVersion,
            GameVersion = before.GameVersion,
            SnapshotId = before.Id,
            IsRollback = true,
            RollbackOf = rollbackOf,
            ChangeCount = blocks.Count,
            Analyzed = true,
            Operations = ops,
            Source = SourceKind.SnapshotDiff,
            Health = SessionHealth.Unverified,
            Note = I18nCore.Tr("这次回滚自身，可撤销"),
        };
    }

    private static long SizeOf(SnapshotStore store, string sha)
    {
        try
        {
            string p = store.ResolveObjectPath(sha);
            return File.Exists(p) ? new FileInfo(p).Length : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>先用 <see cref="WorldInUse.Check"/> 判定世界没被占用，再独占打开 session.lock；任一不行返回 null（同 <see cref="RollbackApplier.TryAcquireWorldLock"/>）。</summary>
    private static FileStream? TryAcquireWorldLock(string worldDir) => RollbackApplier.TryAcquireWorldLock(worldDir);

    // ───────────────────────────── 「回滚进行中」标记（FL-05） ─────────────────────────────

    /// <summary>「回滚进行中」标记的位置：&lt;仓库根&gt;/apply-intent.json。</summary>
    public static string ApplyIntentPath(SnapshotStore store) => Path.Combine(store.Root, "apply-intent.json");

    private static void WriteApplyIntent(SnapshotStore store, string world, string worldDir, string beforeId, string backupZip,
        IEnumerable<string> files, PyDict? expectedFiles = null)
    {
        List<object> list = new List<object>();
        foreach (string f in files) list.Add(f);
        PyDict d = PyDict.Of(
            "world", world,
            "world_path", worldDir,
            "phase", "prepared",
            "before", beforeId,
            "backup_zip", backupZip,
            "files", list,
            "started", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (expectedFiles != null) d["result_files"] = expectedFiles;
        string path = ApplyIntentPath(store);
        Directory.CreateDirectory(store.Root);
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 6);
        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(PyJson.DumpsU(d, 1));
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static void DeleteApplyIntent(SnapshotStore store, string? alsoPath = null)
    {
        try
        {
            string path = ApplyIntentPath(store);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception)
        {
        }
        // 恢复的是留在旧目录里的 intent（RC-11）：把那一份也删掉，否则它会一直挡着回滚、一直被当成未完成
        if (!string.IsNullOrEmpty(alsoPath))
        {
            try
            {
                if (File.Exists(alsoPath)) File.Delete(alsoPath);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>读未完成的回滚标记（上次写回中途进程被杀 / 断电留下的）；没有或读不出来返回 null。只读，不建目录以外的东西。</summary>
    public static PendingApplyInfo? PendingApply(string gameDir, string world)
        => ReadApplyIntent(StoreFor(gameDir, world));

    /// <summary>
    /// 读 intent：主目录优先，再按 ReadRoots 看旧目录（RC-11：旧版写在旧目录的 intent 以前既恢复不了也删不掉）。
    /// 旧目录里的只认指向本世界的（world_path 的真实路径相同，或没写 world_path）。
    /// </summary>
    private static PendingApplyInfo? ReadApplyIntent(SnapshotStore store)
    {
        foreach (string root in store.ReadRoots)
        {
            string path = Path.Combine(root, "apply-intent.json");
            if (!File.Exists(path)) continue;
            PendingApplyInfo? info = ReadApplyIntentAt(path);
            if (info == null) return new PendingApplyInfo { Path = path, WorldPath = store.WorldPath };
            bool primary = SnapshotStore.SamePath(root, store.Root);
            if (!primary && info.WorldPath.Length > 0 && store.WorldPath.Length > 0
                && !SnapshotStore.SamePath(info.WorldPath, store.WorldPath))
            {
                continue;
            }
            return info;
        }
        return null;
    }

    private static PendingApplyInfo? ReadApplyIntentAt(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (Utils.ReadJson(path) is not PyDict d) return null;
            PendingApplyInfo info = new PendingApplyInfo
            {
                Path = path,
                World = Py.Str(Py.Or(d.Get("world"), "")),
                WorldPath = Py.Str(Py.Or(d.Get("world_path"), "")),
                Before = Py.Str(Py.Or(d.Get("before"), "")),
                BackupZip = Py.Str(Py.Or(d.Get("backup_zip"), "")),
                StartedMs = Py.Int(Py.Or(d.Get("started"), 0L)),
            };
            if (d.Get("files") is IEnumerable<object> files)
            {
                foreach (object o in files)
                {
                    string f = Py.Str(o);
                    if (f.Length > 0) info.Files.Add(f.Replace('\\', '/'));
                }
            }
            return info;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 把未完成的回滚恢复成写前的样子：用 intent 里的 before 快照把 intent 列出的文件逐个原子还原
    /// （快照里没有的 = 写前不存在，删掉）。还原前做与 Apply 同样的世界锁 / 占用检查；对象缺失就整体中止、不动任何文件。
    /// 全部还原成功后删掉 intent，<see cref="RollbackApplyResult.Restored"/> = true。
    /// </summary>
    public static RollbackApplyResult RecoverPendingApply(Instance instance, string world, Action<string, long, long>? progress = null)
        => RecoverPendingApply(instance, instance.path, world, progress);

    /// <summary>同上，世界在显式给出的游戏目录下（版本隔离）。</summary>
    public static RollbackApplyResult RecoverPendingApply(Instance instance, string gameDir, string world, Action<string, long, long>? progress = null)
    {
        instance = InstanceAt(instance, gameDir);
        RollbackApplyResult result = new RollbackApplyResult();
        string worldDir = Path.Combine(instance.path, "saves", world);
        if (!Directory.Exists(worldDir))
        {
            result.Errors.Add(I18nCore.Tr("存档不存在: {world}").Replace("{world}", world));
            return result;
        }
        using (WorldLocks.Acquire(worldDir, I18nCore.Tr("回滚写回")))
        {
            SnapshotStore store = StoreFor(instance.path, world);
            PendingApplyInfo? info = ReadApplyIntent(store);
            if (info == null)
            {
                result.Errors.Add(I18nCore.Tr("没有未完成的回滚"));
                return result;
            }
            result.BackupPath = info.BackupZip;
            // 无效或截断的 prepared 标记不能被当作“零文件已恢复”然后删除。
            if (!SnapshotStore.IsSafeId(info.Before) || info.Files.Count == 0
                || (info.WorldPath.Length > 0 && !SnapshotStore.SamePath(info.WorldPath, worldDir)))
            {
                result.Errors.Add(I18nCore.Tr("事务标记不完整或属于其他世界，已停止恢复"));
                return result;
            }
            if (TryCompletePending(store, info, worldDir, result)) return result;
            SnapshotManifest? before = store.LoadManifest(info.Before);
            if (before == null)
            {
                result.Errors.Add(I18nCore.Tr("写前快照不在了，无法自动还原；请用回滚前的整档备份恢复：{path}")
                    .Replace("{path}", info.BackupZip.Length > 0 ? info.BackupZip : Saves.BackupsDir(instance)));
                return result;
            }
            List<string> rels = new List<string>();
            foreach (string rel in info.Files)
            {
                if (SnapshotCoverage.Resolve(worldDir, rel) == null)
                {
                    result.Errors.Add(I18nCore.Tr("路径不合法，已拒绝：{path}").Replace("{path}", rel));
                    return result;
                }
                rels.Add(rel);
            }
            // RC-13：中断那次写回可能新建了外置区块 c.*.mcc（区块写大了超过 255 扇区），intent 里没有它们。
            // 写前快照（还原点已把当时存在的 .mcc 补登进清单）里没有的 = 写前不存在：按 region 一并收进还原范围（会被删掉）。
            foreach (string rel in RollbackRestorePoint.ExternalChunkFiles(worldDir, rels))
            {
                if (!rels.Contains(rel, StringComparer.OrdinalIgnoreCase)) rels.Add(rel);
            }
            RestoreFilesCore(instance, worldDir, store, before, rels, progress, result, I18nCore.Tr("恢复未完成的回滚"));
            if (result.Ok)
            {
                result.Restored = true;
                DeleteApplyIntent(store, info.Path);
            }
        }
        return result;
    }

    /// <summary>
    /// 把列出的文件还原成 <paramref name="target"/> 快照里的样子（清单里没有的删掉）。调用方已持世界锁。
    /// 先查对象是否齐全（缺一个就不动），再查占用、抢 session.lock，然后逐个原子替换；尽量还原完全部再报错。
    /// </summary>
    private static List<string> RestoreFilesCore(Instance instance, string worldDir, SnapshotStore store, SnapshotManifest target,
        List<string> rels, Action<string, long, long>? progress, RollbackApplyResult result, string what)
    {
        List<string> abs = new List<string>();
        try { store.RequireVerified(target); }
        catch (Exception ex) { result.Errors.Add(ex.Message); return abs; }
        foreach (string rel in rels)
        {
            if (target.Files.TryGetValue(rel, out SnapshotFile? sf) && !File.Exists(store.ResolveObjectPath(sf.Sha)))
            {
                result.Errors.Add(I18nCore.Tr("快照内容块缺失，已中止，未改动任何文件：{path}").Replace("{path}", rel));
                return abs;
            }
            string? path = SnapshotCoverage.Resolve(worldDir, rel);
            if (path == null) { result.Errors.Add("Invalid restore path: " + rel); return new List<string>(); }
            abs.Add(path);
        }
        if (WorldInUse.Check(worldDir, abs, out string busy))
        {
            result.Errors.Add(InUseMessage(busy));
            return abs;
        }
        using FileStream? lockStream = TryAcquireWorldLock(worldDir);
        if (lockStream == null)
        {
            result.Errors.Add(I18nCore.Tr("存档正被游戏占用（session.lock 锁不住），请先退出游戏"));
            return abs;
        }
        for (int i = 0; i < rels.Count; i++)
        {
            string err = RestoreOne(store, target, rels[i], abs[i], null);
            if (err.Length > 0) result.Errors.Add(err);
            else result.FilesWritten++;
            progress?.Invoke(what + ": " + rels[i], i + 1, rels.Count);
        }
        return abs;
    }

    /// <summary>把一个文件还原到快照里的内容（清单里没有就删掉）；已经一致就不动。返回空串 = 成功。</summary>
    private static string RestoreOne(SnapshotStore store, SnapshotManifest target, string rel, string abs, ICollection<string>? touched)
    {
        try
        {
            if (target.Files.TryGetValue(rel, out SnapshotFile? sf))
            {
                if (File.Exists(abs) && string.Equals(SnapshotStore.Sha256File(abs), sf.Sha, StringComparison.Ordinal)) return "";
                string src = store.ResolveObjectPath(sf.Sha);
                if (!File.Exists(src)) return rel + ": " + I18nCore.Tr("快照内容块丢失");
                touched?.Add(abs);
                RollbackApplier.BeforeFileWrite?.Invoke(abs);
                string? dir = Path.GetDirectoryName(abs);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                RollbackApplier.ReplaceWithCopy(src, abs);
                if (!string.Equals(SnapshotStore.Sha256File(abs), sf.Sha, StringComparison.Ordinal))
                    return rel + ": " + I18nCore.Tr("还原后内容校验不一致");
            }
            else if (File.Exists(abs))
            {
                touched?.Add(abs);
                RollbackApplier.BeforeFileWrite?.Invoke(abs);
                File.Delete(abs);
            }
            // RegionFile.Save 中途失败留下的临时文件
            try { if (File.Exists(abs + ".tmp")) File.Delete(abs + ".tmp"); } catch (Exception) { }
            return "";
        }
        catch (Exception ex)
        {
            return rel + ": " + ex.Message;
        }
    }

    // ───────────────────────────── 整体还原到某个快照（FL-08 / FL-09） ─────────────────────────────

    /// <summary>
    /// 把世界里参与快照的文件（level.dat、各维度 region / entities、playerdata / advancements / stats）整体还原到
    /// <paramref name="snapshotId"/>：世界锁 → 对象齐全检查（缺一个就整体中止）→ 占用检查 → 整档备份 → session.lock →
    /// 写前快照 + 还原点 + apply-intent → 逐个原子替换（快照里没有而现在有的同类文件删掉）→ 登记可撤销的会话。
    /// 中途失败自动还原（与 Apply 共用 <see cref="RollbackRestorePoint"/>）。
    /// 旧格式快照（FormatVersion 0）只管 level.dat 与方块 region，不删实体 / 玩家数据（当时没拍，不能当成「没有」）。
    /// 快照没收的 .mcc 不删。登记的会话：IsRollback、SnapshotId = 还原前的快照（精确撤销 = 再 RestoreSnapshot 它），
    /// 操作是不过滤噪声的 diff（也能走 undo_rollback / 时间线里的「撤销上次回滚」）。
    /// </summary>
    public static RollbackApplyResult RestoreSnapshot(Instance instance, string world, string snapshotId,
        Action<string, long, long>? progress = null)
        => RestoreSnapshot(instance, instance.path, world, snapshotId, progress);

    /// <summary>同上，世界在显式给出的游戏目录下（版本隔离）。</summary>
    public static RollbackApplyResult RestoreSnapshot(Instance instance, string gameDir, string world, string snapshotId,
        Action<string, long, long>? progress = null)
    {
        instance = InstanceAt(instance, gameDir);
        RollbackApplyResult result = new RollbackApplyResult();
        string worldDir = Path.Combine(instance.path, "saves", world);
        if (!Directory.Exists(worldDir))
        {
            result.Errors.Add(I18nCore.Tr("存档不存在: {world}").Replace("{world}", world));
            return result;
        }
        using (WorldLocks.Acquire(worldDir, I18nCore.Tr("回滚写回")))
        {
            RestoreSnapshotLocked(instance, world, worldDir, snapshotId, progress, result);
        }
        return result;
    }

    /// <summary>
    /// 撤销一次回滚 / 整体还原（<paramref name="undoSessionId"/> 是 Apply / RestoreSnapshot 返回的 UndoSessionId）。
    /// 整体还原登记的撤销会话（<see cref="SessionRecord.IsSnapshotRestore"/>）直接再整体还原到写前快照（RC-16：
    /// 按 diff 操作撤销会漏掉还原时新增的区块）；普通回滚的撤销会话按它的全部操作回滚。界面 / AI 的「撤销」都应走这里。
    /// </summary>
    public static RollbackApplyResult UndoRollback(Instance instance, string gameDir, string world, string undoSessionId,
        string conflictMode = "skip", Action<string, long, long>? progress = null, Action<string>? log = null)
    {
        using IDisposable gate = WorldLocks.Acquire(Path.Combine(gameDir, "saves", world), I18nCore.Tr("回滚写回"));
        SessionRecord? s = string.IsNullOrEmpty(undoSessionId) ? null : Session(gameDir, world, undoSessionId);
        if (s == null || !s.IsRollback)
        {
            RollbackApplyResult r = new RollbackApplyResult();
            r.Errors.Add(I18nCore.Tr("找不到这次回滚的记录：{id}").Replace("{id}", undoSessionId ?? ""));
            return r;
        }
        if (s.IsSnapshotRestore && s.SnapshotId.Length > 0) return RestoreSnapshot(instance, gameDir, world, s.SnapshotId, progress);
        RollbackPlan plan = PreviewSelection(gameDir, world, s.Operations.Select(o => (s.Id, o.Id)), conflictMode);
        return Apply(instance, gameDir, world, plan, progress, log);
    }

    private static bool InRestoreScope(string rel, int formatVersion)
    {
        if (formatVersion >= SnapshotCoverage.FullFormat) return SnapshotCoverage.IsPersistentPath(rel);
        if (!RollbackPlanner.IsSnapshotFilePath(rel)) return false;
        // RC-03：格式 2 起快照才收外置区块 c.*.mcc；更早的快照没拍它，不能当成「没有」去删（游戏会把这些大区块当缺失重生）。
        if (rel.EndsWith(".mcc", StringComparison.OrdinalIgnoreCase) && formatVersion < SnapshotStore.MccFormat) return false;
        if (formatVersion > 0) return true;
        if (string.Equals(rel, "level.dat", StringComparison.OrdinalIgnoreCase)) return true;
        return rel.EndsWith(".mca", StringComparison.OrdinalIgnoreCase) && !EntityDiff.IsEntityRegion(rel, out _)
               && !SnapshotStore.IsPlayerDataPath(rel);
    }

    private static void RestoreSnapshotLocked(Instance instance, string world, string worldDir, string snapshotId,
        Action<string, long, long>? progress, RollbackApplyResult result)
    {
        SnapshotStore store = StoreFor(instance.path, world);
        if (RefusePendingIntent(store, world, result)) return;
        SnapshotManifest? target = string.IsNullOrEmpty(snapshotId) ? null : store.LoadManifest(snapshotId);
        if (target == null)
        {
            result.Errors.Add(I18nCore.Tr("找不到这个快照：{id}").Replace("{id}", snapshotId ?? ""));
            return;
        }
        if (target.FormatVersion >= SnapshotCoverage.FullFormat && !target.FullCoverage)
        {
            result.Errors.Add(I18nCore.Tr("快照未记录完整文件范围，已拒绝整体恢复"));
            return;
        }
        try { store.RequireVerified(target); }
        catch (Exception ex) { result.Errors.Add(ex.Message); return; }
        // 要动的范围：快照里的 + 现在世界里同类的（后者不在快照里就删）。
        SortedSet<string> scope = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string rel in target.Files.Keys)
        {
            if (!InRestoreScope(rel, target.FormatVersion))
            {
                if (!RollbackPlanner.IsSnapshotFilePath(rel) && rel.Length > 0)
                {
                    result.Errors.Add(I18nCore.Tr("路径不合法，已拒绝：{path}").Replace("{path}", rel));
                    return;
                }
                continue;
            }
            if (!File.Exists(store.ResolveObjectPath(target.Files[rel].Sha)))
            {
                result.Errors.Add(I18nCore.Tr("快照内容块缺失，已中止，未改动任何文件：{path}").Replace("{path}", rel));
                return;
            }
            scope.Add(rel);
        }
        foreach (string rel in SnapshotStore.EnumerateWorldFiles(worldDir))
        {
            if (InRestoreScope(rel, target.FormatVersion)) scope.Add(rel);
        }
        List<string> rels = scope.ToList();
        List<string> abs = rels.Select(r => SnapshotCoverage.Resolve(worldDir, r)!).ToList();
        if (abs.Any(a => a == null))
        {
            result.Errors.Add(I18nCore.Tr("路径不合法，已拒绝：{path}").Replace("{path}", rels[abs.FindIndex(a => a == null)]));
            return;
        }
        if (WorldInUse.Check(worldDir, abs, out string busy))
        {
            result.Errors.Add(InUseMessage(busy));
            return;
        }
        try
        {
            // 回滚前整档备份：文件名带回滚标记，按 keep_rollback_backups 只留最近几份（手动备份不受影响）
            PyDict? info = Saves.BackupBeforeRollback(instance, world, null, (Action<string, long, long>)((msg, d, t) => progress?.Invoke("备份: " + msg, d, t)));
            result.BackupPath = info == null ? "" : Py.Str(Py.Or(info.Get("path"), ""));
        }
        catch (Exception ex)
        {
            result.Errors.Add(I18nCore.Tr("回滚前备份失败: {error}").Replace("{error}", ex.Message));
            return;
        }
        using FileStream? lockStream = TryAcquireWorldLock(worldDir);
        if (lockStream == null)
        {
            result.Errors.Add(I18nCore.Tr("存档正被游戏占用（session.lock 锁不住），请先退出游戏"));
            return;
        }

        Anvil.BlockStateTable table = TableFor(store);
        SnapshotManifest before;
        RollbackRestorePoint restorePoint;
        List<int> todo = new List<int>();
        try
        {
            before = store.TakeSnapshot(worldDir, NewSnapshotId("base"), store.Latest(), null, forceRehash: true);
            store.RequireVerified(before);
            for (int i = 0; i < rels.Count; i++)
            {
                bool want = target.Files.TryGetValue(rels[i], out SnapshotFile? sf);
                bool have = before.Files.TryGetValue(rels[i], out SnapshotFile? cur) || File.Exists(abs[i]);
                if (want && cur != null && string.Equals(cur.Sha, sf!.Sha, StringComparison.Ordinal)) continue;
                if (!want && !have) continue;
                todo.Add(i);
            }
            restorePoint = RollbackRestorePoint.Capture(store, before, worldDir, todo.Select(i => abs[i]));
            if (todo.Count > 0)
            {
                PyDict expected = new PyDict();
                foreach (string rel in rels) expected[rel] = target.Files.TryGetValue(rel, out SnapshotFile? file) ? file.Sha : "";
                WriteApplyIntent(store, world, worldDir, before.Id, result.BackupPath, restorePoint.RelativePaths, expected);
            }
            TransactionCheckpoint?.Invoke("prepared");
        }
        catch (Exception ex)
        {
            result.Errors.Add(I18nCore.Tr("写回前拍快照失败，未改动任何文件：{error}").Replace("{error}", ex.Message));
            return;
        }
        if (todo.Count == 0)
        {
            return; // 已经是这个快照的样子
        }
        if (WorldInUse.Check(worldDir, abs, out busy, checkSessionLock: false))
        {
            DeleteApplyIntent(store);
            result.Errors.Add(InUseMessage(busy));
            return;
        }
        long startedAt = (long)Py.Time();
        List<string> touched = new List<string>();
        int n = 0;
        try
        {
            foreach (int i in todo)
            {
                string err = RestoreOne(store, target, rels[i], abs[i], touched);
                progress?.Invoke(rels[i], ++n, todo.Count);
                if (err.Length > 0)
                {
                    result.Errors.Add(err);
                    break;
                }
                result.FilesWritten++;
                if (rels[i].EndsWith(".mca", StringComparison.OrdinalIgnoreCase))
                {
                    if (EntityDiff.IsEntityRegion(rels[i], out _)) result.EntityRegionsTouched++;
                    else result.RegionsTouched++;
                }
            }
        }
        catch (Exception ex) { result.Errors.Add(ex.Message); }
        if (!result.Ok)
        {
            List<string> restoreErrors = restorePoint.Restore(touched);
            if (restoreErrors.Count == 0)
            {
                result.Restored = true;
                DeleteApplyIntent(store);
                result.Errors.Add(I18nCore.Tr("写回失败，已自动还原到写回前的状态（存档未被改动）。"));
            }
            else
            {
                result.Errors.AddRange(restoreErrors);
                string zip = result.BackupPath.Length > 0 ? result.BackupPath : Saves.BackupsDir(instance);
                result.Errors.Add(I18nCore.Tr("自动还原失败，请用回滚前的整档备份恢复：{path}").Replace("{path}", zip));
            }
            return;
        }
        try
        {
            SessionRecord inverse = BuildDiffUndoSession(store, before, worldDir, table, world, startedAt, "snapshot:" + target.Id);
            TimelineStore.SaveDraft(store, inverse);
            CompleteTransaction(store, inverse, result);
        }
        catch (Exception ex)
        {
            result.Errors.Add(I18nCore.Tr("恢复已写入，撤销登记尚未完成；请恢复事务后继续：") + ex.Message);
        }
    }

    /// <summary>整体还原后的撤销会话：写前快照 vs 现在的 diff，不过滤噪声（回滚自己写的一切都要能撤销）。</summary>
    private static SessionRecord BuildDiffUndoSession(SnapshotStore store, SnapshotManifest before, string worldDir,
        Anvil.BlockStateTable table, string world, long startedAt, string rollbackOf)
    {
        DiffResult diff = WorldDiff.Diff(before, store, worldDir, table);
        List<BlockChange> blocks = diff.Changes.Where(c => c.Before != c.After || c.BeChanged).ToList();
        foreach (BlockChange c in blocks) c.Natural = false;
        List<EntityChange> entities = EntityDiff.Diff(before, store, worldDir).Changes;
        foreach (EntityChange c in entities) c.Natural = false;
        List<PlayerDataChange> files = PlayerDataDiff.Diff(before, store, worldDir).Changes;
        return MakeRollbackSession(blocks, entities, files, table, before, world, worldDir, startedAt, rollbackOf);
    }

    /// <summary>
    /// 保留策略（§6.3）：超出 keep_sessions / keep_days 的会话连同清单一起清理。每个世界在世界锁下做。
    /// 保留集合：保留会话的基线与 Head 快照（旧会话没记 Head 的，按时间窗口认领 head-*）、撤销会话引用的快照、
    /// 异常退出的会话（固定保留）、所有未结束会话（pending）的基线、apply-intent 的 before、最近 N 个 manual-*、最新一份快照。
    /// 时间线读不了时这个世界本次不清理（不能把读失败当成空时间线去 GC）。
    /// </summary>
    public static void PruneOldSessions(string gameDir, RollbackOptions options)
    {
        HashSet<string> pendingSnaps;
        try
        {
            pendingSnaps = new HashSet<string>(SnapshotPending(gameDir).Select(p => p.SnapshotId), StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return; // 连未结束的会话都读不出来：不清理
        }
        foreach (string world in ListWorlds(gameDir))
        {
            try
            {
                string worldDir = SaveSafety.Child(Path.Combine(gameDir, "saves"), world);
                using IDisposable worldLock = WorldLocks.Acquire(worldDir, PurposePrune);
                // 等世界锁期间可能产生了新基线；必须在锁内重读 pending，不能拿等待前的集合去 GC。
                pendingSnaps = new HashSet<string>(SnapshotPending(gameDir).Select(p => p.SnapshotId), StringComparer.Ordinal);
                PruneWorld(StoreFor(gameDir, world), options, pendingSnaps);
            }
            catch (Exception)
            {
            }
        }
        try
        {
            Saves.CleanupStalePartials(Path.Combine(gameDir, "backups"));
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// 界面「删除这个会话」：在世界锁下（等 <paramref name="lockTimeout"/>，拿不到抛 TimeoutException）从时间线删掉它，
    /// 再按与 <see cref="PruneOldSessions"/> 完全相同的保留规则做一次 GC（不自己拼保留集合：未结束会话的基线、
    /// apply-intent、撤销引用、最近的手动快照都照规则保住）。时间线读不了时只删条目、不 GC。返回释放的字节数。
    /// </summary>
    public static long DeleteSession(string gameDir, string world, string sessionId, TimeSpan? lockTimeout = null)
    {
        string worldDir = SaveSafety.Child(Path.Combine(gameDir, "saves"), world);
        using IDisposable worldLock = WorldLocks.Acquire(worldDir, PurposePrune, lockTimeout ?? TimeSpan.FromSeconds(3));
        SnapshotStore store = StoreFor(gameDir, world);
        TimelineStore.Delete(store, sessionId);
        HashSet<string> pendingSnaps;
        try
        {
            pendingSnaps = new HashSet<string>(SnapshotPending(gameDir).Select(p => p.SnapshotId), StringComparer.Ordinal);
        }
        catch (Exception)
        {
            return 0; // 连未结束的会话都读不出来：不 GC
        }
        try
        {
            return PruneWorld(store, RollbackOptions.FromConfig(), pendingSnaps);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>一个世界的保留策略 + GC（调用方已持有世界锁）。返回释放的字节数。</summary>
    internal static long PruneWorld(SnapshotStore store, RollbackOptions options, ISet<string> pendingSnaps)
        => PruneManaged(store, options, pendingSnaps);

    /// <summary>
    /// 清理会话时一并删它的伴生模组日志段：只删确定属于它的模组会话（时间线里登记的 JournalSessions，
    /// 以及旧握手下与启动器会话 id 相同的那一个），还被保留的会话引用着的不删。删不掉（游戏开着）留到下次。
    /// </summary>
    private static void PruneJournals(SnapshotStore store, List<SessionRecord> removed, IEnumerable<SessionRecord> kept)
    {
        if (removed.Count == 0) return;
        string journalDir;
        try
        {
            journalDir = JournalReader.JournalDir(store.WorldPath);
            if (!Directory.Exists(journalDir)) return;
        }
        catch (Exception)
        {
            return;
        }
        HashSet<string> stillUsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (SessionRecord s in kept)
        {
            stillUsed.Add(s.Id);
            foreach (string j in s.JournalSessions) stillUsed.Add(j);
        }
        foreach (SessionRecord s in removed)
        {
            foreach (string id in s.JournalSessions.Concat(new[] { s.Id }).Distinct(StringComparer.Ordinal))
            {
                if (stillUsed.Contains(id)) continue;
                try { JournalReader.DeleteSession(journalDir, id); } catch (Exception) { }
            }
        }
    }
}
