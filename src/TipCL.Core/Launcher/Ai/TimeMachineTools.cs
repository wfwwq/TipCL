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
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Ai;

/// <summary>时光机工具的实现在这里(ToolRunner.TimeMachine.cs 只做分发)。</summary>
public static class TimeMachineTools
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
    /// 「游戏正在运行」的判定。默认看 <see cref="LaunchedGames"/> 的登记与 javaw 进程;
    /// 测试注入假值(用完还原),产品路径不要改它。
    /// </summary>
    public static Func<bool> GameRunningProbe { get; set; } = DefaultGameRunning;

    /// <summary>这个工具会不会写存档(游戏运行中一律拒绝)。</summary>
    public static bool IsWriteTool(string name) => name is "rollback_operations" or "undo_rollback";

    /// <summary>写工具永不记「本对话都允许」:每次回滚都要先看清预览再点(与 restore_save_backup 同口径)。</summary>
    public static bool NeverAlwaysAllow(string tool) => IsWriteTool(tool);

    /// <summary>执行入口(ToolRunner.TimeMachine.cs 调它)。</summary>
    public static object Run(string name, PyDict args, string? defaultInstance) => name switch
    {
        "list_world_sessions" => ListWorldSessions(args, defaultInstance),
        "list_operations" => ListOperations(args, defaultInstance),
        "preview_rollback" => PreviewRollback(args, defaultInstance),
        "rollback_operations" => Rollback(args, defaultInstance),
        "undo_rollback" => UndoRollback(args, defaultInstance),
        _ => Fail("unknown_tool", "没有这个工具: " + name),
    };

    // ───────────────────────────── 读:会话 / 操作 ─────────────────────────────

    /// <summary>list_world_sessions:某实例或某存档的时间线会话(最近在前)。</summary>
    public static PyDict ListWorldSessions(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        (List<string> worlds, PyDict? error) = Worlds(inst, Py.Strip(Py.S(args.Get("world"))));
        if (error != null)
        {
            return error;
        }
        List<object> rows = new List<object>();
        foreach (string world in worlds)
        {
            foreach (SessionRecord session in RollbackService.Sessions(inst.path, world))
            {
                rows.Add(SessionRow(world, session));
            }
        }
        string message = rows.Count > 0
            ? ""
            : worlds.Count == 0
                ? "这个实例还没有存档（saves 下没有 level.dat）"
                : "这些存档还没有时间线会话：时光机从下一次启动游戏开始记录";
        return PyDict.Of(
            "ok", true,
            "instance", inst.name,
            "worlds", worlds.Cast<object>().ToList(),
            "sessions", rows,
            "message", message);
    }

    /// <summary>list_operations:一个会话(或整个存档 / 整个实例)里可回滚的操作。</summary>
    public static PyDict ListOperations(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        string sessionId = Py.Strip(Py.S(args.Get("session")));
        (List<string> worlds, PyDict? error) = Worlds(inst, Py.Strip(Py.S(args.Get("world"))));
        if (error != null)
        {
            return error;
        }
        List<object> rows = new List<object>();
        List<string> found = new List<string>();
        foreach (string world in worlds)
        {
            foreach (SessionRecord index in RollbackService.Sessions(inst.path, world))
            {
                if (sessionId.Length > 0 && index.Id != sessionId)
                {
                    continue;
                }
                SessionRecord full = RollbackService.Session(inst.path, world, index.Id) ?? index;
                found.Add(index.Id);
                foreach (WorldOperation op in full.Operations)
                {
                    rows.Add(OperationRow(world, full, op));
                }
            }
        }
        if (sessionId.Length > 0 && found.Count == 0)
        {
            var (allWorlds, _) = Worlds(inst, "");
            List<string> ids = allWorlds
                .SelectMany(w => RollbackService.Sessions(inst.path, w).Select(s => s.Id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return Fail("session_not_found", "没有这个会话：" + sessionId + "；先用 list_world_sessions 看可用的会话", "sessions", ids.Cast<object>().ToList());
        }
        string message = rows.Count > 0
            ? ""
            : sessionId.Length > 0
                ? "这个会话没有可回滚的操作（可能没有检测到方块变化）"
                : "这些存档还没有可回滚的操作：先用 list_world_sessions 看有没有会话";
        return PyDict.Of(
            "ok", true,
            "instance", inst.name,
            "worlds", worlds.Cast<object>().ToList(),
            "sessions", found.Distinct(StringComparer.Ordinal).Cast<object>().ToList(),
            "operations", rows,
            "message", message);
    }

    // ───────────────────────────── 读:预览 ─────────────────────────────

    /// <summary>preview_rollback:只算不写(RollbackService.Preview)。</summary>
    public static PyDict PreviewRollback(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        PyDict? error = SelectOperations(inst, args, out Selection? selection);
        if (error != null || selection == null)
        {
            return error ?? Fail("unknown", "选不出要回滚的操作");
        }
        return PreviewSelected(inst, selection, ModeOf(args));
    }

    // ───────────────────────────── 写:回滚 / 撤销回滚 ─────────────────────────────

    /// <summary>rollback_operations:先预览,再 Apply(确认卡在 ToolRunner 的执行前;游戏运行中被分发层拒绝)。</summary>
    public static PyDict Rollback(PyDict args, string? defaultInstance)
    {
        Instance inst = ResolveInstance(args, defaultInstance);
        PyDict? error = SelectOperations(inst, args, out Selection? selection);
        if (error != null || selection == null)
        {
            return error ?? Fail("unknown", "选不出要回滚的操作");
        }
        return ApplySelected(inst, selection, ModeOf(args), undoneSession: "");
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
        return ApplySelected(inst, selection, "skip", undoneSession: selection.Sessions[0].Id);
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
        PyDict result = PreviewSelected(inst, selection, "skip");
        result["undone_session"] = selection.Sessions[0].Id;
        return result;
    }

    /// <summary>最近一次回滚会话 → 选中它自己的操作(撤销 = 把这些改动再回滚一次)。</summary>
    private static PyDict? LastRollback(Instance inst, PyDict args, out Selection? selection)
    {
        selection = null;
        (List<string> worlds, PyDict? error) = Worlds(inst, Py.Strip(Py.S(args.Get("world"))));
        if (error != null)
        {
            return error;
        }
        SessionRecord? target = null;
        string targetWorld = "";
        foreach (string world in worlds)
        {
            foreach (SessionRecord session in RollbackService.Sessions(inst.path, world))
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
        if (target == null)
        {
            List<object> recent = worlds
                .SelectMany(w => RollbackService.Sessions(inst.path, w).Take(5).Select(s => s.Id))
                .Cast<object>()
                .ToList();
            return Fail("no_rollback_session", "这些存档里还没有回滚记录，没有可撤销的回滚；可以先用 list_operations 看要回滚哪些操作", "sessions", recent);
        }
        SessionRecord full = RollbackService.Session(inst.path, targetWorld, target.Id) ?? target;
        if (full.Operations.Count == 0)
        {
            return Fail("nothing_to_do", "最近一次回滚（会话 " + full.Id + "）没有留下可回滚的操作记录，撤销不了；回滚前的整档备份在 " + Saves.BackupsDir(inst));
        }
        Selection sel = new Selection { World = targetWorld };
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

    /// <summary>选中的一批操作(可能跨同一存档的多个会话,不能跨存档)。</summary>
    private sealed class Selection
    {
        public string World = "";
        public List<SessionRecord> Sessions = new List<SessionRecord>();
        public List<(SessionRecord Session, WorldOperation Op)> Ops = new List<(SessionRecord, WorldOperation)>();
        public List<(string SessionId, List<string> OpIds)> BySession = new List<(string, List<string>)>();
    }

    /// <summary>按 id 找到操作,并归到各自的会话(带会话前缀的 id 直接定位;裸 id 重名时报歧义)。</summary>
    private static PyDict? SelectOperations(Instance inst, PyDict args, out Selection? selection)
    {
        selection = null;
        List<string> ids = OperationIds(args);
        if (ids.Count == 0)
        {
            return Fail("bad_arguments", "缺少 operations（要回滚的操作 id 列表，从 list_operations 拿）");
        }
        (List<string> worlds, PyDict? error) = Worlds(inst, Py.Strip(Py.S(args.Get("world"))));
        if (error != null)
        {
            return error;
        }

        // 操作 id → 出现过的会话(索引里的操作不带 Changes,够用来定位;后面再 LoadFull)。
        List<SessionRecord> sessions = new List<SessionRecord>();
        Dictionary<string, List<(string World, SessionRecord Session)>> byId = new(StringComparer.Ordinal);
        Dictionary<string, (string World, SessionRecord Session)> bySessionId = new(StringComparer.Ordinal);
        foreach (string world in worlds)
        {
            foreach (SessionRecord session in RollbackService.Sessions(inst.path, world))
            {
                sessions.Add(session);
                bySessionId[session.Id] = (world, session);
                foreach (WorldOperation op in session.Operations)
                {
                    if (!byId.TryGetValue(op.Id, out var places))
                    {
                        byId[op.Id] = places = new List<(string, SessionRecord)>();
                    }
                    places.Add((world, session));
                }
            }
        }

        List<(string World, string SessionId, string OpId)> hits = new();
        List<string> missing = new List<string>();
        List<object> ambiguous = new List<object>();
        foreach (string raw in ids)
        {
            int hash = raw.IndexOf('#');
            if (hash > 0 && bySessionId.TryGetValue(raw.Substring(0, hash), out var named))
            {
                string opId = raw.Substring(hash + 1);
                if (named.Session.Operations.All(o => o.Id != opId))
                {
                    missing.Add(raw);
                    continue;
                }
                hits.Add((named.World, named.Session.Id, opId));
                continue;
            }
            if (!byId.TryGetValue(raw, out var found) || found.Count == 0)
            {
                missing.Add(raw);
                continue;
            }
            List<(string World, SessionRecord Session)> distinct = found
                .GroupBy(p => (p.World, p.Session.Id))
                .Select(g => g.First())
                .ToList();
            if (distinct.Count > 1)
            {
                ambiguous.Add(PyDict.Of(
                    "id", raw,
                    "matches", distinct.Select(p => (object)(p.World + "/" + p.Session.Id)).ToList()));
                continue;
            }
            hits.Add((distinct[0].World, distinct[0].Session.Id, raw));
        }

        if (ambiguous.Count > 0)
        {
            return Fail("ambiguous_operations",
                "这些操作 id 在多个会话里都有，不知道回滚哪一个；请传 list_operations 返回的带会话前缀的 id（会话id#操作id）",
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

        List<string> hitWorlds = hits.Select(h => h.World).Distinct(StringComparer.Ordinal).ToList();
        if (hitWorlds.Count > 1)
        {
            return Fail("operations_span_worlds",
                "这些操作分布在多个存档（" + string.Join("、", hitWorlds) + "），一次只能回滚一个存档；请用 world 指定",
                "worlds", hitWorlds.Cast<object>().ToList());
        }

        Selection sel = new Selection { World = hitWorlds[0] };
        foreach (IGrouping<string, (string World, string SessionId, string OpId)> group in
                 hits.GroupBy(h => h.SessionId, StringComparer.Ordinal))
        {
            SessionRecord? full = RollbackService.Session(inst.path, sel.World, group.Key);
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
        RollbackPlan plan = BuildPlan(inst.path, selection, mode);
        BlockStateTable table = RollbackService.TableFor(RollbackService.StoreFor(inst.path, selection.World));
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
            "backup_dir", Saves.BackupsDir(inst),
            "message", message);
        if (confidence == Confidence.Low)
        {
            result["warning"] = LowConfidenceHint + "；回滚前先向用户说明这是自动识别或未记录的变化。";
        }
        return result;
    }

    /// <summary>执行回滚(RollbackService.Apply):整档备份 → 写回 → 登记撤销会话。</summary>
    private static PyDict ApplySelected(Instance inst, Selection selection, string mode, string undoneSession)
    {
        RollbackPlan plan = BuildPlan(inst.path, selection, mode);
        if (plan.Writes.Count == 0 && plan.EntityWrites.Count == 0 && plan.FileWrites.Count == 0)
        {
            return plan.ConflictCount > 0
                ? Fail("nothing_to_do", "这些改动现在都成了冲突（回滚后又被改过），mode=skip 不会写任何东西；用户同意覆盖后用 mode=force 再试")
                : Fail("nothing_to_do", "这些操作现在没有可写入的改动（可能已经回滚过）");
        }
        RollbackApplyResult applied = RollbackService.Apply(inst, selection.World, plan, null, null);
        if (!applied.Ok)
        {
            return Fail("rollback_failed",
                "写回失败：" + string.Join("; ", applied.Errors) + "；回滚前的整档备份仍在 " + Saves.BackupsDir(inst),
                "blocks_written", (long)applied.BlocksWritten);
        }
        string undoId = applied.UndoSessionId;
        string names = string.Join("、", selection.Ops.Select(o => o.Op.Name).Where(n => n.Length > 0).Distinct());
        string message = "已回滚 " + selection.Ops.Count + " 个操作" + (names.Length > 0 ? "（" + names + "）" : "")
                         + "：写回 " + applied.BlocksWritten + " 块、" + applied.EntitiesWritten + " 只实体（"
                         + applied.EntityChunksWritten + " 个实体区块）、" + applied.FilesWritten + " 个玩家数据文件，跳过 "
                         + plan.ConflictCount + " 处冲突，影响 " + plan.AffectedChunks + " 个区块（"
                         + applied.RegionsTouched + " 个方块 region、" + applied.EntityRegionsTouched
                         + " 个实体 region）。回滚前已把整个存档备份到 " + Saves.BackupsDir(inst) + "。";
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
            "backup_dir", Saves.BackupsDir(inst),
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

    /// <summary>每个会话单独 Preview(避免 op id 重名串会话),再合并成一份计划。</summary>
    private static RollbackPlan BuildPlan(string gameDir, Selection selection, string mode)
    {
        List<RollbackPlan> plans = new List<RollbackPlan>();
        foreach ((string sessionId, List<string> opIds) in selection.BySession)
        {
            plans.Add(RollbackService.Preview(gameDir, selection.World, opIds, mode, sessionId));
        }
        RollbackPlan merged = new RollbackPlan { ConflictMode = NormalizeMode(mode) };
        HashSet<(string, int, int)> chunks = new HashSet<(string, int, int)>();
        foreach (RollbackPlan plan in plans)
        {
            merged.OperationIds.AddRange(plan.OperationIds);
            merged.Writes.AddRange(plan.Writes);
            merged.EntityWrites.AddRange(plan.EntityWrites);
            merged.FileWrites.AddRange(plan.FileWrites);
            merged.Conflicts.AddRange(plan.Conflicts);
            merged.EntityConflicts.AddRange(plan.EntityConflicts);
            merged.FileConflicts.AddRange(plan.FileConflicts);
            merged.AlreadyDone += plan.AlreadyDone;
            foreach (PlannedWrite write in plan.Writes)
            {
                chunks.Add((write.Change.Dimension ?? Dimensions.Overworld, write.Change.ChunkX, write.Change.ChunkZ));
            }
            foreach (PlannedEntityWrite write in plan.EntityWrites)
            {
                chunks.Add((write.Change.Dimension ?? Dimensions.Overworld, write.Change.ChunkX, write.Change.ChunkZ));
            }
            foreach (RollbackConflict conflict in plan.Conflicts)
            {
                chunks.Add((conflict.Change.Dimension ?? Dimensions.Overworld, conflict.Change.ChunkX, conflict.Change.ChunkZ));
            }
            foreach (EntityRollbackConflict conflict in plan.EntityConflicts)
            {
                chunks.Add((conflict.Change.Dimension ?? Dimensions.Overworld, conflict.Change.ChunkX, conflict.Change.ChunkZ));
            }
        }
        merged.OperationIds = merged.OperationIds.Distinct(StringComparer.Ordinal).ToList();
        merged.AffectedChunks = chunks.Count;
        return merged;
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

    /// <summary>world 参数 → 候选世界列表;写了但不存在时报错并列出可用的世界。</summary>
    private static (List<string> Worlds, PyDict? Error) Worlds(Instance inst, string want)
    {
        List<string> all = RollbackService.ListWorlds(inst.path);
        if (want.Length == 0)
        {
            return (all, null);
        }
        string? hit = all.FirstOrDefault(w => string.Equals(w, want, StringComparison.OrdinalIgnoreCase));
        if (hit == null)
        {
            return (all, Fail("world_not_found",
                "没有叫「" + want + "」的存档（世界）。可用的世界："
                + (all.Count == 0 ? "（这个实例还没有存档）" : string.Join("、", all.Take(20)))
                + "；先用 list_world_sessions 看有哪些世界",
                "worlds", all.Cast<object>().ToList()));
        }
        return (new List<string> { hit }, null);
    }

    private static PyDict Fail(string code, string message, params object[] pairs)
    {
        PyDict result = PyDict.Of("ok", false, "error", code, "message", message);
        for (int i = 0; i + 1 < pairs.Length; i += 2)
        {
            result[(string)pairs[i]] = pairs[i + 1];
        }
        return result;
    }

    // ───────────────────────────── 游戏运行中 ─────────────────────────────

    /// <summary>
    /// 默认判定:本启动器登记的游戏进程还活着,或系统里有 javaw(非 Windows 上再看 java 的命令行是不是 Minecraft)。
    /// 存疑时按「没在运行」处理:真正写回时还会抢 session.lock,被占用会失败并提示退出游戏。
    /// </summary>
    public static bool DefaultGameRunning()
    {
        try
        {
            if (LaunchedGames.Alive().Count > 0)
            {
                return true;
            }
            foreach (Process process in Process.GetProcessesByName("javaw"))
            {
                using (process)
                {
                    if (!process.HasExited)
                    {
                        return true;
                    }
                }
            }
            if (!OperatingSystem.IsWindows())
            {
                foreach (Process process in Process.GetProcessesByName("java"))
                {
                    using (process)
                    {
                        if (!process.HasExited && Cmdline(process.Id).Contains("net.minecraft", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // 进程枚举失败不该挡住回滚:session.lock 那一层还守着。
        }
        return false;
    }

    private static string Cmdline(int pid)
    {
        try
        {
            string path = "/proc/" + pid.ToString(CultureInfo.InvariantCulture) + "/cmdline";
            return File.Exists(path) ? File.ReadAllText(path).Replace('\0', ' ') : "";
        }
        catch (Exception)
        {
            return "";
        }
    }
}
