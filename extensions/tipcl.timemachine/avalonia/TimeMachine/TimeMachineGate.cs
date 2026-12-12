// 时光机对话框的纯逻辑（不碰 Avalonia 控件，测试直接调）：
//   · TimeMachineGate：写入口忙碌闸 + 刷新代际号 + 关窗取消（双击不会触发两次、关窗后不再弹窗、并发刷新只认最后一次）；
//   · TimeMachineActions：按钮可用性的状态表；
//   · TimeMachineWorldState：游戏运行 / 世界占用（WorldInUse）/ 时光机忙碌（WorldLocks）/ world-id 安全（WorldId.Check）一次探测；
//   · TimeMachineText：忙碌横幅 / 回滚成功与失败 / 会话风险提示的如实文案；
//   · TimeMachineKeys：「会话/操作」复合键（不同会话的操作 id 都叫 op-1、op-2）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;

namespace TipCL.App.Pages.Version.TimeMachine;

/// <summary>
/// 对话框的写入口闸门。全部在 UI 线程上用：写入口（回滚 / 撤销 / 还原 / 删除会话 / AI 挑选）第一句调 <see cref="TryEnter"/>，
/// 拿不到就直接返回。刷新领 <see cref="NextGeneration"/>，回来用 <see cref="IsCurrent"/> 判断结果还要不要。
/// </summary>
internal sealed class TimeMachineGate : IDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private string _busy = "";
    private int _generation;
    private bool _closed;

    /// <summary>对话框已关：之后算完的计划不再弹冲突框 / 确认卡。</summary>
    public bool Closed => _closed;

    public bool Busy => _busy.Length > 0;

    /// <summary>当前占着闸的动作（状态栏用）。</summary>
    public string BusyAction => _busy;

    public int Generation => _generation;

    /// <summary>关窗即取消：传给后台计算，关了就不再继续（写回本身不接受取消，写一半停下更糟）。</summary>
    public CancellationToken Token => _cts.Token;

    /// <summary>闸门开关变化（按钮要跟着置灰 / 恢复）。</summary>
    public event Action? Changed;

    public bool TryEnter(string action)
    {
        if (_closed || _busy.Length > 0) return false;
        _busy = string.IsNullOrEmpty(action) ? "busy" : action;
        Changed?.Invoke();
        return true;
    }

    public void Exit()
    {
        if (_busy.Length == 0) return;
        _busy = "";
        Changed?.Invoke();
    }

    /// <summary>每次刷新领一个号；慢的那次回来发现号变了就丢掉结果。</summary>
    public int NextGeneration() => ++_generation;

    public bool IsCurrent(int generation) => !_closed && generation == _generation;

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _generation++;
        try
        {
            _cts.Cancel();
        }
        catch (Exception)
        {
        }
        Changed = null;
    }

    public void Dispose() => Close();
}

/// <summary>底部按钮与会话行入口的可用性。</summary>
internal readonly struct TimeMachineActionState
{
    public readonly bool Preview;
    public readonly bool Apply;
    public readonly bool Undo;

    /// <summary>还原到快照 / 恢复本局开始前 / 恢复未完成的回滚（会写存档）。</summary>
    public readonly bool Restore;

    /// <summary>删除会话（会写时光机仓库）。</summary>
    public readonly bool Cleanup;

    public TimeMachineActionState(bool preview, bool apply, bool undo, bool restore, bool cleanup)
    {
        Preview = preview;
        Apply = apply;
        Undo = undo;
        Restore = restore;
        Cleanup = cleanup;
    }
}

internal static class TimeMachineActions
{
    /// <param name="selected">已勾选的可回滚操作数</param>
    /// <param name="hasRollback">时间线里有回滚会话（可撤销）</param>
    /// <param name="blocked">游戏在跑 / 世界被占用 / world-id 不安全：不能写存档</param>
    /// <param name="worldBusy">世界正被时光机占用（WorldLocks：整理时间线 / 别处的回滚或快照）</param>
    /// <param name="dialogBusy">本对话框有写入口在跑</param>
    /// <param name="loading">正在读时间线</param>
    public static TimeMachineActionState Compute(int selected, bool hasRollback, bool blocked, bool worldBusy, bool dialogBusy, bool loading)
    {
        bool idle = !dialogBusy && !loading;
        bool writable = idle && !blocked && !worldBusy;
        return new TimeMachineActionState(
            preview: selected > 0 && idle && !worldBusy,
            apply: selected > 0 && writable,
            undo: hasRollback && writable,
            restore: writable,
            cleanup: idle && !worldBusy);
    }
}

