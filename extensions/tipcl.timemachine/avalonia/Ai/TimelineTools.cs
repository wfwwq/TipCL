// AI-timemachine:时光机（选择性回档）的 AI / MCP 工具(§14 / 混合方案 §10)。
//   list_world_sessions / list_operations / preview_rollback / rollback_operations / undo_rollback。
// i18n:ignore-file —— 本文件的中文都是给模型看的(schema 的 description 在 Tools.cs;这里是结果与错误),
// 界面上能看到的标签与确认卡预览在 TimeMachinePreview.cs,那边一律走 I18nCore.Tr。
//
// 分工(与 AI-perf-saves 同一写法):
//   · 本类 = 纯静态的「算 / 做」,只经 RollbackService(Sessions / Session / Preview / Apply);
//   · ToolRunner.TimeMachine.cs = 执行分发;
//   · TimeMachinePreview.cs = 标签与确认卡预览(会写多少块 / 备份到哪 / 冲突怎么处理 / 游戏运行中会失败)。
//
// 操作 id 的口径:时间线里的 op id 是每个会话各自编号的(op-1、op-2…),同一个世界多个会话会重名。
// 所以对外的 id 一律是「会话id#操作id」,回滚时再拆开、按会话过滤去调 RollbackService.Preview
// (它多了个可选的 sessionId 参数,默认行为不变)。模型照抄 list_operations 的 id 就不会回错会话。
// 会话 id 本身也可能跨世界重名(复制过的实例 / 存档):索引按「游戏目录 + 世界 + 会话」建,
// 不传 world / version 又命中多个世界时报歧义,不默默挑一个(D-P1-8)。
//
// 版本隔离(A9):时间线仓库在「游戏目录/backups/timemachine」下,而游戏目录与启动时 BeginSession 用的一致 ——
// VersionSettings.GameDir(实例, 版本):isolation 为 all / saves / mods 时是 versions/<版本>,否则是实例根目录。
// 所以候选游戏目录 = 实例根目录 + 每个已安装版本的 GameDir(去重);传了 version 就只看那个版本的 GameDir。
// 回滚 / 预览都按存档所在的游戏目录(GameDirOf)走:RollbackService.PreviewSelection / Apply(inst, gameDir, …) 的
// gameDir 重载让写回、整档备份、撤销会话都落在同一个游戏目录里(不再造「换 path 的 Instance」视图)。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Sync;

namespace TipCL.Core.Launcher.Ai;

/// <summary>时光机工具的实现在这里(ToolRunner.TimeMachine.cs 只做分发)。</summary>
internal static class TimelineTools
{
    /// <summary>本包注册的工具名(声明顺序)。</summary>
    public static readonly string[] Names =
    {
        "list_world_sessions", "list_operations", "preview_rollback", "rollback_operations", "undo_rollback",
    };

    /// <summary>写工具在游戏运行中回给人的错误码(混合方案 §10:needs_game_closed)。</summary>
    public const string NeedsGameClosed = "needs_game_closed";

    /// <summary>Low 置信度操作的提示(§10:自动识别 / 未记录的变化,建议先预览)。</summary>
    public const string LowConfidenceHint = "这是自动识别/未记录的变化，建议先预览";

    /// <summary>
    /// 「游戏正在运行」判定的测试替身:非 null 时直接用它的结果(测试注入,用完还原);
    /// 产品路径保持 null,走 <see cref="DefaultGameRunning(Instance)"/> 的按实例探测。
    /// </summary>
    public const string WorldBusy = "world_busy";

    /// <summary>一次最多选多少个操作(防模型塞进几千个 id 把预览拖死)。</summary>
    public const int MaxOperations = 200;

    /// <summary>这个工具会不会写存档(游戏运行中一律拒绝)。</summary>
    public static bool IsWriteTool(string name) => name is "rollback_operations" or "undo_rollback";

    /// <summary>写工具永不记「本对话都允许」:每次回滚都要先看清预览再点(与 restore_save_backup 同口径)。</summary>
    public static bool NeverAlwaysAllow(string tool) => IsWriteTool(tool);

    /// <summary>
    /// D-P1-6:这个工具在**任何**权限档位下都必须由用户点确认(yolo / bypassPermissions / acceptEdits / auto / build /
    /// edit / dontAsk、「不询问」开关、allow 规则、「本对话都允许」都不能放行;plan 档与显式 deny 规则仍然拒绝)。
    /// ToolRunner 的裁决与执行闸门按它短路。
    /// </summary>
    public static bool AlwaysConfirm(string tool) => IsWriteTool(tool);

    /// <summary>执行入口(ToolRunner.TimeMachine.cs 调它)。写工具先过「游戏是否在运行」。</summary>
    public static object Run(string name, PyDict args, string? defaultInstance)
    {
        try { return RunCore(name, args, defaultInstance); }
        catch (TimeoutException ex)
        {
            return Fail(WorldBusy, "时光机正在整理/回滚中：" + ex.Message);
        }
    }

    private static object RunCore(string name, PyDict args, string? defaultInstance)
    {
        args ??= new PyDict();
        // 游戏开着时存档还在被写:回滚会被游戏下一次自动保存盖掉,region 文件也可能写坏。
        // 读取与预览不拦:预览只读 Head,游戏在跑时看到的就是当前状态。
        if (IsWriteTool(name) && GameRunning(ResolveInstance(args, defaultInstance)))
        {
            return Fail(NeedsGameClosed, "检测到这个实例的游戏正在运行：存档还在被写入，请先退出游戏，再回滚或撤销回滚");
        }
        return name switch
        {
            "list_world_sessions" => ListWorldSessions(args, defaultInstance),
            "list_operations" => ListOperations(args, defaultInstance),
            "preview_rollback" => PreviewRollback(args, defaultInstance),
            "rollback_operations" => Rollback(args, defaultInstance),
            "undo_rollback" => UndoRollback(args, defaultInstance),
            _ => Fail("unknown_tool", "没有这个工具: " + name),
        };
    }

    // ───────────────────────────── 读:会话 / 操作 ─────────────────────────────

