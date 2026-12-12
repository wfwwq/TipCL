// 来源选择（混合方案 §5）：每个会话独立判断，第一个满足的规则胜出。
// 用户可以在会话详情里强制 auto / snapshot / companion；强制只影响展示与后续回滚，不改存档。
// 调用方传 Auto 时，读配置 timemachine.source（存档管理里的「记录模式」）：snapshot / companion 就按它来。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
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
    /// <summary>实际生效的偏好（Auto 时已替换成配置里的值）。</summary>
    public SourcePreference Preference = SourcePreference.Auto;
    /// <summary>这个来源的结果能不能用 force 覆盖冲突（不完整的日志不行）。</summary>
    public bool ForceAllowed = true;

    public bool UseCompanion => Source == SourceKind.CompanionLog;
}

public static class SourceSelector
{
    public const string ConfigKey = "timemachine.source";

    /// <summary>写进会话备注的标记：规划侧看到它就不允许 force（也可以直接调 <see cref="ForceAllowed(SessionRecord)"/>）。</summary>
    public const string NoForceNote = "日志不完整：不允许强制覆盖冲突"; // i18n:ignore(诊断)

    /// <summary>配置里的记录模式；auto / 缺省 / 读不出来都是 Auto。</summary>
    public static SourcePreference ConfiguredPreference()
    {
        try
        {
            return ParsePreference(Py.Str(Py.Or(Config.CONFIG.Get(ConfigKey), "auto")));
        }
        catch (Exception)
        {
            return SourcePreference.Auto;
        }
    }