/// <summary>一次探测的世界状态（后台线程算，UI 线程展示）。</summary>
internal sealed class TimeMachineWorldState
{
    public bool GameRunning;

    /// <summary>世界文件正被占用（<see cref="WorldInUse.Check"/>：Windows 试开独占、Linux 扫 /proc）。</summary>
    public bool InUse;
    public string InUseReason = "";

    /// <summary>时光机自己在用这个世界（整理时间线 / 回滚 / 拍快照）。</summary>
    public bool Busy;
    public string BusyPurpose = "";

    /// <summary>world-id 检查认为时间线不属于这份世界（复制品 / 分不清）。</summary>
    public bool IdUnsafe;
    public string IdReason = "";

    /// <summary>不能写存档（不含时光机自己忙：那个单独显示「正在…」并在结束后自动刷新）。</summary>
    public bool Blocked => GameRunning || InUse || IdUnsafe;

    /// <summary>给用户的一句话（按优先级）。</summary>
    public string Hint
    {
        get
        {
            if (GameRunning) return I18nCore.Tr("游戏运行中，请先退出游戏");
            if (InUse)
            {
                string msg = I18nCore.Tr("存档正被占用，请先退出游戏");
                return InUseReason.Length == 0 ? msg : msg + "（" + InUseReason + "）";
            }
            if (IdUnsafe) return I18nCore.Tr("这份世界的时间线不能用来回档：{reason}").Replace("{reason}", IdReason);
            if (Busy) return TimeMachineText.BusyTitle(BusyPurpose);
            return "";
        }
    }

    /// <summary>
    /// 探测一次（会读文件系统，Linux 上还要扫 /proc：不要在 UI 线程上调，测试除外）。
    /// 占用判定一律走 <see cref="WorldInUse.Check"/>：Linux 上 .NET 的 FileShare.None 是 flock，与 Java 的 fcntl 锁互不冲突，光试开 session.lock 拦不住。
    /// </summary>
    public static TimeMachineWorldState Probe(string worldDir, bool gameRunning)
    {
        TimeMachineWorldState s = new() { GameRunning = gameRunning };
        try
        {
            if (System.IO.Directory.Exists(worldDir) && WorldInUse.Check(worldDir, null, out string reason))
            {
                s.InUse = true;
                s.InUseReason = reason;
            }
        }
        catch (Exception ex)
        {
            s.InUse = true;
            s.InUseReason = ex.Message;
        }
        ReadBusy(s, worldDir);
        try
        {
            WorldIdCheck check = WorldId.Check(worldDir);
            if (!check.SafeToRollback)
            {
                s.IdUnsafe = true;
                s.IdReason = check.Reason.Length > 0 ? check.Reason : check.Status.ToString();
            }
        }
        catch (Exception)
        {
            // 登记表读不出来：不拦（与 Core 的 Missing 同口径）
        }
        return s;
    }

    /// <summary>只重读忙碌状态（内存里的 WorldLocks，可以在 UI 线程调）。</summary>
    public static void ReadBusy(TimeMachineWorldState s, string worldDir)
    {
        try
        {
            s.Busy = WorldLocks.IsBusy(worldDir);
            s.BusyPurpose = s.Busy ? WorldLocks.BusyPurpose(worldDir) : "";
        }
        catch (Exception)
        {
            s.Busy = false;
            s.BusyPurpose = "";
        }
    }
}

internal static class TimeMachineText
{
    /// <summary>世界忙碌时的横幅标题：用途来自 WorldLocks.BusyPurpose（已翻译，如「整理上一局的时间线」「回滚写回」）。</summary>
    public static string BusyTitle(string? purpose)
    {
        string p = (purpose ?? "").Trim();
        return p.Length == 0
            ? I18nCore.Tr("这个世界正被时光机占用…")
            : I18nCore.Tr("正在{purpose}…").Replace("{purpose}", p);
    }

    public static string BusyDetail() => I18nCore.Tr("完成后会自动刷新；期间不能回档、撤销、还原或删除会话。");