    /// <summary>list_world_sessions:某实例或某存档的时间线会话(最近在前)。</summary>
    public static PyDict ListWorldSessions(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        (List<WorldTarget> worlds, PyDict? error) = Worlds(inst, args);
        if (error != null)
        {
            return error;
        }
        List<object> rows = new List<object>();
        foreach (WorldTarget world in worlds)
        {
            foreach (SessionRecord session in RollbackService.Sessions(world.Dir.GameDir, world.World))
            {
                PyDict row = SessionRow(world.World, session);
                TagRow(row, world.Dir);
                rows.Add(row);
            }
        }
        string message = rows.Count > 0
            ? ""
            : worlds.Count == 0
                ? "这个实例还没有存档（saves 下没有 level.dat）"
                : "这些存档还没有时间线会话：时光机从下一次启动游戏开始记录";
        PyDict result = PyDict.Of(
            "ok", true,
            "instance", inst.name,
            "worlds", WorldNames(worlds),
            "locations", Locations(worlds),
            "sessions", rows,
            "message", message);
        AddDuplicateSessionWarning(result, worlds);
        return result;
    }

    /// <summary>list_operations:一个会话(或整个存档 / 整个实例)里可回滚的操作。</summary>
    public static PyDict ListOperations(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        string sessionId = Py.Strip(Py.S(args.Get("session")));
        (List<WorldTarget> worlds, PyDict? error) = Worlds(inst, args);
        if (error != null)
        {
            return error;
        }
        List<object> rows = new List<object>();
        List<string> found = new List<string>();
        foreach (WorldTarget world in worlds)
        {
            foreach (SessionRecord index in RollbackService.Sessions(world.Dir.GameDir, world.World))
            {
                if (sessionId.Length > 0 && index.Id != sessionId)
                {
                    continue;
                }
                SessionRecord full = RollbackService.Session(world.Dir.GameDir, world.World, index.Id) ?? index;
                found.Add(index.Id);
                foreach (WorldOperation op in full.Operations)
                {
                    PyDict row = OperationRow(world.World, full, op);
                    TagRow(row, world.Dir);
                    rows.Add(row);
                }
            }
        }
        if (sessionId.Length > 0 && found.Count == 0)
        {
            var (allWorlds, _) = Worlds(inst, PyDict.Of("version", args.Get("version")));
            List<string> ids = allWorlds
                .SelectMany(w => RollbackService.Sessions(w.Dir.GameDir, w.World).Select(s => s.Id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return Fail("session_not_found", "没有这个会话：" + sessionId + "；先用 list_world_sessions 看可用的会话", "sessions", ids.Cast<object>().ToList());
        }
        string message = rows.Count > 0
            ? ""
            : sessionId.Length > 0
                ? "这个会话没有可回滚的操作（可能没有检测到方块变化）"
                : "这些存档还没有可回滚的操作：先用 list_world_sessions 看有没有会话";
        PyDict result = PyDict.Of(
            "ok", true,
            "instance", inst.name,
            "worlds", WorldNames(worlds),
            "locations", Locations(worlds),
            "sessions", found.Distinct(StringComparer.Ordinal).Cast<object>().ToList(),
            "operations", rows,
            "message", message);
        AddDuplicateSessionWarning(result, worlds);
        return result;
    }

    // ───────────────────────────── 读:预览 ─────────────────────────────

    /// <summary>preview_rollback:只算不写(RollbackService.Preview)。</summary>
    public static PyDict PreviewRollback(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        PyDict? bad = CheckMode(args);
        if (bad != null)
        {
            return bad;
        }
        PyDict? error = SelectOperations(inst, args, out Selection? selection);
        if (error != null || selection == null)
        {
            return error ?? Fail("unknown", "选不出要回滚的操作");
        }
        return Tag(PreviewSelected(inst, selection, ModeOf(args)), selection);
    }

    // ───────────────────────────── 写:回滚 / 撤销回滚 ─────────────────────────────

    /// <summary>rollback_operations:先预览,再 Apply(确认卡在 ToolRunner 的执行前;游戏运行中被 Run 入口拒绝)。</summary>
    public static PyDict Rollback(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        PyDict? bad = CheckMode(args);
        if (bad != null)
        {
            return bad;
        }
        PyDict? error = SelectOperations(inst, args, out Selection? selection);
        if (error != null || selection == null)
        {
            return error ?? Fail("unknown", "选不出要回滚的操作");
        }
        PyDict? guard = WriteGuard(inst, selection);
        if (guard != null)
        {
            return guard;
        }
        return Tag(ApplySelected(inst, selection, ModeOf(args), undoneSession: ""), selection);
    }

    /// <summary>undo_rollback:找最近一次 IsRollback 会话,按它再回滚一次。</summary>
    public static PyDict UndoRollback(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        PyDict? error = LastRollback(inst, args, out Selection? selection);
        if (error != null || selection == null)
        {
            return error ?? Fail("unknown", "找不到可撤销的回滚");
        }
        PyDict? guard = WriteGuard(inst, selection);
        if (guard != null)
        {
            return guard;
        }
        return Tag(ApplySelected(inst, selection, "skip", undoneSession: selection.Sessions[0].Id), selection);
    }

    /// <summary>undo_rollback 的只读预览(确认卡用):同一个目标会话,不写盘。</summary>
    public static PyDict PreviewUndo(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        PyDict? error = LastRollback(inst, args, out Selection? selection);
        if (error != null || selection == null)
        {
            return error ?? Fail("unknown", "找不到可撤销的回滚");
        }
        PyDict result = Tag(PreviewSelected(inst, selection, "skip"), selection);
        result["undone_session"] = selection.Sessions[0].Id;
        return result;
    }

    /// <summary>最近一次回滚会话 → 选中它自己的操作(撤销 = 把这些改动再回滚一次)。</summary>
    private static PyDict? LastRollback(Instance inst, PyDict args, out Selection? selection)
    {
        selection = null;
        (List<WorldTarget> worlds, PyDict? error) = Worlds(inst, args);
        if (error != null)
        {
            return error;
        }
        // 指定了 world 却在多个游戏目录(不同隔离版本)里都有同名存档:不知道撤销哪一个,报歧义。
        if (Py.Strip(Py.S(args.Get("world"))).Length > 0
            && worlds.Select(w => w.Dir.GameDir).Distinct(PathComparer).Count() > 1)
        {
            return Fail("world_ambiguous",
                "存档「" + worlds[0].World + "」在多个游戏目录里都有（" + string.Join("、", worlds.Select(Label))
                + "），不知道撤销哪一个；请用 version 指定版本",
                "locations", Locations(worlds));
        }
        SessionRecord? target = null;
        WorldTarget? targetWorld = null;
        foreach (WorldTarget world in worlds)
        {
            foreach (SessionRecord session in RollbackService.Sessions(world.Dir.GameDir, world.World))
            {
                if (!session.IsRollback)
                {
                    continue;
                }
                if (target == null || session.EndedAt > target.EndedAt)
                {
                    target = session;
                    targetWorld = world;
                }
            }
        }
        if (target == null || targetWorld == null)
        {
            List<object> recent = worlds
                .SelectMany(w => RollbackService.Sessions(w.Dir.GameDir, w.World).Take(5).Select(s => s.Id))
                .Cast<object>()
                .ToList();
            return Fail("no_rollback_session", "这些存档里还没有回滚记录，没有可撤销的回滚；可以先用 list_operations 看要回滚哪些操作", "sessions", recent);
        }
        SessionRecord full = RollbackService.Session(targetWorld.Dir.GameDir, targetWorld.World, target.Id) ?? target;
        if (full.Operations.Count == 0)
        {
            return Fail("nothing_to_do", "最近一次回滚（会话 " + full.Id + "，存档 " + Label(targetWorld)
                + "）没有留下可回滚的操作记录，撤销不了；回滚前的整档备份在 " + Path.Combine(targetWorld.Dir.GameDir, Saves.BACKUP_DIR_NAME));
        }
        Selection sel = new Selection { World = targetWorld.World, Dir = targetWorld.Dir };
        sel.Sessions.Add(full);
        sel.BySession.Add((full.Id, full.Operations.Select(o => o.Id).ToList()));
        foreach (WorldOperation op in full.Operations)
        {
            sel.Ops.Add((full, op));
        }
        selection = sel;
        return null;
    }

    // ───────────────────────────── 预览 / 写回的共同部分 ─────────────────────────────

    /// <summary>选中的一批操作(可能跨同一存档的多个会话,不能跨存档、不能跨游戏目录)。</summary>
    private sealed class Selection
    {
        public string World = "";
        /// <summary>存档所在的游戏目录(实例根或隔离版本目录)。</summary>
        public GameDirInfo Dir = new GameDirInfo();
        public List<SessionRecord> Sessions = new List<SessionRecord>();
        public List<(SessionRecord Session, WorldOperation Op)> Ops = new List<(SessionRecord, WorldOperation)>();
        public List<(string SessionId, List<string> OpIds)> BySession = new List<(string, List<string>)>();
    }

    /// <summary>
    /// 按 id 找到操作,并归到各自的会话。索引键是「游戏目录 + 世界 + 会话」:
    /// 带会话前缀的 id 在唯一的会话里定位;会话 id 或裸操作 id 命中多个世界 / 多个会话时报歧义(D-P1-8)。
    /// </summary>
    private static PyDict? SelectOperations(Instance inst, PyDict args, out Selection? selection)
    {
        selection = null;
        List<string> ids = OperationIds(args);
        if (ids.Count == 0)
        {
            return Fail("bad_arguments", "缺少 operations（要回滚的操作 id 列表，从 list_operations 拿）");
        }
        if (ids.Count > MaxOperations)
        {
            return Fail("bad_arguments", "一次最多回滚 " + MaxOperations + " 个操作，这次传了 " + ids.Count + " 个；请分批");
        }
        (List<WorldTarget> worlds, PyDict? error) = Worlds(inst, args);
        if (error != null)
        {
            return error;
        }

        // 操作 id / 会话 id → 出现过的(世界, 会话)(索引里的操作不带 Changes,够用来定位;后面再 LoadFull)。
        List<SessionRecord> sessions = new List<SessionRecord>();
        Dictionary<string, List<(WorldTarget World, SessionRecord Session)>> byId = new(StringComparer.Ordinal);
        Dictionary<string, List<(WorldTarget World, SessionRecord Session)>> bySessionId = new(StringComparer.Ordinal);
        foreach (WorldTarget world in worlds)
        {
            foreach (SessionRecord session in RollbackService.Sessions(world.Dir.GameDir, world.World))
            {
                sessions.Add(session);
                if (!bySessionId.TryGetValue(session.Id, out var sameId))
                {
                    bySessionId[session.Id] = sameId = new List<(WorldTarget, SessionRecord)>();
                }
                sameId.Add((world, session));
                foreach (WorldOperation op in session.Operations)
                {
                    if (!byId.TryGetValue(op.Id, out var places))
                    {
                        byId[op.Id] = places = new List<(WorldTarget, SessionRecord)>();
                    }
                    places.Add((world, session));
                }
            }
        }

        List<(WorldTarget World, string SessionId, string OpId)> hits = new();
        List<string> missing = new List<string>();
        List<object> ambiguous = new List<object>();
        bool sessionAmbiguous = false;
        foreach (string raw in ids)
        {
            int hash = raw.IndexOf('#');
            if (hash > 0 && bySessionId.TryGetValue(raw.Substring(0, hash), out var named))
            {
                List<(WorldTarget World, SessionRecord Session)> owners = DistinctPlaces(named);
                if (owners.Count > 1)
                {
                    sessionAmbiguous = true;
                    ambiguous.Add(PyDict.Of(
                        "id", raw,
                        "matches", owners.Select(p => (object)(Label(p.World) + "/" + p.Session.Id)).ToList()));
                    continue;
                }
                string opId = raw.Substring(hash + 1);
                if (owners[0].Session.Operations.All(o => o.Id != opId))
                {
                    missing.Add(raw);
                    continue;
                }
                hits.Add((owners[0].World, owners[0].Session.Id, opId));
                continue;
            }
            if (!byId.TryGetValue(raw, out var found) || found.Count == 0)
            {
                missing.Add(raw);
                continue;
            }
            List<(WorldTarget World, SessionRecord Session)> distinct = DistinctPlaces(found);
            if (distinct.Count > 1)
            {
                ambiguous.Add(PyDict.Of(
                    "id", raw,
                    "matches", distinct.Select(p => (object)(Label(p.World) + "/" + p.Session.Id)).ToList()));
                continue;
            }
            hits.Add((distinct[0].World, distinct[0].Session.Id, raw));
        }

        if (ambiguous.Count > 0)
        {
            return Fail("ambiguous_operations",
                sessionAmbiguous
                    ? "这些会话 id 在多个存档（或不同版本目录下的同名存档）里都有，不知道回滚哪一个；请用 world（必要时再加 version）指定存档"
                    : "这些操作 id 在多个会话里都有，不知道回滚哪一个；请传 list_operations 返回的带会话前缀的 id（会话id#操作id），必要时再用 world / version 指定存档",
                "matches", ambiguous);
        }
        if (missing.Count > 0)
        {
            List<object> available = sessions
                .SelectMany(s => s.Operations.Select(op => (object)(s.Id + "#" + op.Id + " (" + op.Name + ")")))
                .Take(40)
                .ToList();
            return Fail("operations_not_found",
                "没找到这些操作：" + string.Join("、", missing) + "；先用 list_operations 看可用的 id",
                "available", available);
        }

        List<WorldTarget> hitWorlds = hits.Select(h => h.World).GroupBy(w => w.Key, PathComparer).Select(g => g.First()).ToList();
        if (hitWorlds.Count > 1)
        {
            if (hitWorlds.Select(w => w.World).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
            {
                return Fail("world_ambiguous",
                    "这些操作分属不同游戏目录下的同名存档（" + string.Join("、", hitWorlds.Select(Label)) + "），一次只能回滚一个；请用 version 指定版本",
                    "locations", Locations(hitWorlds));
            }
            return Fail("operations_span_worlds",
                "这些操作分布在多个存档（" + string.Join("、", hitWorlds.Select(Label)) + "），一次只能回滚一个存档；请用 world 指定",
                "worlds", hitWorlds.Select(w => (object)w.World).ToList());
        }

        Selection sel = new Selection { World = hitWorlds[0].World, Dir = hitWorlds[0].Dir };
        foreach (IGrouping<string, (WorldTarget World, string SessionId, string OpId)> group in
                 hits.GroupBy(h => h.SessionId, StringComparer.Ordinal))
        {
            SessionRecord? full = RollbackService.Session(sel.Dir.GameDir, sel.World, group.Key);
            if (full == null)
            {
                continue;
            }
            List<string> opIds = group.Select(h => h.OpId).Distinct(StringComparer.Ordinal).ToList();
            List<WorldOperation> ops = full.Operations.Where(o => opIds.Contains(o.Id, StringComparer.Ordinal)).ToList();
            if (ops.Count == 0)
            {
                continue;
            }
            sel.Sessions.Add(full);
            sel.BySession.Add((full.Id, ops.Select(o => o.Id).ToList()));
            foreach (WorldOperation op in ops)
            {
                sel.Ops.Add((full, op));
            }
        }
        if (sel.Ops.Count == 0)
        {
            return Fail("operations_not_found", "没找到这些操作；先用 list_operations 看可用的 id");
        }
        selection = sel;
        return null;
    }

    /// <summary>预览(每个会话单独 Preview,再合并;跨会话时 chunk 数按并集重算)。</summary>
    private static PyDict PreviewSelected(Instance inst, Selection selection, string mode)
    {
        string gameDir = GameDirOf(inst, selection);
        RollbackPlan plan = BuildPlan(gameDir, selection, mode);
        BlockStateTable table = RollbackService.TableFor(RollbackService.StoreFor(gameDir, selection.World));
        List<object> opRows = new List<object>();
        foreach ((SessionRecord session, WorldOperation op) in selection.Ops)
        {
            opRows.Add(OperationRow(selection.World, session, op));
        }
        List<object> conflicts = new List<object>();
        foreach (RollbackConflict conflict in plan.Conflicts.Take(10))
        {
            BlockChange change = conflict.Change;
            conflicts.Add(PyDict.Of(
                "dimension", change.Dimension,
                "x", (long)change.X,
                "y", (long)change.Y,
                "z", (long)change.Z,
                "current", conflict.HeadState < 0 ? "（区块不存在）" : table.Get(conflict.HeadState),
                "expected", table.Get(change.Before)));
        }
        string source = SourceName(selection);
        Confidence confidence = MinConfidence(selection);
        string message = !plan.HasWork
            ? "这些操作现在没有可写入的改动（可能已经回滚过）"
            : "将写回 " + plan.Writes.Count + " 块、" + plan.EntityWrites.Count + " 个实体区块、"
              + plan.FileWrites.Count + " 个玩家数据文件，跳过 " + plan.AlreadyDone
              + " 处已经是目标状态的，冲突 " + plan.ConflictCount + " 处";
        PyDict result = PyDict.Of(
            "ok", true,
            "world", selection.World,
            "sessions", selection.Sessions.Select(s => (object)s.Id).ToList(),
            "operations", opRows,
            "writes", (long)plan.Writes.Count,
            "entity_writes", (long)plan.EntityWrites.Count,
            "file_writes", (long)plan.FileWrites.Count,
            "already_done", (long)plan.AlreadyDone,
            "conflicts", (long)plan.ConflictCount,
            "affected_chunks", (long)plan.AffectedChunks,
            "conflict_mode", plan.ConflictMode,
            "conflicts_preview", conflicts,
            "source", source,
            "confidence", ConfidenceName(confidence),
            "backup_dir", BackupsDirOf(gameDir),
            "message", message);
        DescribePlan(result, gameDir, selection, plan); // ai:三类冲突分项、force 会覆盖多少、是否动玩家数据(D-P1-7)
        if (confidence == Confidence.Low)
        {
            result["warning"] = LowConfidenceHint + "；回滚前先向用户说明这是自动识别或未记录的变化。";
        }
        return result;
    }

    /// <summary>执行回滚(RollbackService.Apply):整档备份 → 写回 → 登记撤销会话。</summary>
    private static PyDict ApplySelected(Instance inst, Selection selection, string mode, string undoneSession)
    {
        string gameDir = GameDirOf(inst, selection);
        string backupDir = BackupsDirOf(gameDir);
        RollbackPlan plan = BuildPlan(gameDir, selection, mode);
        if (plan.Writes.Count == 0 && plan.EntityWrites.Count == 0 && plan.FileWrites.Count == 0)
        {
            return plan.ConflictCount > 0
                ? Fail("nothing_to_do", plan.ForceRefused > 0
                    ? "这些改动现在都成了冲突（回滚后又被改过），其中 " + plan.ForceRefused + " 处来自日志不完整的会话、不允许强制覆盖；不会写任何东西"
                    : "这些改动现在都成了冲突（回滚后又被改过），mode=skip 不会写任何东西；用户同意覆盖后用 mode=force 再试")
                : Fail("nothing_to_do", "这些操作现在没有可写入的改动（可能已经回滚过）");
        }
        // 存档在隔离版本目录时按显式 gameDir 写回 / 备份 / 登记撤销会话(与启动时 BeginSession 的 gameDir 一致)
        RollbackApplyResult applied = RollbackService.Apply(inst, gameDir, selection.World, plan, null, null);
        if (!applied.Ok)
        {
            string backup = applied.BackupPath.Length > 0 ? applied.BackupPath : backupDir;
            string tail = applied.Restored
                ? "；写到一半失败，已自动把动过的文件还原成回滚前的样子（存档未被改动）。整档备份：" + backup
                : "；回滚前的整档备份：" + backup;
            return Fail("rollback_failed",
                "写回失败：" + string.Join("; ", applied.Errors) + tail,
                "blocks_written", applied.Restored ? 0L : (long)applied.BlocksWritten,
                "restored", applied.Restored,
                "backup_path", applied.BackupPath);
        }
        string undoId = applied.UndoSessionId;
        string names = string.Join("、", selection.Ops.Select(o => o.Op.Name).Where(n => n.Length > 0).Distinct());
        string message = "已回滚 " + selection.Ops.Count + " 个操作" + (names.Length > 0 ? "（" + names + "）" : "")
                         + "：写回 " + applied.BlocksWritten + " 块、" + applied.EntitiesWritten + " 只实体（"
                         + applied.EntityChunksWritten + " 个实体区块）、" + applied.FilesWritten + " 个玩家数据文件，跳过 "
                         + plan.ConflictCount + " 处冲突，影响 " + plan.AffectedChunks + " 个区块（"
                         + applied.RegionsTouched + " 个方块 region、" + applied.EntityRegionsTouched
                         + " 个实体 region）。回滚前已把整个存档备份到 " + backupDir + "。";
        if (plan.ForceRefused > 0)
        {
            message += "另有 " + plan.ForceRefused + " 处来自日志不完整的会话，不允许强制覆盖，已跳过。";
        }
        message += undoId.Length > 0
            ? "已登记撤销会话 " + undoId + "，可用 undo_rollback 撤销。"
            : "这次没能登记撤销会话；要恢复请用备份目录里的 zip。";
        PyDict result = PyDict.Of(
            "ok", true,
            "world", selection.World,
            "operations", selection.Ops.Select(o => (object)(o.Session.Id + "#" + o.Op.Id)).ToList(),
            "blocks_written", (long)applied.BlocksWritten,
            "block_entities", (long)applied.BlockEntitiesWritten,
            "entities_written", (long)applied.EntitiesWritten,
            "entity_chunks", (long)applied.EntityChunksWritten,
            "files_written", (long)applied.FilesWritten,
            "regions", (long)applied.RegionsTouched,
            "entity_regions", (long)applied.EntityRegionsTouched,
            "already_done", (long)plan.AlreadyDone,
            "conflicts_skipped", (long)plan.ConflictCount,
            "affected_chunks", (long)plan.AffectedChunks,
            "backup_dir", backupDir,
            "backup_path", applied.BackupPath,
            "undo_session", undoId,
            "source", SourceName(selection),
            "confidence", ConfidenceName(MinConfidence(selection)),
            "message", message);
        if (undoneSession.Length > 0)
        {
            result["undone_session"] = undoneSession;
        }
        return result;
    }

    /// <summary>
    /// 跨会话一次预览(RollbackService.PreviewSelection):所选变化按位置合并成净变化后再三方比对,
    /// 同一格被多个所选会话改过时回到最早那次之前,结果与参数顺序无关(以前每会话单独预览再拼,force 时后写覆盖先写)。
    /// </summary>
    private static RollbackPlan BuildPlan(string gameDir, Selection selection, string mode)
    {
        List<(string SessionId, string OperationId)> ops = new List<(string, string)>();
        foreach ((string sessionId, List<string> opIds) in selection.BySession)
        {
            foreach (string opId in opIds)
            {
                ops.Add((sessionId, opId));
            }
        }
        return RollbackService.PreviewSelection(gameDir, selection.World, ops, NormalizeMode(mode));
    }

    // ───────────────────────────── 行 / 枚举 / 文案 ─────────────────────────────

    private static PyDict SessionRow(string world, SessionRecord session)
    {
        return PyDict.Of(
            "id", session.Id,
            "world", world,
            "start", IsoSeconds(session.StartedAt),
            "end", IsoSeconds(session.EndedAt),
            "source", SourceName(session.Source),
            "health", HealthName(session.Health),
            "operations", (long)session.Operations.Count,
            "changes", (long)session.ChangeCount,
            "natural", (long)session.NaturalCount,
            "new_chunks", (long)session.NewChunkCount,
            "analyzed", session.Analyzed,
            "rollback", session.IsRollback,
            "rollback_of", session.RollbackOf,
            "note", session.Note);
    }

    private static PyDict OperationRow(string world, SessionRecord session, WorldOperation op)
    {
        PyDict row = PyDict.Of(
            "id", session.Id + "#" + op.Id,
            "op_id", op.Id,
            "session", session.Id,
            "world", world,
            "name", op.Name,
            "kind", op.Kind.ToString(),
            "category", op.Category.ToString(),
            "blocks", (long)op.BlockCount,
            "entities", (long)op.EntityCount,
            "files", (long)op.FileCount,
            "default_selected", op.DefaultSelected,
            "placed", (long)op.Placed,
            "removed", (long)op.Removed,
            "bbox", new List<object>
            {
                (long)op.MinX, (long)op.MinY, (long)op.MinZ,
                (long)op.MaxX, (long)op.MaxY, (long)op.MaxZ,
            },
            "dimension", op.Dimension,
            "source", SourceName(op.Source == SourceKind.CompanionLog ? SourceKind.CompanionLog : session.Source),
            "confidence", ConfidenceName(op.Confidence),
            "player", op.PlayerName ?? "",
            "start", op.StartMs.HasValue ? IsoMilliseconds(op.StartMs.Value) : IsoSeconds(session.StartedAt),
            "end", op.EndMs.HasValue ? IsoMilliseconds(op.EndMs.Value) : IsoSeconds(session.EndedAt));
        if (op.Confidence == Confidence.Low)
        {
            row["hint"] = LowConfidenceHint;
        }
        if (op.Category == BlockCategory.PlayerData)
        {
            row["warning"] = "会影响玩家本人：背包/位置/进度";
        }
        return row;
    }

    private static string SourceName(SourceKind source) => source == SourceKind.CompanionLog ? "CompanionLog" : "SnapshotDiff";

    private static string SourceName(Selection selection)
    {
        List<SourceKind> kinds = selection.Ops
            .Select(o => o.Op.Source == SourceKind.CompanionLog ? SourceKind.CompanionLog : o.Session.Source)
            .Distinct()
            .ToList();
        return kinds.Count == 1 ? SourceName(kinds[0]) : "Mixed";
    }

    private static Confidence MinConfidence(Selection selection)
        => selection.Ops.Count == 0 ? Confidence.Medium : selection.Ops.Min(o => o.Op.Confidence);

    private static string ConfidenceName(Confidence confidence) => confidence switch
    {
        Confidence.High => "High",
        Confidence.Low => "Low",
        _ => "Medium",
    };

    private static string HealthName(SessionHealth health) => health switch
    {
        SessionHealth.Complete => "Complete",
        SessionHealth.Incomplete => "Incomplete",
        SessionHealth.Reconciled => "Reconciled",
        _ => "Unverified",
    };

    private static string IsoSeconds(long seconds)
    {
        if (seconds <= 0)
        {
            return "";
        }
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime()
                .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static string IsoMilliseconds(long milliseconds)
    {
        if (milliseconds <= 0)
        {
            return "";
        }
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime()
                .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return "";
        }
    }

    // ───────────────────────────── 参数 / 实例 / 世界 ─────────────────────────────

    /// <summary>operations 参数:字符串数组;模型偶尔会只传一个字符串,也认。</summary>
    private static List<string> OperationIds(PyDict args)
    {
        List<string> ids = new List<string>();
        if (args.Get("operations") is string single)
        {
            single = Py.Strip(single);
            if (single.Length > 0)
            {
                ids.Add(single);
            }
            return ids;
        }
        foreach (object raw in Py.ListOr(args.Get("operations")))
        {
            string id = Py.Strip(Py.S(raw));
            if (id.Length > 0 && !ids.Contains(id, StringComparer.Ordinal))
            {
                ids.Add(id);
            }
        }
        return ids;
    }

    private static string ModeOf(PyDict args) => NormalizeMode(Py.Lower(Py.Strip(Py.S(args.Get("mode")))));

    private static string NormalizeMode(string mode) => mode == "force" ? "force" : "skip";

    /// <summary>mode 参数只认 skip / force(空 = skip);写错了直接报,别让模型以为自己选了 force。</summary>
    private static PyDict? CheckMode(PyDict args)
    {
        string raw = Py.Lower(Py.Strip(Py.S(args.Get("mode"))));
        if (raw.Length == 0 || raw == "skip" || raw == "force")
        {
            return null;
        }
        return Fail("bad_arguments", "mode 只能是 skip（跳过冲突，默认）或 force（连冲突一起覆盖）；收到的是「" + Py.Slice(raw, null, 40) + "」");
    }

    /// <summary>实例名 → Instance;名字写错时把可用的实例列在报错里(别悄悄落到根目录改错存档)。</summary>
    private static Instance ResolveInstance(PyDict args, string? defaultInstance)
    {
        string name = Py.Strip(Py.S(Py.Or(args.Get("instance"), defaultInstance)));
        List<string> names = Instances.ListInstances().Select(Py.Str).ToList();
        if (name.Length == 0)
        {
            return new Instance(null);
        }
        if (names.Contains(name))
        {
            return new Instance(name);
        }
        throw new ValueError("没有这个实例：「" + name + "」。可用的实例："
                             + (names.Count == 0 ? "（无）" : string.Join("、", names.Take(20))));
    }

    // ───────────────────────────── 版本隔离:游戏目录 / 世界 ─────────────────────────────

    /// <summary>一个可能有时光机时间线的游戏目录。</summary>
    public sealed class GameDirInfo
    {
        /// <summary>空 = 实例根目录(未隔离的版本共用);否则 = 开了隔离的版本 id。</summary>
        public string Version = "";
        public string GameDir = "";
        public bool Isolated => Version.Length > 0;
    }

    /// <summary>一个候选世界:哪个游戏目录下的哪个存档。</summary>
    private sealed class WorldTarget
    {
        public GameDirInfo Dir = new GameDirInfo();
        public string World = "";
        public string Key => NormDir(Path.Combine(Dir.GameDir, "saves", World));
    }

    /// <summary>路径比较:Windows / macOS 的文件系统默认不区分大小写,Linux 区分。</summary>
    private static StringComparer PathComparer
        => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string NormDir(string? path)
    {
        try
        {
            return Path.GetFullPath(path ?? "").TrimEnd('\\', '/');
        }
        catch (Exception)
        {
            return (path ?? "").TrimEnd('\\', '/');
        }
    }

    private static bool SameDir(string a, string b) => PathComparer.Equals(NormDir(a), NormDir(b));

    private static List<string> InstalledVersions(Instance inst)
    {
        try
        {
            return inst.InstalledIds().Select(Py.Str).Where(s => s.Length > 0).ToList();
        }
        catch (Exception)
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// 这个实例实际会被游戏用到的游戏目录(时光机的时间线就在各自的 backups/timemachine 下)。
    /// 规则与启动时 BeginSession 的 gameDir 一致:实例根目录 + 每个已安装版本的 <see cref="VersionSettings.GameDir"/>
    /// (isolation 为 all / saves / mods 时是 versions/&lt;版本&gt;),按完整路径去重,根目录在最前。
    /// </summary>
    public static List<GameDirInfo> GameDirs(Instance inst)
    {
        List<GameDirInfo> dirs = new List<GameDirInfo> { new GameDirInfo { Version = "", GameDir = inst.path } };
        foreach (string id in InstalledVersions(inst))
        {
            string dir;
            try
            {
                dir = VersionSettings.GameDir(inst, id);
            }
            catch (Exception)
            {
                continue;
            }
            if (dirs.Any(d => SameDir(d.GameDir, dir)))
            {
                continue;
            }
            dirs.Add(new GameDirInfo { Version = id, GameDir = dir });
        }
        return dirs;
    }

    /// <summary>version 参数 → 要看的游戏目录(不传 = 全部);写了不存在的版本时报错并列出已安装的版本。</summary>
    private static (List<GameDirInfo> Dirs, PyDict? Error) DirsFor(Instance inst, PyDict args)
    {
        string want = Py.Strip(Py.S(args.Get("version")));
        List<GameDirInfo> all = GameDirs(inst);
        if (want.Length == 0)
        {
            return (all, null);
        }
        List<string> ids = InstalledVersions(inst);
        string? hit = ids.FirstOrDefault(v => v == want) ?? ids.FirstOrDefault(v => string.Equals(v, want, StringComparison.OrdinalIgnoreCase));
        if (hit == null)
        {
            return (new List<GameDirInfo>(), Fail("version_not_found",
                "实例「" + inst.name + "」里没有版本「" + Py.Slice(want, null, 80) + "」。已安装的版本："
                + (ids.Count == 0 ? "（无）" : string.Join("、", ids.Take(30))) + "；不确定就不传 version",
                "versions", ids.Cast<object>().ToList()));
        }
        string dir = VersionSettings.GameDir(inst, hit);
        GameDirInfo info = all.FirstOrDefault(d => SameDir(d.GameDir, dir)) ?? new GameDirInfo { Version = hit, GameDir = dir };
        return (new List<GameDirInfo> { info }, null);
    }

    /// <summary>world / version 参数 → 候选世界;写了但不存在时报错并列出可用的世界(带版本)。</summary>
    private static (List<WorldTarget> Worlds, PyDict? Error) Worlds(Instance inst, PyDict args)
    {
        (List<GameDirInfo> dirs, PyDict? dirError) = DirsFor(inst, args);
        if (dirError != null)
        {
            return (new List<WorldTarget>(), dirError);
        }
        List<WorldTarget> all = new List<WorldTarget>();
        foreach (GameDirInfo dir in dirs)
        {
            foreach (string world in RollbackService.ListWorlds(dir.GameDir))
            {
                all.Add(new WorldTarget { Dir = dir, World = world });
            }
        }
        string want = Py.Strip(Py.S(args.Get("world")));
        if (want.Length == 0)
        {
            return (all, null);
        }
        List<WorldTarget> hits = all.Where(w => w.World == want).ToList();
        if (hits.Count == 0)
        {
            hits = all.Where(w => string.Equals(w.World, want, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (hits.Count == 0)
        {
            return (all, Fail("world_not_found",
                "没有叫「" + Py.Slice(want, null, 80) + "」的存档（世界）。可用的世界："
                + (all.Count == 0 ? "（这个实例还没有存档）" : string.Join("、", all.Select(Label).Take(20)))
                + "；先用 list_world_sessions 看有哪些世界",
                "worlds", WorldNames(all),
                "locations", Locations(all)));
        }
        return (hits, null);
    }

    private static string Label(WorldTarget world)
        => world.Dir.Isolated ? world.World + "（版本 " + world.Dir.Version + "）" : world.World;

    private static string LocationText(GameDirInfo dir)
        => dir.Isolated ? "版本 " + dir.Version + " 的隔离目录" : "实例根目录（未隔离的版本共用）";

    private static List<object> WorldNames(List<WorldTarget> worlds)
        => worlds.Select(w => w.World).Distinct(StringComparer.Ordinal).Cast<object>().ToList();

    private static List<object> Locations(List<WorldTarget> worlds)
        => worlds.Select(w => (object)PyDict.Of("world", w.World, "version", w.Dir.Version, "location", LocationText(w.Dir))).ToList();

    private static void TagRow(PyDict row, GameDirInfo dir) => row["version"] = dir.Version;

    /// <summary>给预览 / 回滚的结果标上存档在哪个游戏目录(哪个版本)。</summary>
    private static PyDict Tag(PyDict result, Selection selection)
    {
        result["version"] = selection.Dir.Version;
        result["save_location"] = LocationText(selection.Dir);
        return result;
    }

    private static List<(WorldTarget World, SessionRecord Session)> DistinctPlaces(List<(WorldTarget World, SessionRecord Session)> places)
        => places.GroupBy(p => p.World.Key + "\n" + p.Session.Id, PathComparer).Select(g => g.First()).ToList();

    /// <summary>同一个会话 id 出现在多个世界里时提醒模型:回滚时要带 world / version,否则会报歧义。</summary>
    private static void AddDuplicateSessionWarning(PyDict result, List<WorldTarget> worlds)
    {
        Dictionary<string, HashSet<string>> owners = new(StringComparer.Ordinal);
        foreach (WorldTarget world in worlds)
        {
            foreach (SessionRecord session in RollbackService.Sessions(world.Dir.GameDir, world.World))
            {
                if (!owners.TryGetValue(session.Id, out HashSet<string>? set))
                {
                    owners[session.Id] = set = new HashSet<string>(StringComparer.Ordinal);
                }
                set.Add(Label(world));
            }
        }
        List<string> dup = owners
            .Where(kv => kv.Value.Count > 1)
            .Select(kv => kv.Key + "（" + string.Join("、", kv.Value) + "）")
            .Take(10)
            .ToList();
        if (dup.Count > 0)
        {
            result["warning"] = "这些会话 id 在多个存档里重复：" + string.Join("；", dup)
                                + "。回滚这些会话里的操作时请同时传 world（必要时再加 version），否则会报歧义";
        }
    }

    /// <summary>
    /// 存档所在的游戏目录(实例根或隔离版本目录 versions/&lt;id&gt;)。预览、写回(RollbackService.Apply 的 gameDir 重载)、
    /// 整档备份目录、撤销会话都按它走,与启动时 BeginSession 的 gameDir 一致。
    /// </summary>
    private static string GameDirOf(Instance inst, Selection selection)
        => selection.Dir.GameDir.Length > 0 ? selection.Dir.GameDir : inst.path;

    /// <summary>回滚前整档备份所在目录(与 Saves.BackupsDir 同口径:&lt;游戏目录&gt;/backups)。</summary>
    private static string BackupsDirOf(string gameDir) => Path.Combine(gameDir, Saves.BACKUP_DIR_NAME);

    // ───────────────────────────── 写之前的守卫 ─────────────────────────────

    /// <summary>写工具执行前:世界正被时光机整理 / 回滚 → world_busy;存档正被游戏占用 → needs_game_closed。</summary>
    private static PyDict? WriteGuard(Instance inst, Selection selection)
        => WorldGuard(inst, selection.World, Path.Combine(selection.Dir.GameDir, "saves", selection.World));

    /// <summary>
    /// FL-10:别的「改世界」的 AI 工具(restore_save_backup 等)共用的写前判定,与时光机写工具同一套:
    /// 这个实例的游戏在运行 → needs_game_closed;世界正被时光机整理 / 回滚 → world_busy;世界正被打开 → needs_game_closed。
    /// 没问题返回 null。<paramref name="worldDir"/> 为空时只做游戏运行判定。
    /// </summary>
    private static PyDict? WorldGuard(Instance inst, string world, string worldDir)
    {
        // 同名世界在别的游戏目录也一起看:isolation=mods 时 versions/<版本>/saves 是指向实例根 saves 的链接,
        // 同一个物理世界会以两条路径出现在 WorldLocks 里。宁可多等一会儿。
        IEnumerable<string> dirs = new[] { worldDir }
            .Concat(GameDirs(inst).Select(d => Path.Combine(d.GameDir, "saves", world)));
        foreach (string dir in dirs.Distinct(PathComparer))
        {
            if (WorldLocks.IsBusy(dir))
            {
                string purpose = WorldLocks.BusyPurpose(dir);
                return Fail(WorldBusy,
                    "时光机正在整理/回滚中：存档「" + world + "」现在正在"
                    + (purpose.Length > 0 ? "「" + purpose + "」" : "处理") + "，请等它完成后再试（一般几秒到几分钟）",
                    "busy", purpose);
            }
        }
        if (WorldOpened(worldDir, out string why))
        {
            return Fail(NeedsGameClosed, "存档「" + world + "」正被占用（" + why + "）：请先退出游戏再改存档");
        }
        return null;
    }

    /// <summary>
    /// 世界级「正被游戏打开」判定:与回滚写回同一个公共判定 <see cref="WorldInUse.Check"/>
    /// (Windows 独占试开 session.lock;Linux 另扫 /proc/&lt;pid&gt;/fd,读不到 fd 的 Minecraft 进程也算占用)。
    /// 判断过程出错按「占用」处理(判不准就拦);fd 读不到的 Java 进程还有 <see cref="DefaultGameRunning(Instance)"/> 的命令行探测兜底。
    /// </summary>
    private static bool WorldOpened(string worldDir, out string reason)
    {
        try
        {
            return WorldInUse.Check(worldDir, null, out reason);
        }
        catch (Exception ex)
        {
            reason = "无法确认存档是否被占用：" + ex.Message;
            return true;
        }
    }

    // ───────────────────────────── 预览的补充说明(D-P1-7) ─────────────────────────────

    /// <summary>
    /// 给预览结果补上:三类冲突分项;mode=force 时会覆盖多少处「后来的改动」(force 下冲突都进了写入,
    /// 只能再按 skip 算一遍拿到真实冲突数);会不会改写玩家数据(背包 / level.dat)。确认卡与模型都读这几项。
    /// </summary>
    private static void DescribePlan(PyDict result, string gameDir, Selection selection, RollbackPlan plan)
    {
        result["block_conflicts"] = (long)plan.Conflicts.Count;
        result["entity_conflicts"] = (long)plan.EntityConflicts.Count;
        result["file_conflicts"] = (long)plan.FileConflicts.Count;
        long blocks = 0, entities = 0, files = 0;
        if (plan.ConflictMode == "force")
        {
            // force 计划里剩下的冲突是强制也写不了的(区块缺失 / 读不出 / 日志不完整不许强制):不算「会覆盖」
            RollbackPlan skip = BuildPlan(gameDir, selection, "skip");
            blocks = Math.Max(0, skip.Conflicts.Count - plan.Conflicts.Count);
            entities = Math.Max(0, skip.EntityConflicts.Count - plan.EntityConflicts.Count);
            files = Math.Max(0, skip.FileConflicts.Count - plan.FileConflicts.Count);
        }
        long overwrites = blocks + entities + files;
        result["overwrites"] = overwrites;
        result["overwrite_blocks"] = blocks;
        result["overwrite_entities"] = entities;
        result["overwrite_files"] = files;
        result["force_refused"] = (long)plan.ForceRefused;
        if (plan.ForceRefused > 0)
        {
            result["force_refused_warning"] = "其中 " + plan.ForceRefused + " 处改动来自日志不完整的会话（伴生模组丢了记录或没写完），"
                                              + "Before 可能不准，不允许强制覆盖，仍按跳过处理";
        }
        if (plan.Notes.Count > 0)
        {
            result["notes"] = plan.Notes.Cast<object>().ToList();
        }
        if (plan.ConflictMode == "force" && overwrites > 0)
        {
            result["force_warning"] = "mode=force 会覆盖 " + overwrites + " 处回滚之后又被改过的地方（方块 " + blocks
                                      + " 处、实体区块 " + entities + " 个、玩家数据文件 " + files
                                      + " 个），这些后来的改动会丢失；必须先向用户说明并征得同意";
        }
        List<PlayerDataChange> touched = plan.FileWrites.Select(w => w.Change)
            .Concat(plan.FileConflicts.Select(c => c.Change))
            .Where(c => c != null)
            .ToList();
        List<object> player = PlayerDataSummary(touched);
        result["player_data"] = player;
        if (player.Count > 0)
        {
            result["player_data_warning"] = "会改写玩家数据（" + string.Join("、", player.Select(p => Py.S(((PyDict)p).Get("label"))))
                                            + "）：背包、位置等会回到当时的状态；回滚前向用户说明";
        }
    }

    /// <summary>玩家数据文件按类别汇总:kind(playerdata / level / advancements / stats)、文件数、给人看的说明。</summary>
    private static List<object> PlayerDataSummary(List<PlayerDataChange> changes)
    {
        List<object> rows = new List<object>();
        foreach (IGrouping<string, PlayerDataChange> group in changes.GroupBy(PlayerKindOf, StringComparer.Ordinal).OrderBy(g => KindOrder(g.Key)))
        {
            long n = group.Select(c => c.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            rows.Add(PyDict.Of("kind", group.Key, "files", n, "label", KindLabel(group.Key)));
        }
        return rows;
    }

    private static string PlayerKindOf(PlayerDataChange change)
    {
        string path = (change.RelativePath ?? "").Replace('\\', '/');
        if (string.Equals(path, "level.dat", StringComparison.OrdinalIgnoreCase))
        {
            return PlayerDataKind.Level;
        }
        return string.IsNullOrEmpty(change.Kind) ? PlayerDataKind.Player : change.Kind;
    }

    private static int KindOrder(string kind) => kind switch
    {
        PlayerDataKind.Player => 0,
        PlayerDataKind.Level => 1,
        PlayerDataKind.Advancements => 2,
        PlayerDataKind.Stats => 3,
        _ => 4,
    };

    private static string KindLabel(string kind) => kind switch
    {
        PlayerDataKind.Player => "背包与位置（playerdata）",
        PlayerDataKind.Level => "level.dat（单人存档房主的背包与位置，以及世界设置）",
        PlayerDataKind.Advancements => "进度（advancements）",
        PlayerDataKind.Stats => "统计（stats）",
        _ => kind,
    };

    private static PyDict Fail(string code, string message, params object[] pairs)
    {
        PyDict result = PyDict.Of("ok", false, "error", code, "message", message);
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            result[(string)pairs[i]] = pairs[i + 1];
        }
        return result;
    }

    private static bool GameRunning(Instance inst) => TimeMachineTools.GameRunningProbe();
    public static bool DefaultGameRunning()
    {
        try
        {
            if (LaunchedGames.Alive().Count > 0) return true;
            foreach (Process process in Process.GetProcessesByName("javaw"))
                using (process) { if (!process.HasExited) return true; }
            return false;
        }
        catch { return true; }
    }
}