    public static SourcePreference ParsePreference(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
    {
        "snapshot" => SourcePreference.Snapshot,
        "companion" => SourcePreference.Companion,
        _ => SourcePreference.Auto,
    };

    /// <summary>
    /// 日志来源的会话在不完整时不允许 force：缺记录 / 坏行意味着 Before 可能不对，
    /// 强制覆盖会把错的方块写进存档。规划 / AI 工具在 conflictMode=force 前应该问它。
    /// </summary>
    public static bool ForceAllowed(SessionRecord session)
    {
        if (session == null) return true;
        if (session.Source == SourceKind.CompanionLog && session.Health == SessionHealth.Incomplete) return false;
        return session.Note.IndexOf(NoForceNote, StringComparison.Ordinal) < 0;
    }

    /// <summary>日志能不能当完整精确记录用。</summary>
    public static bool IsComplete(JournalSession journal, JournalIndexCheck indexCheck)
        => journal != null && journal.HasEnd && !journal.HasError && !journal.Incomplete && !journal.FutureVersion
           && journal.Dropped == 0 && journal.ParseErrors == 0 && journal.MissingReferences == 0
           && (indexCheck?.Ok ?? true);

    /// <summary>不完整的具体原因（给 Reason / Note）。</summary>
    public static string IncompleteReason(JournalSession journal, JournalIndexCheck? indexCheck)
    {
        List<string> parts = new List<string>();
        if (journal.Header == null) parts.Add("缺少 hdr"); // i18n:ignore(诊断)
        if (!journal.HasEnd) parts.Add("缺少 end 记录"); // i18n:ignore(诊断)
        if (journal.HasError)
            parts.Add("模组报告错误" + (journal.ErrorCode.Length > 0 ? "（" + journal.ErrorCode + "）" : "") // i18n:ignore(诊断)
                + (journal.ErrorMessage.Length > 0 ? "：" + journal.ErrorMessage : "")); // i18n:ignore(诊断)
        if (journal.FutureVersion) parts.Add("日志格式 v" + journal.Version + " 高于本版支持的 v" + JournalReader.CurrentVersion); // i18n:ignore(诊断)
        if (journal.Dropped > 0) parts.Add("模组丢弃了 " + journal.Dropped + " 条记录"); // i18n:ignore(诊断)
        else if (journal.HasEnd && !journal.DroppedKnown) parts.Add("无法确认是否丢过记录"); // i18n:ignore(诊断)
        if (journal.MissingReferences > 0) parts.Add(journal.MissingReferences + " 条记录缺索引"); // i18n:ignore(诊断)
        if (journal.ParseErrors > journal.MissingReferences) parts.Add((journal.ParseErrors - journal.MissingReferences) + " 条坏行"); // i18n:ignore(诊断)
        if (journal.Segments.Any(s => s.Truncated)) parts.Add("段被截断"); // i18n:ignore(诊断)
        if (indexCheck != null && !indexCheck.Ok) parts.Add("摘要校验失败：" + indexCheck.Reason); // i18n:ignore(诊断)
        return string.Join("，", parts); // i18n:ignore(诊断)
    }

    /// <summary>本会话对应的启动记录（启动参数拼装时写）。</summary>
    public static CompanionLaunchRecord? LaunchRecordFor(WorldRef world, SessionStub stub)
    {
        string gameDir = world?.GameDir ?? "";
        if (gameDir.Length == 0)
        {
            // 没给游戏目录：从世界目录 <游戏目录>/saves/<世界> 推。
            string worldDir = SnapshotDiffSource.ResolveWorldDir(world ?? new WorldRef());
            string? saves = worldDir.Length == 0 ? null : Path.GetDirectoryName(worldDir);
            gameDir = saves == null ? "" : Path.GetDirectoryName(saves) ?? "";
        }
        if (gameDir.Length == 0 || stub == null) return null;
        // pending 记下了令牌：直接按令牌找（同一目录同时开两个游戏时不会拿到另一局的记录）
        if (!string.IsNullOrEmpty(stub.LaunchToken))
        {
            CompanionLaunchRecord? exact = CompanionLaunchRecord.ForLaunch(gameDir, stub.LaunchToken);
            if (exact != null) return exact;
        }
        return CompanionLaunchRecord.ForSession(gameDir, stub.StartMs);
    }

    /// <summary>本会话的 launch 令牌：先看 stub，再看启动记录。</summary>
    public static string LaunchTokenFor(WorldRef world, SessionStub stub)
    {
        if (!string.IsNullOrEmpty(stub?.LaunchToken)) return stub!.LaunchToken;
        return LaunchRecordFor(world, stub!)?.Launch ?? "";
    }

    /// <summary>
    /// 找本会话在世界里对应的模组会话：启动器 id 直接对得上（旧握手）→ launch 令牌 → 时间窗；
    /// 外部会话（没有 Base 快照）取时间上最近的一个。
    /// </summary>
    public static List<string> LocateJournalSessions(WorldRef world, SessionStub stub)
    {
        string journalDir = JournalReader.JournalDir(SnapshotDiffSource.ResolveWorldDir(world));
        if (!Directory.Exists(journalDir)) return new List<string>();
        bool external = string.IsNullOrEmpty(stub.BaseSnapshot);
        if (external)
        {
            string? one = JournalReader.LocateSession(journalDir, stub.SessionId, stub.StartMs);
            return one == null || JournalReader.IsPlaceholderId(one) ? new List<string>() : new List<string> { one };
        }
        long until = stub.EndMs > 0 ? stub.EndMs : TimeUnits.NowMs();
        string launch = LaunchTokenFor(world, stub);
        // For legacy companion sessions the launcher and mod share the precise
        // session ID. Never substitute another session just because its times overlap.
        if (stub.CompanionInjected && launch.Length == 0 && !string.IsNullOrEmpty(stub.SessionId) &&
            !JournalReader.HasJournal(journalDir, stub.SessionId)) return new List<string>();
        List<string> ids = JournalReader.LocateSessions(journalDir, stub.SessionId, launch, stub.StartMs, until);
        if (ids.Count > 0) return ids;
        // 兜底：模组在世界里写的 tipcl/companion-session.json（当前 / 最近一次会话）。令牌对得上，
        // 或没有令牌时开始时间落在本会话的时间窗里，就认它（日志头缺失 / 摘要坏了时仍能找到）。
        CompanionSessionFile? file = CompanionSessionFile.Read(SnapshotDiffSource.ResolveWorldDir(world));
        if (file != null && JournalReader.IsSafeSessionId(file.Session) && !JournalReader.IsPlaceholderId(file.Session)
            && JournalReader.HasJournal(journalDir, file.Session))
        {
            long sinceMs = TimeUnits.ToMs(stub.StartMs);
            bool tokenMatch = launch.Length > 0 && file.Launch == launch;
            bool timeMatch = launch.Length == 0 && file.Launch.Length == 0 && sinceMs > 0 && file.StartMs > 0
                && file.StartMs >= sinceMs - JournalReader.WindowSlackMs && file.StartMs <= TimeUnits.ToMs(until) + JournalReader.WindowSlackMs;
            if (tokenMatch || timeMatch) ids.Add(file.Session);
        }
        return ids;
    }

    /// <summary>
    /// 按 §5 的顺序判断。注入了模组且日志完整 → 日志；日志不完整 → 日志 + 对账补差（禁止 force）；
    /// 日志报错 / 版本不认识 / 没注入 → 快照；有日志没 Base → 外部会话（只读）。
    /// <paramref name="preference"/> 为 Auto 时按配置 timemachine.source。
    /// </summary>
    public static SourceSelection Select(WorldRef world, SessionStub stub, SourcePreference preference = SourcePreference.Auto,
        BlockStateTable? table = null, JournalSession? journal = null, JournalIndexCheck? indexCheck = null)
    {
        stub ??= new SessionStub();
        world ??= new WorldRef();
        if (preference == SourcePreference.Auto) preference = ConfiguredPreference();

        string worldDir = SnapshotDiffSource.ResolveWorldDir(world);
        string journalDir = JournalReader.JournalDir(worldDir);
        CompanionLaunchRecord? launch = LaunchRecordFor(world, stub);
        bool injected = stub.CompanionInjected || (launch?.Injected ?? false);
        string notInjectedReason = !string.IsNullOrEmpty(stub.CompanionReason) ? stub.CompanionReason
            : launch != null && !launch.Injected && launch.Reason.Length > 0 ? launch.Reason : "";

        if (preference == SourcePreference.Snapshot)
        {
            return new SourceSelection
            {
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Reason = "用户指定：快照识别", // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("快照 diff"), // i18n:ignore(诊断)
                Journal = journal,
                Preference = preference,
            };
        }

        List<string> ids = new List<string>();
        if (journal == null)
        {
            ids = LocateJournalSessions(world, stub);
            if (ids.Count > 0)
            {
                try
                {
                    table ??= BlockStateTable.Shared;
                    journal = JournalReader.ReadMerged(journalDir, ids, MergedId(stub, ids), table, null);
                    JournalHandoff.Put(journalDir, ids, table, journal);
                }
                catch (Exception)
                {
                    journal = null;
                }
            }
            if (journal != null && !journal.Exists) journal = null;
        }

        if (journal == null || !journal.Exists)
        {
            if (preference == SourcePreference.Companion)
            {
                return new SourceSelection
                {
                    Source = SourceKind.CompanionLog,
                    Health = SessionHealth.Unverified,
                    Reason = injected
                        ? "用户指定精确记录，但本次没有找到伴生模组日志" // i18n:ignore(诊断)
                        : "用户指定精确记录，但没有注入伴生模组" + (notInjectedReason.Length > 0 ? "（" + notInjectedReason + "）" : ""), // i18n:ignore(诊断)
                    Availability = SourceAvailability.No("没有可读的伴生模组日志"), // i18n:ignore(诊断)
                    Preference = preference,
                };
            }
            return new SourceSelection
            {
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Reason = injected
                    ? "已注入伴生模组，但没有找到本次会话的日志，退回快照识别" // i18n:ignore(诊断)
                    : "没有注入伴生模组，使用快照识别" + (notInjectedReason.Length > 0 ? "（" + notInjectedReason + "）" : ""), // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("快照 diff"), // i18n:ignore(诊断)
                Preference = preference,
            };
        }

        indexCheck ??= JournalReader.VerifyIndex(journal);
        bool complete = IsComplete(journal, indexCheck);
        bool external = string.IsNullOrEmpty(stub.BaseSnapshot);
        if (external)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = complete ? SessionHealth.Complete : SessionHealth.Incomplete,
                Reason = "外部会话：世界里有伴生模组日志，但 TipCL 没有这次会话前的快照；只读展示，不能离线回滚到会话前", // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("外部会话日志"), // i18n:ignore(诊断)
                External = true,
                Journal = journal,
                IndexCheck = indexCheck,
                Preference = preference,
                ForceAllowed = false,
            };
        }

