// 来源选择（混合方案 §5）：每个会话独立判断，第一个满足的规则胜出。
// 用户可以在会话详情里强制 auto / snapshot / companion；强制只影响展示与后续回滚，不改存档。
using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Core.Launcher.Rollback.Companion;

namespace TipCL.Core.Launcher.Rollback;

public enum SourcePreference
{
    Auto = 0,
    Snapshot = 1,
    Companion = 2,
}

public sealed class SourceSelection
{
    public SourceKind Source = SourceKind.SnapshotDiff;
    public SessionHealth Health = SessionHealth.Unverified;
    public string Reason = "";
    public SourceAvailability Availability = SourceAvailability.No("");
    /// <summary>外部会话：有日志但 TipCL 没有 Base 快照，只能只读展示，不能离线回滚到会话前。</summary>
    public bool External;
    /// <summary>判定时读到的日志（Build 阶段可直接复用，避免重复解压）。</summary>
    public JournalSession? Journal;
    public JournalIndexCheck? IndexCheck;

    public bool UseCompanion => Source == SourceKind.CompanionLog;
}

public static class SourceSelector
{
    /// <summary>
    /// 按 §5 的顺序判断。注入了模组且日志完整 → 日志；日志不完整 → 日志 + 对账补差；
    /// 日志报错 / 版本不认识 / 没注入 → 快照；有日志没 Base → 外部会话（只读）。
    /// </summary>
    public static SourceSelection Select(WorldRef world, SessionStub stub, SourcePreference preference = SourcePreference.Auto,
        BlockStateTable? table = null, JournalSession? journal = null, JournalIndexCheck? indexCheck = null)
    {
        stub ??= new SessionStub();
        world ??= new WorldRef();

        string worldDir = SnapshotDiffSource.ResolveWorldDir(world);
        string journalDir = JournalReader.JournalDir(worldDir);
        bool sessionMatch = !string.IsNullOrEmpty(stub.SessionId) && JournalReader.HasJournal(journalDir, stub.SessionId);
        bool anyJournal = JournalReader.HasAnyJournal(journalDir);
        bool externalCandidate = string.IsNullOrEmpty(stub.BaseSnapshot);
        bool hasJournal = journal != null
            ? journal.Exists
            : sessionMatch || (anyJournal && externalCandidate);

        if (preference == SourcePreference.Snapshot)
        {
            return new SourceSelection
            {
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Reason = "用户指定：快照识别",
                Availability = SourceAvailability.Yes("快照 diff"),
                Journal = journal,
            };
        }

        if (preference == SourcePreference.Companion && !hasJournal)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = SessionHealth.Unverified,
                Reason = stub.CompanionInjected
                    ? "用户指定精确记录，但本次没有找到伴生模组日志"
                    : "用户指定精确记录，但没有注入伴生模组",
                Availability = SourceAvailability.No("没有可读的伴生模组日志"),
            };
        }

        if (journal == null && hasJournal)
        {
            string? sessionId = sessionMatch
                ? stub.SessionId
                : JournalReader.LocateSession(journalDir, null, stub.StartMs);
            if (!string.IsNullOrEmpty(sessionId))
            {
                try { journal = JournalReader.Read(journalDir, sessionId, table ?? BlockStateTable.Shared, null); }
                catch (Exception) { journal = null; }
            }
            if (journal != null && !journal.Exists) journal = null;
        }

        if (journal == null || !journal.Exists)
        {
            return new SourceSelection
            {
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Reason = stub.CompanionInjected
                    ? "已注入伴生模组，但没有找到本次会话的日志，退回快照识别"
                    : "没有注入伴生模组，使用快照识别",
                Availability = SourceAvailability.Yes("快照 diff"),
            };
        }

        indexCheck ??= JournalReader.VerifyIndex(journal);
        bool external = string.IsNullOrEmpty(stub.BaseSnapshot);
        if (external)
        {
            bool ok = journal.HasEnd && !journal.HasError && !journal.FutureVersion && indexCheck.Ok;
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = ok ? SessionHealth.Complete : SessionHealth.Incomplete,
                Reason = "外部会话：世界里有伴生模组日志，但 TipCL 没有这次会话前的快照；只读展示，不能离线回滚到会话前",
                Availability = SourceAvailability.Yes("外部会话日志"),
                External = true,
                Journal = journal,
                IndexCheck = indexCheck,
            };
        }

        if (preference == SourcePreference.Companion)
        {
            bool ok = journal.HasEnd && !journal.HasError && !journal.Incomplete && !journal.FutureVersion && indexCheck.Ok;
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = ok ? SessionHealth.Complete : SessionHealth.Incomplete,
                Reason = "用户指定：精确记录" + (ok ? "" : "（日志不完整）"),
                Availability = SourceAvailability.Yes("伴生模组日志"),
                Journal = journal,
                IndexCheck = indexCheck,
            };
        }

        if (journal.HasError)
        {
            string detail = journal.ErrorCode.Length > 0 ? journal.ErrorCode : "err";
            if (journal.ErrorMessage.Length > 0) detail += ": " + journal.ErrorMessage;
            return new SourceSelection
            {
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Reason = "伴生模组报告错误（" + detail + "），本次退回快照识别",
                Availability = SourceAvailability.Yes("快照 diff"),
                Journal = journal,
                IndexCheck = indexCheck,
            };
        }

        if (journal.FutureVersion || journal.Version <= 0)
        {
            return new SourceSelection
            {
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Reason = journal.FutureVersion
                    ? "日志格式 v" + journal.Version + " 高于本版支持的 v" + JournalReader.CurrentVersion + "，请更新启动器；本次退回快照识别"
                    : "日志缺少可识别的版本，退回快照识别",
                Availability = SourceAvailability.Yes("快照 diff"),
                Journal = journal,
                IndexCheck = indexCheck,
            };
        }

        if (!journal.HasEnd)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = SessionHealth.Incomplete,
                Reason = "日志不完整（缺少 end 记录），按最后一个完整记录切分，交对账补齐",
                Availability = SourceAvailability.Yes("伴生模组日志（不完整）"),
                Journal = journal,
                IndexCheck = indexCheck,
            };
        }

        if (!indexCheck.Ok)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = SessionHealth.Incomplete,
                Reason = "日志摘要校验失败：" + indexCheck.Reason + "；按日志可读部分切分，交对账补齐",
                Availability = SourceAvailability.Yes("伴生模组日志（摘要不一致）"),
                Journal = journal,
                IndexCheck = indexCheck,
            };
        }

        return new SourceSelection
        {
            Source = SourceKind.CompanionLog,
            Health = SessionHealth.Complete,
            Reason = "精确记录（完整日志，摘要校验通过）",
            Availability = SourceAvailability.Yes("伴生模组日志"),
            Journal = journal,
            IndexCheck = indexCheck,
        };
    }
}