    /// <summary>
    /// 写回失败的正文：Core 返回的全部 Errors（含是否已自动还原、备份 zip 在哪）+ 日志回调里的提示 + 备份路径。一条都不丢。
    /// </summary>
    public static string ApplyFailure(RollbackApplyResult result, IEnumerable<string>? logs)
    {
        List<string> lines = new();
        void Add(string? l)
        {
            if (!string.IsNullOrWhiteSpace(l) && !lines.Contains(l!)) lines.Add(l!);
        }
        foreach (string e in result.Errors) Add(e);
        foreach (string l in logs ?? Array.Empty<string>()) Add(l);
        if (lines.Count == 0) lines.Add(I18nCore.Tr("写回没有完成，原因未知。"));
        lines.Add("");
        lines.Add(result.Restored
            ? I18nCore.Tr("已自动还原：存档与回档前一致。")
            : I18nCore.Tr("没有自动还原：如果存档有异常，请用回档前的整档备份恢复。"));
        if (result.BackupPath.Length > 0)
            lines.Add(I18nCore.Tr("回档前的整档备份在：{path}").Replace("{path}", result.BackupPath));
        return string.Join("\n", lines);
    }

    /// <summary>写回成功的正文：只有登记成了撤销会话才说「可在时间线里撤销」。</summary>
    public static string ApplySuccess(RollbackApplyResult result)
    {
        List<string> lines = new();
        if (result.UndoSessionId.Length > 0)
        {
            lines.Add(I18nCore.Tr("已备份，可在时间线里撤销。"));
        }
        else
        {
            lines.Add(I18nCore.Tr("已写入，但没能登记撤销；需要恢复时请用整档备份。"));
            if (result.BackupPath.Length > 0)
                lines.Add(I18nCore.Tr("回档前的整档备份在：{path}").Replace("{path}", result.BackupPath));
        }
        lines.Add(I18nCore.Tr("写入 {n} 块，涉及 {k} 个区块。")
            .Replace("{n}", result.BlocksWritten.ToString("N0", CultureInfo.InvariantCulture))
            .Replace("{k}", result.RegionsTouched.ToString(CultureInfo.InvariantCulture)));
        if (result.EntityChunksWritten > 0 || result.FilesWritten > 0)
        {
            lines.Add(I18nCore.Tr("实体 {e} 个区块、玩家数据 {f} 个文件。")
                .Replace("{e}", result.EntityChunksWritten.ToString(CultureInfo.InvariantCulture))
                .Replace("{f}", result.FilesWritten.ToString(CultureInfo.InvariantCulture)));
        }
        return string.Join("\n", lines);
    }

    /// <summary>会话头要醒目提示的风险（已翻译）：异常退出、diff 不完整、游戏版本变过、Core 写的 Warnings。</summary>
    public static List<string> SessionWarnings(SessionRecord session)
    {
        List<string> list = new();
        if (session.Crashed) list.Add(I18nCore.Tr("本局异常退出（游戏崩溃或被强制结束）：可以用「恢复本局开始前」整体退回。"));
        if (session.DiffIncomplete) list.Add(I18nCore.Tr("变化不完整：有区域文件或区块读不出被跳过，那里的改动看不到、也回滚不了。"));
        if (session.VersionChanged)
        {
            string from = session.GameVersion.Length > 0 ? session.GameVersion : session.DataVersion.ToString(CultureInfo.InvariantCulture);
            string to = session.HeadGameVersion.Length > 0 ? session.HeadGameVersion : session.HeadDataVersion.ToString(CultureInfo.InvariantCulture);
            list.Add(I18nCore.Tr("这一局里游戏版本变过（{from} → {to}）：回档会写回旧版本的数据。").Replace("{from}", from).Replace("{to}", to));
        }
        foreach (string w in session.Warnings)
        {
            if (!string.IsNullOrWhiteSpace(w) && !list.Contains(w)) list.Add(w);
        }
        return list;
    }