        if (preference == SourcePreference.Companion)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = complete ? SessionHealth.Complete : SessionHealth.Incomplete,
                Reason = "用户指定：精确记录" + (complete ? "" : "（日志不完整：" + IncompleteReason(journal, indexCheck) + "；" + NoForceNote + "）"), // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("伴生模组日志"), // i18n:ignore(诊断)
                Journal = journal,
                IndexCheck = indexCheck,
                Preference = preference,
                ForceAllowed = complete,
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
                Reason = "伴生模组报告错误（" + detail + "），本次退回快照识别", // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("快照 diff"), // i18n:ignore(诊断)
                Journal = journal,
                IndexCheck = indexCheck,
                Preference = preference,
            };
        }

        if (journal.FutureVersion || journal.Version <= 0)
        {
            return new SourceSelection
            {
                Source = SourceKind.SnapshotDiff,
                Health = SessionHealth.Unverified,
                Reason = journal.FutureVersion
                    ? "日志格式 v" + journal.Version + " 高于本版支持的 v" + JournalReader.CurrentVersion + "，请更新启动器；本次退回快照识别" // i18n:ignore(诊断)
                    : "日志缺少可识别的版本，退回快照识别", // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("快照 diff"), // i18n:ignore(诊断)
                Journal = journal,
                IndexCheck = indexCheck,
                Preference = preference,
            };
        }

        if (!journal.HasEnd)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = SessionHealth.Incomplete,
                Reason = "日志不完整（缺少 end 记录），按最后一个完整记录切分，交对账补齐；" + NoForceNote, // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("伴生模组日志（不完整）"), // i18n:ignore(诊断)
                Journal = journal,
                IndexCheck = indexCheck,
                Preference = preference,
                ForceAllowed = false,
            };
        }

        if (!indexCheck.Ok)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = SessionHealth.Incomplete,
                Reason = "日志摘要校验失败：" + indexCheck.Reason + "；按日志可读部分切分，交对账补齐；" + NoForceNote, // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("伴生模组日志（摘要不一致）"), // i18n:ignore(诊断)
                Journal = journal,
                IndexCheck = indexCheck,
                Preference = preference,
                ForceAllowed = false,
            };
        }

        if (!complete)
        {
            return new SourceSelection
            {
                Source = SourceKind.CompanionLog,
                Health = SessionHealth.Incomplete,
                Reason = "日志不完整（" + IncompleteReason(journal, indexCheck) + "），按可读部分切分，交对账补齐；" + NoForceNote, // i18n:ignore(诊断)
                Availability = SourceAvailability.Yes("伴生模组日志（不完整）"), // i18n:ignore(诊断)
                Journal = journal,
                IndexCheck = indexCheck,
                Preference = preference,
                ForceAllowed = false,
            };
        }

        return new SourceSelection
        {
            Source = SourceKind.CompanionLog,
            Health = SessionHealth.Complete,
            Reason = "精确记录（完整日志，摘要校验通过）" + (journal.Parts.Count > 1 ? "，由 " + journal.Parts.Count + " 次进入世界的记录拼成" : ""), // i18n:ignore(诊断)
            Availability = SourceAvailability.Yes("伴生模组日志"), // i18n:ignore(诊断)
            Journal = journal,
            IndexCheck = indexCheck,
            Preference = preference,
        };
    }

    /// <summary>合并会话用启动器的会话 id（时间线、操作 id 都按它）；没有就用模组会话 id。</summary>
    internal static string MergedId(SessionStub stub, IReadOnlyList<string> ids)
        => !string.IsNullOrEmpty(stub?.SessionId) ? stub!.SessionId : (ids.Count > 0 ? ids[0] : "");
}

/// <summary>
/// 选择阶段读到的日志交给构建阶段（AnalyzeWithSource 先 Select 再 BuildSession，以前同一份日志要解压解析两遍）。
/// 一次性：Take 后即移除，且要求同一个 BlockStateTable 实例（状态 id 属于表）；超过 5 分钟的丢弃。
/// </summary>
internal static class JournalHandoff
{
    private sealed class Item
    {
        public JournalSession Journal = null!;
        public BlockStateTable Table = null!;
        public DateTime At;
    }

    private static readonly object Lock = new object();
    private static readonly Dictionary<string, Item> Items = new Dictionary<string, Item>(StringComparer.Ordinal);

    private static string Key(string journalDir, IEnumerable<string> ids)
        => (journalDir ?? "") + "|" + string.Join(",", ids ?? Array.Empty<string>());

    public static void Put(string journalDir, IReadOnlyList<string> ids, BlockStateTable table, JournalSession journal)
    {
        lock (Lock)
        {
            DateTime now = DateTime.UtcNow;
            foreach (string stale in Items.Where(kv => now - kv.Value.At > TimeSpan.FromMinutes(5)).Select(kv => kv.Key).ToList())
                Items.Remove(stale);
            Items[Key(journalDir, ids)] = new Item { Journal = journal, Table = table, At = now };
        }
    }

    public static JournalSession? Take(string journalDir, IReadOnlyList<string> ids, BlockStateTable table)
    {
        lock (Lock)
        {
            string key = Key(journalDir, ids);
            if (!Items.TryGetValue(key, out Item? item)) return null;
            Items.Remove(key);
            if (!ReferenceEquals(item.Table, table) || DateTime.UtcNow - item.At > TimeSpan.FromMinutes(5)) return null;
            return item.Journal;
        }
    }
}