    /// <summary>时间段文字（会话头 / 确认卡里标明是哪一局）。秒或毫秒都认。</summary>
    public static string TimeRange(long start, long end)
    {
        long a0 = TimeUnits.ToSeconds(start);
        long b0 = TimeUnits.ToSeconds(end);
        if (a0 <= 0) return "";
        DateTimeOffset a = DateTimeOffset.FromUnixTimeSeconds(a0).ToLocalTime();
        DateTimeOffset b = b0 > 0 ? DateTimeOffset.FromUnixTimeSeconds(b0).ToLocalTime() : a;
        return a.Date == b.Date
            ? a.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) + "–" + b.ToString("HH:mm", CultureInfo.InvariantCulture)
            : a.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) + " – " + b.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>确认卡里的「哪个会话（时间）的哪些操作」：每个会话一行，按会话时间从早到晚，每行最多列 6 个操作名。</summary>
    public static List<string> SelectionLines(IEnumerable<SessionRecord> sessions, IEnumerable<(string SessionId, string OperationId)> pairs)
    {
        Dictionary<string, List<string>> bySession = new(StringComparer.Ordinal);
        foreach ((string sid, string opId) in pairs)
        {
            if (!bySession.TryGetValue(sid, out List<string>? ids)) bySession[sid] = ids = new List<string>();
            if (!ids.Contains(opId)) ids.Add(opId);
        }
        List<string> lines = new();
        foreach (SessionRecord s in sessions.OrderBy(x => TimeUnits.ToSeconds(x.StartedAt)))
        {
            if (!bySession.TryGetValue(s.Id, out List<string>? ids)) continue;
            List<string> names = new();
            foreach (string id in ids)
            {
                WorldOperation? op = s.Operations.FirstOrDefault(o => o.Id == id);
                string n = op == null ? id : (op.Name.Length > 0 ? op.Name : I18nCore.Tr("未命名操作"));
                names.Add(n);
            }
            string shown = string.Join("、", names.Take(6)) + (names.Count > 6 ? I18nCore.Tr(" 等 {n} 个").Replace("{n}", names.Count.ToString(CultureInfo.InvariantCulture)) : "");
            string head = s.IsRollback ? I18nCore.Tr("回滚会话 {time}") : I18nCore.Tr("会话 {time}");
            lines.Add(head.Replace("{time}", TimeRange(s.StartedAt, s.EndedAt)) + "：" + shown);
        }
        return lines;
    }

    /// <summary>字节数文字（空间占用用）。</summary>
    public static string Size(long bytes)
    {
        if (bytes < 1024) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
        string[] units = { "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = -1;
        while (v >= 1024.0 && i < units.Length - 1)
        {
            v /= 1024.0;
            i++;
        }
        return v.ToString(v >= 100.0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[i];
    }
}

/// <summary>「会话/操作」复合键。会话 id 里没有「/」（s20261206-142438-123-abcd）。AI 候选用 Core 同款的「会话#操作」。</summary>
internal static class TimeMachineKeys
{
    public static string Of(string sessionId, string opId) => (sessionId ?? "") + "/" + (opId ?? "");

    public static bool TrySplit(string key, out string sessionId, out string opId)
        => TrySplitOn(key, '/', out sessionId, out opId);

    /// <summary>给 AI 候选的 id：与 RollbackPlan.OperationIds / AI 工具同一个「会话#操作」写法。</summary>
    public static string AiId(string sessionId, string opId) => (sessionId ?? "") + "#" + (opId ?? "");

    public static bool TrySplitAi(string id, out string sessionId, out string opId)
        => TrySplitOn(id, '#', out sessionId, out opId);

    private static bool TrySplitOn(string key, char sep, out string sessionId, out string opId)
    {
        sessionId = "";
        opId = "";
        if (string.IsNullOrEmpty(key)) return false;
        int i = key.IndexOf(sep);
        if (i <= 0 || i == key.Length - 1) return false;
        sessionId = key.Substring(0, i);
        opId = key.Substring(i + 1);
        return true;
    }

    /// <summary>勾选（复合键集合）拍平成按会话时间从早到晚的 (会话, 操作) 列表；只保留仍在时间线里、可回档的操作。</summary>
    public static List<(string SessionId, string OperationId)> Flatten(IEnumerable<SessionRecord> sessions, ICollection<string> selected)
    {
        List<(string, string)> list = new();
        foreach (SessionRecord s in (sessions ?? Array.Empty<SessionRecord>()).OrderBy(x => TimeUnits.ToSeconds(x.StartedAt)))
        {
            if (s.External) continue;
            foreach (WorldOperation op in s.Operations)
            {
                if (selected.Contains(Of(s.Id, op.Id))) list.Add((s.Id, op.Id));
            }
        }
        return list;
    }
}
