// 伴生模组日志读取（路线 B §6）：段文件（.tjl / .tjl.gz）、字符串表、玩家表、坏行与未关闭的段。
// 契约：每行一条 NDJSON；hdr/str/plr/blk/be/nat/rb/hb/end/err。
// 读不了的会话由 SourceSelector 退回快照来源，这里只负责「尽可能多地把能读的读出来」，
// 但绝不猜：引用了不存在的字符串 / 玩家 / 坏 base64 的记录整条判坏（不再回退成空气或主世界），
// 并让会话变成 Incomplete。
//
// 会话与启动的关系（C-P1-4）：模组每次服务器启动（每打开一次世界）在该世界的 tipcl/journal 里开一个
// 自己生成 id 的会话，hdr 带启动器传的 launch 令牌。启动器的一个 pending 会话 = 一次游戏进程×一个世界，
// 对应该世界里同一 launch（或同一时间窗）的全部模组会话，由 <see cref="JournalReader.LocateSessions"/> 找出、
// <see cref="JournalReader.ReadMerged"/> 按开始时间拼成一个。旧日志（启动器用 -Dtipcl.session 指定 id）仍按 id 直接匹配。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback.Companion;

/// <summary>hdr 记录：会话头。</summary>
public sealed class JournalHeader
{
    public int Version = 1;
    public string Session = "";
    public string World = "";
    public string Mc = "";
    public string Loader = "";
    public string Mod = "";
    public int DataVersion;
    /// <summary>毫秒。</summary>
    public long StartMs;
    /// <summary>启动器传给模组的 -Dtipcl.launch（一次游戏进程一个）；旧日志没有。</summary>
    public string Launch = "";
}

public sealed class JournalPlayer
{
    public int Index;
    public string Uuid = "";
    public string Name = "";
}

/// <summary>一个段文件的读取结果。</summary>
public sealed class JournalSegment
{
    public string Path = "";
    public int Index;
    public bool Gzipped;
    /// <summary>文件在最后一条完整记录之后被截断（还在写 / 崩溃）。</summary>
    public bool Truncated;
    /// <summary>段已关闭：有 end 记录，或后面还有更新的段。</summary>
    public bool Closed;
    public int Records;
    public int BadLines;
    /// <summary>毫秒。</summary>
    public long FirstTimeMs;
    /// <summary>毫秒。</summary>
    public long LastTimeMs;
}

public sealed class JournalRollback
{
    public long Seq;
    public long TimeMs;
    public string Id = "";
    public List<string> Operations = new List<string>();
}

public sealed class JournalIndexSegment
{
    public string File = "";
    public string Sha256 = "";
    public long Size;
}

/// <summary>&lt;sessionId&gt;.idx.json 的摘要（有就读，文件不存在或损坏不影响读段）。</summary>
public sealed class JournalIndex
{
    public string Session = "";
    public string World = "";
    public string Mc = "";
    public string Launch = "";
    public long Records;
    /// <summary>写端丢弃的记录数；null = 摘要里没写（未知）。</summary>
    public long? Dropped;
    public List<string> Players = new List<string>();
    public List<string> Dimensions = new List<string>();
    public Dictionary<string, int> Causes = new Dictionary<string, int>(StringComparer.Ordinal);
    /// <summary>毫秒。</summary>
    public long StartMs;
    /// <summary>毫秒。</summary>
    public long EndMs;
    public bool HasEnd;
    public List<JournalIndexSegment> Segments = new List<JournalIndexSegment>();
    public PyDict? Raw;
}

public sealed class JournalIndexCheck
{
    public bool Ok = true;
    public bool Present;
    public string Reason = "";

    public static JournalIndexCheck Pass(bool present, string reason = "") => new JournalIndexCheck { Ok = true, Present = present, Reason = reason };
    public static JournalIndexCheck Fail(string reason) => new JournalIndexCheck { Ok = false, Present = true, Reason = reason };
}

/// <summary>一次会话的完整日志内容（可能由同一次启动的多个模组会话拼成，见 <see cref="Parts"/>）。</summary>
public sealed class JournalSession
{
    public string Id = "";
    public string JournalDir = "";
    public JournalHeader? Header;
    /// <summary>字符串表：方块状态、维度、来源。按 i 索引（合并会话时是最后一个部分的表）。</summary>
    public List<string> Strings = new List<string>();
    public List<JournalPlayer> Players = new List<JournalPlayer>();
    /// <summary>所有 blk / be 记录，按读取顺序（≈ q 顺序）。</summary>
    public List<BlockChange> Changes = new List<BlockChange>();
    /// <summary>nat 记录：tick → 计数。</summary>
    public Dictionary<long, int> NaturalCounts = new Dictionary<long, int>();
    public List<JournalRollback> Rollbacks = new List<JournalRollback>();
    public bool HasEnd;
    public bool HasError;
    public string EndReason = "";
    public string ErrorCode = "";
    public string ErrorMessage = "";
    public int ParseErrors;
    public int RecordCount;
    public List<JournalSegment> Segments = new List<JournalSegment>();
    public JournalIndex? Index;
    public List<string> Warnings = new List<string>();

    /// <summary>写端报告的丢弃记录数（hb / end / err / idx 里取最大值）。</summary>
    public long Dropped;

    /// <summary>是否知道丢弃数：end 或摘要里写了 dropped。不知道 = 不能当完整日志用。</summary>
    public bool DroppedKnown;

    /// <summary>引用了不存在的字符串 / 玩家索引的记录数（已计入 <see cref="ParseErrors"/>）。</summary>
    public int MissingReferences;

    /// <summary>同一段号同时有 .tjl 与 .tjl.gz（压缩时崩溃）：只读了其中一份。</summary>
    public int DuplicateSegments;

    /// <summary>拼成本会话的模组会话 id（按开始时间）。单个会话时只有它自己。</summary>
    public List<string> Parts = new List<string>();

    /// <summary>各部分的摘要校验（合并会话用；单个会话时为空，直接看 <see cref="Index"/>）。</summary>
    public List<JournalSession> PartSessions = new List<JournalSession>();

    /// <summary>变化 → 玩家 UUID（按引用）。同名不同 UUID 的玩家（离线服）靠它分开；改名后仍归同一人。</summary>
    public Dictionary<BlockChange, string> ActorUuids = new Dictionary<BlockChange, string>(ReferenceEqualityComparer.Instance);

    public string ActorUuidOf(BlockChange change)
        => change != null && ActorUuids.TryGetValue(change, out string? uuid) ? uuid : "";

    /// <summary>格式版本高于本版认识的版本：仍然按已知字段读，但来源选择会退回快照。</summary>
    public bool FutureVersion;

    /// <summary>
    /// 不能当完整精确记录用：没有 end、有坏行 / 缺索引、段被截断、写端丢了记录、不知道丢了多少、缺 hdr。
    /// Incomplete 的会话只能「日志 + 对账补差」，回滚不允许 force（见 SourceSelector.ForceAllowed）。
    /// </summary>
    public bool Incomplete;

    public int Version => Header?.Version ?? 0;
    public int NaturalTotal => NaturalCounts.Values.Sum();
    public bool Exists => Header != null || Segments.Count > 0;

    public string PlayerName(int index)
    {
        foreach (JournalPlayer p in Players)
        {
            if (p.Index == index) return p.Name;
        }
        return "";
    }

    public string PlayerUuid(string name)
    {
        foreach (JournalPlayer p in Players)
        {
            if (string.Equals(p.Name, name, StringComparison.Ordinal)) return p.Uuid;
        }
        return "";
    }
}

/// <summary>
/// 模组写在世界里的 &lt;世界&gt;/tipcl/companion-session.json：当前 / 最近一次记录的会话（session、launch、start、end、state）。
/// state=recording 而游戏已经退出 = 模组没走到正常关闭（崩溃 / 被杀）。读不了返回 null。
/// </summary>
public sealed class CompanionSessionFile
{
    public const string FileName = "companion-session.json";

    public string Session = "";
    public string Launch = "";
    public string World = "";
    /// <summary>毫秒。</summary>
    public long StartMs;
    /// <summary>毫秒；0 = 还没结束。</summary>
    public long EndMs;
    public string State = "";

    public bool Recording => string.Equals(State, "recording", StringComparison.Ordinal);

    public static CompanionSessionFile? Read(string worldDir)
    {
        try
        {
            if (string.IsNullOrEmpty(worldDir)) return null;
            string path = Path.Combine(worldDir, "tipcl", FileName);
            if (!File.Exists(path) || Utils.ReadJson(path) is not PyDict d) return null;
            CompanionSessionFile f = new CompanionSessionFile
            {
                Session = Py.Str(Py.Or(d.Get("session"), "")),
                Launch = Py.Str(Py.Or(d.Get("launch"), "")),
                World = Py.Str(Py.Or(d.Get("world"), "")),
                StartMs = TimeUnits.ToMs(Py.Int(Py.Or(d.Get("start"), 0L))),
                EndMs = TimeUnits.ToMs(Py.Int(Py.Or(d.Get("end"), 0L))),
                State = Py.Str(Py.Or(d.Get("state"), "")),
            };
            if (!JournalReader.IsSafeSessionId(f.Session)) f.Session = "";
            if (!JournalReader.IsSafeSessionId(f.Launch)) f.Launch = "";
            return f;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

/// <summary>会话摘要（列时间线用，不解压段）。</summary>
public sealed class JournalSummary
{
    public string Id = "";
    public JournalHeader? Header;
    public JournalIndex? Index;
    /// <summary>毫秒。</summary>
    public long StartMs;
    /// <summary>毫秒。</summary>
    public long EndMs;
    public int Records;
    public int Segments;
    public bool HasEnd;
    public bool HasError;
    /// <summary>摘要或 hdr 里的 launch 令牌；没有就空串。</summary>
    public string Launch = "";
}

public static class JournalReader
{
    public const int CurrentVersion = 1;
    public const string JournalFolder = "journal";

    /// <summary>字符串表 / 玩家表索引上限：再大就是坏数据（防止一行 i=2e9 把内存撑爆）。</summary>
    public const int MaxTableIndex = 4_000_000;

    /// <summary>单行上限：正常 be 记录带 base64 NBT，也远小于它。</summary>
    public const int MaxLineChars = 64 * 1024 * 1024;

    /// <summary>按时间窗匹配会话时两端放宽的量（毫秒）。</summary>
    public const long WindowSlackMs = 60_000;

    /// <summary>旧版模组初始化失败前写的 unknown.* 应急文件：不属于任何会话，不参与自动匹配。</summary>
    public static bool IsPlaceholderId(string? id)
        => string.Equals(id, "unknown", StringComparison.OrdinalIgnoreCase);

    /// <summary>世界目录下的日志根：&lt;世界&gt;/tipcl/journal。</summary>
    public static string JournalDir(string worldDir)
        => string.IsNullOrWhiteSpace(worldDir) ? "" : Path.Combine(worldDir, "tipcl", JournalFolder);

    /// <summary>会话 id 会拼进文件名：只接受字母数字与 - _ .（不含路径分隔符、不是 . / ..）。</summary>
    public static bool IsSafeSessionId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 128) return false;
        if (id == "." || id == ".." || id.Contains("..", StringComparison.Ordinal)) return false;
        foreach (char c in id)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>读一个会话的全部段。目录不存在 / 没有段时返回空会话（<see cref="JournalSession.Exists"/> 为 false）。</summary>
    public static JournalSession Read(string journalDir, string sessionId, BlockStateTable? table = null, Action<string>? log = null)
    {
        JournalSession session = new JournalSession
        {
            Id = sessionId ?? "",
            JournalDir = journalDir ?? "",
        };
        table ??= BlockStateTable.Shared;
        if (!IsSafeSessionId(sessionId) || !Directory.Exists(journalDir)) return session;
        session.Parts.Add(sessionId!);

        // 摘要里的 session 只用来校验（VerifyIndex），不覆盖调用方给的 id。
        session.Index = ReadIndex(journalDir!, sessionId!);

        List<(int Index, string Path, bool Gzipped)> segments = EnumerateSegments(journalDir!, sessionId!, session);
        if (segments.Count == 0) return session;

        Parser parser = new Parser(session, table);
        for (int i = 0; i < segments.Count; i++)
        {
            (int index, string path, bool gz) = segments[i];
            JournalSegment info = ReadSegment(path, index, gz, parser);
            info.Closed = i < segments.Count - 1;
            session.Segments.Add(info);
        }

        // 写盘顺序≈q 顺序但不保证（方块实体在维度刻末才落），按 q 稳定排序后再推断 be 的方块状态。
        if (session.Changes.Count > 1)
            session.Changes = session.Changes.OrderBy(c => c.Seq ?? long.MaxValue).ToList();
        ResolveUnknownBlockEntityStates(session);
        if (session.Segments.Count > 0 && session.HasEnd) session.Segments[^1].Closed = true;
        session.RecordCount = parser.Records;
        session.ParseErrors = parser.ParseErrors;
        session.MissingReferences = parser.MissingReferences;
        if (session.Index?.Dropped is long idxDropped)
        {
            session.DroppedKnown = true;
            session.Dropped = Math.Max(session.Dropped, idxDropped);
        }

        if (session.Header == null)
        {
            session.Warnings.Add("缺少 hdr 记录"); // i18n:ignore(诊断)
        }
        else if (session.Header.Version > CurrentVersion)
        {
            session.FutureVersion = true;
            session.Warnings.Add("日志格式 v" + session.Header.Version + " 高于本版支持的 v" + CurrentVersion); // i18n:ignore(诊断)
        }
        else if (session.Header.Version <= 0)
        {
            session.Warnings.Add("日志格式版本无效: " + session.Header.Version); // i18n:ignore(诊断)
        }

        if (session.ParseErrors > 0) session.Warnings.Add("跳过 " + session.ParseErrors + " 条坏行"); // i18n:ignore(诊断)
        if (session.MissingReferences > 0) session.Warnings.Add(session.MissingReferences + " 条记录引用了不存在的字符串或玩家索引（索引记录丢失）"); // i18n:ignore(诊断)
        if (session.Segments.Any(s => s.Truncated)) session.Warnings.Add("日志段在最后一条完整记录后被截断"); // i18n:ignore(诊断)
        if (session.Dropped > 0) session.Warnings.Add("伴生模组丢弃了 " + session.Dropped + " 条记录（写盘队列满）"); // i18n:ignore(诊断)
        else if (session.HasEnd && !session.DroppedKnown) session.Warnings.Add("日志没有记录丢弃数（缺摘要），无法确认是否完整"); // i18n:ignore(诊断)
        if (session.DuplicateSegments > 0) session.Warnings.Add(session.DuplicateSegments + " 个段同时存在压缩与未压缩副本，只读了一份"); // i18n:ignore(诊断)
        session.Incomplete = ComputeIncomplete(session);

        log?.Invoke($"日志: {session.Id} {session.Segments.Count} 段，{session.Changes.Count} 条变化，{session.ParseErrors} 条坏行" // i18n:ignore(诊断)
            + (session.Dropped > 0 ? "，丢弃 " + session.Dropped : "") // i18n:ignore(诊断)
            + (session.HasEnd ? "，正常结束" : "，未正常结束")); // i18n:ignore(日志)
        return session;
    }

    private static bool ComputeIncomplete(JournalSession s)
        => s.Header == null
           || !s.HasEnd
           || s.ParseErrors > 0
           || s.MissingReferences > 0
           || s.Segments.Any(x => x.Truncated)
           || s.Dropped > 0
           || !s.DroppedKnown;

    /// <summary>be 记录没有方块状态：优先用本会话里该坐标的下一条 blk 的 before 补齐（回放语义）。</summary>
    private static void ResolveUnknownBlockEntityStates(JournalSession session)
    {
        if (!session.Changes.Any(c => c.Before < 0)) return;
        Dictionary<(string, int, int, int), int> nextKnown = new Dictionary<(string, int, int, int), int>();
        for (int i = session.Changes.Count - 1; i >= 0; i--)
        {
            BlockChange c = session.Changes[i];
            (string, int, int, int) key = (c.Dimension ?? Dimensions.Overworld, c.X, c.Y, c.Z);
            if (c.Before >= 0 && c.After >= 0)
            {
                nextKnown[key] = c.Before;
                continue;
            }
            if (nextKnown.TryGetValue(key, out int known))
            {
                c.Before = known;
                c.After = known;
            }
        }
    }

    /// <summary>读世界目录里的会话（<paramref name="worldDir"/> 是世界本身，不是 journal 子目录）。</summary>
    public static JournalSession ReadWorld(string worldDir, string sessionId, BlockStateTable? table = null, Action<string>? log = null)
        => Read(JournalDir(worldDir), sessionId, table, log);

    /// <summary>
    /// 把同一次启动在同一世界里的多个模组会话（回标题再进、重开同一世界）按开始时间拼成一个。
    /// 各部分的 q 都从 1 开始，这里给后面的部分加偏移，保证合并后 q 仍按时间递增。
    /// 任一部分不完整 / 报错 / 未来版本，合并结果也是。
    /// </summary>
    public static JournalSession ReadMerged(string journalDir, IReadOnlyList<string> sessionIds, string mergedId,
        BlockStateTable? table = null, Action<string>? log = null)
    {
        table ??= BlockStateTable.Shared;
        List<string> ids = (sessionIds ?? Array.Empty<string>()).Where(IsSafeSessionId).Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 1)
        {
            JournalSession single = Read(journalDir, ids[0], table, log);
            if (!string.IsNullOrEmpty(mergedId)) single.Id = mergedId;
            return single;
        }
        JournalSession merged = new JournalSession
        {
            Id = string.IsNullOrEmpty(mergedId) ? (ids.Count > 0 ? ids[0] : "") : mergedId,
            JournalDir = journalDir ?? "",
        };
        if (ids.Count == 0) return merged;

        List<JournalSession> parts = ids.Select(id => Read(journalDir!, id, table, log)).Where(p => p.Exists).ToList();
        parts.Sort((a, b) => (a.Header?.StartMs ?? FirstTime(a)).CompareTo(b.Header?.StartMs ?? FirstTime(b)));
        long seqOffset = 0;
        merged.DroppedKnown = parts.Count > 0;
        foreach (JournalSession part in parts)
        {
            merged.Parts.Add(part.Id);
            merged.PartSessions.Add(part);
            merged.Header ??= part.Header;
            long maxSeq = 0;
            foreach (BlockChange c in part.Changes)
            {
                if (c.Seq.HasValue)
                {
                    if (c.Seq.Value > maxSeq) maxSeq = c.Seq.Value;
                    c.Seq = c.Seq.Value + seqOffset;
                }
                merged.Changes.Add(c);
                string uuid = part.ActorUuidOf(c);
                if (uuid.Length > 0) merged.ActorUuids[c] = uuid;
            }
            foreach (JournalRollback rb in part.Rollbacks)
            {
                if (rb.Seq > maxSeq) maxSeq = rb.Seq;
                rb.Seq += seqOffset;
                merged.Rollbacks.Add(rb);
            }
            seqOffset += maxSeq + 1;
            foreach (KeyValuePair<long, int> kv in part.NaturalCounts)
                merged.NaturalCounts[kv.Key] = merged.NaturalCounts.TryGetValue(kv.Key, out int n) ? n + kv.Value : kv.Value;
            foreach (JournalPlayer p in part.Players)
            {
                if (!merged.Players.Any(x => x.Uuid == p.Uuid && x.Name == p.Name)) merged.Players.Add(p);
            }
            merged.Strings = part.Strings;
            merged.Segments.AddRange(part.Segments);
            merged.Warnings.AddRange(part.Warnings.Select(w => part.Id + ": " + w));
            merged.ParseErrors += part.ParseErrors;
            merged.MissingReferences += part.MissingReferences;
            merged.DuplicateSegments += part.DuplicateSegments;
            merged.RecordCount += part.RecordCount;
            merged.Dropped += part.Dropped;
            merged.DroppedKnown &= part.DroppedKnown;
            merged.FutureVersion |= part.FutureVersion;
            if (part.HasError && !merged.HasError)
            {
                merged.HasError = true;
                merged.ErrorCode = part.ErrorCode;
                merged.ErrorMessage = part.ErrorMessage;
            }
        }
        merged.HasEnd = parts.Count > 0 && parts.All(p => p.HasEnd);
        merged.EndReason = parts.Count > 0 ? parts[^1].EndReason : "";
        if (parts.Count > 0 && parts[^1].Header != null && merged.Header != null && parts[^1].Header!.Version > merged.Header.Version)
            merged.Header = parts[^1].Header;
        merged.Incomplete = parts.Count == 0 || parts.Any(p => p.Incomplete);
        log?.Invoke($"日志: {merged.Id} 由 {parts.Count} 个模组会话拼成（{string.Join(", ", merged.Parts)}）"); // i18n:ignore(日志)
        return merged;
    }

    private static long FirstTime(JournalSession s)
        => s.Segments.Count > 0 ? s.Segments.Min(x => x.FirstTimeMs) : 0;

    /// <summary>找会话：优先用启动器给的 session id；没有就取该世界里时间上最近的日志。<paramref name="since"/> 秒或毫秒都行。</summary>
    public static string? LocateSession(string journalDir, string? preferredId, long since = 0)
    {
        if (!string.IsNullOrEmpty(preferredId) && HasJournal(journalDir, preferredId)) return preferredId;
        if (!Directory.Exists(journalDir)) return null;
        long sinceMs = TimeUnits.ToMs(since);
        string? best = null;
        long bestStart = long.MinValue;
        foreach (JournalSummary s in List(journalDir))
        {
            if (IsPlaceholderId(s.Id)) continue;
            long start = s.StartMs > 0 ? s.StartMs : s.EndMs;
            if (sinceMs > 0 && start > 0 && start < sinceMs - WindowSlackMs) continue;
            if (start > bestStart)
            {
                bestStart = start;
                best = s.Id;
            }
        }
        return best;
    }

    /// <summary>
    /// 找一次启动在这个世界里的全部模组会话（按开始时间升序）：
    /// 1. <paramref name="preferredId"/> 本身有日志（旧握手：启动器用 -Dtipcl.session 指定）→ 只用它；
    /// 2. <paramref name="launch"/> 非空 → hdr / 摘要里 launch 相同的全部会话；
    /// 3. 否则按时间窗 [since-60s, until+60s] 取没有 launch 令牌的会话（带了别的令牌的属于另一次启动）；
    ///    <paramref name="since"/> 为 0 时不匹配（避免把世界里任意旧日志认成本次）。
    /// since / until 秒或毫秒都行；until 为 0 表示不设上限。
    /// </summary>
    public static List<string> LocateSessions(string journalDir, string? preferredId, string? launch, long since, long until = 0)
    {
        List<string> result = new List<string>();
        if (!string.IsNullOrEmpty(preferredId) && HasJournal(journalDir, preferredId))
        {
            result.Add(preferredId!);
            return result;
        }
        if (!Directory.Exists(journalDir)) return result;
        List<JournalSummary> all = List(journalDir).Where(s => !IsPlaceholderId(s.Id)).ToList();
        all.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        if (!string.IsNullOrEmpty(launch))
        {
            foreach (JournalSummary s in all)
            {
                if (string.Equals(s.Launch, launch, StringComparison.Ordinal)) result.Add(s.Id);
            }
            if (result.Count > 0) return result;
        }
        long sinceMs = TimeUnits.ToMs(since);
        long untilMs = TimeUnits.ToMs(until);
        if (sinceMs <= 0) return result;
        foreach (JournalSummary s in all)
        {
            if (s.Launch.Length > 0) continue;
            long start = s.StartMs > 0 ? s.StartMs : s.EndMs;
            if (start <= 0) continue;
            if (start < sinceMs - WindowSlackMs) continue;
            if (untilMs > 0 && start > untilMs + WindowSlackMs) continue;
            result.Add(s.Id);
        }
        return result;
    }

    public static bool HasJournal(string journalDir, string sessionId)
    {
        if (!IsSafeSessionId(sessionId) || !Directory.Exists(journalDir)) return false;
        return EnumerateSegments(journalDir, sessionId).Count > 0;
    }

    /// <summary>
    /// 删除一个模组会话的全部日志文件（段、.idx.json 以及写一半的 .tmp）。只删文件名严格属于该会话的文件，
    /// 不跟随路径；返回删掉的文件数。给 PruneOldSessions 清理过期会话用。
    /// </summary>
    public static int DeleteSession(string journalDir, string sessionId)
    {
        if (!IsSafeSessionId(sessionId) || string.IsNullOrEmpty(journalDir) || !Directory.Exists(journalDir)) return 0;
        int deleted = 0;
        foreach (string path in Directory.EnumerateFiles(journalDir, sessionId + ".*").ToList())
        {
            string name = Path.GetFileName(path);
            string bare = name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
            bool ours = SegmentIndexOf(bare, sessionId, out _) >= 0
                || string.Equals(bare, sessionId + ".idx.json", StringComparison.Ordinal);
            if (!ours) continue;
            try
            {
                File.Delete(path);
                deleted++;
            }
            catch (Exception)
            {
                // 被占用（游戏还开着）就留到下次。
            }
        }
        return deleted;
    }

    /// <summary>世界目录里任意会话的日志（不看 id）。</summary>
    public static bool HasAnyJournal(string journalDir)
        => Directory.Exists(journalDir) && Directory.EnumerateFiles(journalDir).Any(f => IsSegmentFile(Path.GetFileName(f)));

    /// <summary>列出所有会话：有摘要用摘要，没有就只报段文件。</summary>
    public static List<JournalSummary> List(string journalDir)
    {
        List<JournalSummary> list = new List<JournalSummary>();
        if (!Directory.Exists(journalDir)) return list;
        // 一次枚举目录，按会话分组（以前每个会话都再枚举一遍）。
        Dictionary<string, List<(int Index, string Path, bool Gzipped)>> bySession = new Dictionary<string, List<(int, string, bool)>>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(journalDir))
        {
            string name = Path.GetFileName(file);
            string? id = SessionIdOf(name);
            if (id == null || !IsSafeSessionId(id)) continue;
            int index = SegmentIndexOf(name, id, out bool gz);
            if (index < 0) continue;
            if (!bySession.TryGetValue(id, out List<(int, string, bool)>? segs)) bySession[id] = segs = new List<(int, string, bool)>();
            segs.Add((index, file, gz));
        }
        foreach (KeyValuePair<string, List<(int Index, string Path, bool Gzipped)>> kv in bySession)
        {
            string id = kv.Key;
            List<(int Index, string Path, bool Gzipped)> segs = Dedupe(kv.Value, null);
            JournalSummary summary = new JournalSummary { Id = id };
            summary.Index = ReadIndex(journalDir, id);
            if (summary.Index != null)
            {
                summary.StartMs = summary.Index.StartMs;
                summary.EndMs = summary.Index.EndMs;
                summary.Records = (int)Math.Min(int.MaxValue, summary.Index.Records);
                summary.HasEnd = summary.Index.HasEnd;
                summary.Segments = summary.Index.Segments.Count;
                summary.Launch = summary.Index.Launch;
            }
            summary.Segments = Math.Max(summary.Segments, segs.Count);
            if (summary.Index == null || summary.Launch.Length == 0)
            {
                JournalSession head = ReadHeaderOnly(segs);
                summary.Header = head.Header;
                if (summary.Index == null)
                {
                    summary.HasEnd = head.HasEnd;
                    summary.HasError = head.HasError;
                }
                if (summary.Header != null)
                {
                    if (summary.StartMs == 0) summary.StartMs = summary.Header.StartMs;
                    if (summary.Launch.Length == 0) summary.Launch = summary.Header.Launch;
                }
            }
            if (summary.StartMs == 0 || summary.EndMs == 0)
            {
                // 摘要与 hdr 都缺时间：用段文件的 mtime 兜底，保证列表可用。
                foreach ((_, string path, _) in segs)
                {
                    try
                    {
                        FileInfo fi = new FileInfo(path);
                        long mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                        if (summary.StartMs == 0 || mtime < summary.StartMs) summary.StartMs = summary.StartMs == 0 ? mtime : summary.StartMs;
                        if (mtime > summary.EndMs) summary.EndMs = mtime;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            list.Add(summary);
        }
        list.Sort((a, b) => b.StartMs.CompareTo(a.StartMs));
        return list;
    }

    public static JournalIndex? ReadIndex(string journalDir, string sessionId)
    {
        if (!IsSafeSessionId(sessionId)) return null;
        string path = Path.Combine(journalDir ?? "", sessionId + ".idx.json");
        if (!File.Exists(path)) return null;
        try
        {
            if (Utils.ReadJson(path) is not PyDict d) return null;
            JournalIndex idx = new JournalIndex { Raw = d };
            idx.Session = Py.Str(Py.Or(d.Get("session"), d.Get("id"), ""));
            idx.World = Py.Str(Py.Or(d.Get("world"), ""));
            idx.Mc = Py.Str(Py.Or(d.Get("mc"), ""));
            idx.Launch = Py.Str(Py.Or(d.Get("launch"), ""));
            idx.Records = Py.Int(Py.Or(d.Get("records"), Py.Or(d.Get("record_count"), d.Get("count"), 0L)));
            if (d.Get("dropped") is object dropped) idx.Dropped = Math.Max(0L, Py.Int(dropped));
            idx.StartMs = TimeUnits.ToMs(Py.Int(Py.Or(d.Get("start"), Py.Or(d.Get("start_ms"), d.Get("first_ts"), 0L))));
            idx.EndMs = TimeUnits.ToMs(Py.Int(Py.Or(d.Get("end"), Py.Or(d.Get("end_ms"), d.Get("last_ts"), 0L))));
            idx.HasEnd = Py.Truthy(d.Get("has_end", d.Get("end", null))) || d.Get("end") is not null;
            if (d.Get("players") is IEnumerable<object> players)
            {
                foreach (object o in players)
                {
                    if (o is string name) idx.Players.Add(name);
                    else if (o is PyDict pd) idx.Players.Add(Py.Str(Py.Or(pd.Get("name"), "")));
                }
            }
            if (d.Get("dimensions") is IEnumerable<object> dims)
            {
                foreach (object o in dims) idx.Dimensions.Add(Py.Str(o));
            }
            if (d.Get("causes") is PyDict causes)
            {
                foreach (string key in causes.Keys) idx.Causes[key] = (int)Py.Int(causes[key]);
            }
            if (d.Get("segments") is IEnumerable<object> segs)
            {
                foreach (object o in segs)
                {
                    if (o is string file) idx.Segments.Add(new JournalIndexSegment { File = file });
                    else if (o is PyDict sd)
                    {
                        idx.Segments.Add(new JournalIndexSegment
                        {
                            File = Py.Str(Py.Or(sd.Get("file"), Py.Or(sd.Get("name"), sd.Get("path"), ""))),
                            Sha256 = Py.Str(Py.Or(sd.Get("sha256"), sd.Get("sha"), "")),
                            Size = Py.Int(Py.Or(sd.Get("size"), sd.Get("bytes"), 0L)),
                        });
                    }
                }
            }
            return idx;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 摘要校验：会话 id 一致、段文件名属于本会话且在 journal 目录内（不接受绝对路径 / ..）、
    /// 段文件都在、sha256 对得上、没有摘要之外的段。合并会话逐个部分校验。
    /// </summary>
    public static JournalIndexCheck VerifyIndex(JournalSession session)
    {
        if (session == null) return JournalIndexCheck.Pass(false, "没有摘要文件"); // i18n:ignore(诊断)
        if (session.PartSessions.Count > 0)
        {
            bool anyPresent = false;
            foreach (JournalSession part in session.PartSessions)
            {
                JournalIndexCheck check = VerifyIndex(part);
                if (!check.Ok) return JournalIndexCheck.Fail(part.Id + ": " + check.Reason);
                anyPresent |= check.Present;
            }
            return JournalIndexCheck.Pass(anyPresent, anyPresent ? "摘要校验通过" : "没有摘要文件"); // i18n:ignore(诊断)
        }
        if (session.Index == null) return JournalIndexCheck.Pass(false, "没有摘要文件"); // i18n:ignore(诊断)
        JournalIndex idx = session.Index;
        string fileId = session.Parts.Count > 0 ? session.Parts[0] : session.Id;
        if (idx.Session.Length > 0 && fileId.Length > 0 && !string.Equals(idx.Session, fileId, StringComparison.Ordinal))
            return JournalIndexCheck.Fail("摘要里的会话 id 与文件不一致: " + idx.Session); // i18n:ignore(诊断)
        HashSet<string> listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JournalIndexSegment seg in idx.Segments)
        {
            if (seg.File.Length == 0) continue;
            string name = seg.File;
            if (Path.IsPathRooted(name) || name.IndexOfAny(new[] { '/', '\\' }) >= 0 || name.Contains("..", StringComparison.Ordinal)
                || SegmentIndexOf(name, fileId, out _) < 0)
                return JournalIndexCheck.Fail("摘要列出的段不是本会话的段文件: " + seg.File); // i18n:ignore(诊断)
            string path = Path.Combine(session.JournalDir, name);
            listed.Add(name);
            if (!File.Exists(path)) return JournalIndexCheck.Fail("摘要列出的段不存在: " + seg.File); // i18n:ignore(诊断)
            if (seg.Sha256.Length == 0) continue;
            try
            {
                string sha = SnapshotStore.Sha256File(path);
                if (!string.Equals(sha, seg.Sha256, StringComparison.OrdinalIgnoreCase))
                    return JournalIndexCheck.Fail("段校验失败: " + seg.File); // i18n:ignore(诊断)
            }
            catch (Exception ex)
            {
                return JournalIndexCheck.Fail("段校验读不了: " + seg.File + " " + ex.Message); // i18n:ignore(诊断)
            }
        }
        if (listed.Count > 0)
        {
            foreach (JournalSegment seg in session.Segments)
            {
                string name = Path.GetFileName(seg.Path);
                if (!listed.Contains(name)) return JournalIndexCheck.Fail("有摘要未列出的段: " + name); // i18n:ignore(诊断)
            }
        }
        return JournalIndexCheck.Pass(true, "摘要校验通过"); // i18n:ignore(诊断)
    }

    // —— 段文件 ——

    public static List<(int Index, string Path, bool Gzipped)> EnumerateSegments(string journalDir, string sessionId)
        => EnumerateSegments(journalDir, sessionId, null);

    private static List<(int Index, string Path, bool Gzipped)> EnumerateSegments(string journalDir, string sessionId, JournalSession? session)
    {
        List<(int, string, bool)> list = new List<(int, string, bool)>();
        if (!Directory.Exists(journalDir) || !IsSafeSessionId(sessionId)) return list;
        foreach (string path in Directory.EnumerateFiles(journalDir, sessionId + ".*"))
        {
            string name = Path.GetFileName(path);
            int index = SegmentIndexOf(name, sessionId, out bool gz);
            if (index < 0) continue;
            list.Add((index, path, gz));
        }
        return Dedupe(list, session);
    }

    /// <summary>
    /// 同一段号既有 .tjl 又有 .tjl.gz：写端先把 gz 原子地移到位再删原文件，中间崩溃就会这样。
    /// gz 能完整解压就只用 gz，否则只用原文件；两份都读会把整段变化算两遍。
    /// </summary>
    private static List<(int Index, string Path, bool Gzipped)> Dedupe(List<(int Index, string Path, bool Gzipped)> list, JournalSession? session)
    {
        list.Sort((a, b) => a.Index != b.Index ? a.Index.CompareTo(b.Index) : b.Gzipped.CompareTo(a.Gzipped));
        List<(int, string, bool)> result = new List<(int, string, bool)>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            if (i + 1 < list.Count && list[i + 1].Index == list[i].Index)
            {
                (int Index, string Path, bool Gzipped) gz = list[i].Gzipped ? list[i] : list[i + 1];
                (int Index, string Path, bool Gzipped) raw = list[i].Gzipped ? list[i + 1] : list[i];
                result.Add(GzipReadable(gz.Path) ? gz : raw);
                if (session != null) session.DuplicateSegments++;
                // 跳过这一段号的其余副本
                int index = list[i].Index;
                while (i + 1 < list.Count && list[i + 1].Index == index) i++;
                continue;
            }
            result.Add(list[i]);
        }
        return result;
    }

    private static bool GzipReadable(string path)
    {
        try
        {
            using FileStream raw = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using GZipStream gz = new GZipStream(raw, CompressionMode.Decompress);
            byte[] buffer = new byte[81920];
            while (gz.Read(buffer, 0, buffer.Length) > 0) { }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsSegmentFile(string name)
        => name.EndsWith(".tjl", StringComparison.OrdinalIgnoreCase)
           || name.EndsWith(".tjl.gz", StringComparison.OrdinalIgnoreCase);

    /// <summary>文件名 → 会话 id；不是段文件返回 null。</summary>
    public static string? SessionIdOf(string fileName)
    {
        string name = fileName ?? "";
        if (name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 3);
        if (!name.EndsWith(".tjl", StringComparison.OrdinalIgnoreCase)) return null;
        name = name.Substring(0, name.Length - 4);
        int dot = name.LastIndexOf('.');
        if (dot <= 0) return name.Length == 0 ? null : name;
        string tail = name.Substring(dot + 1);
        if (tail.Length > 0 && tail.All(char.IsDigit)) return name.Substring(0, dot);
        return name;
    }

    private static int SegmentIndexOf(string fileName, string sessionId, out bool gzipped)
    {
        gzipped = false;
        string name = fileName ?? "";
        if (!name.StartsWith(sessionId + ".", StringComparison.Ordinal)) return -1;
        string rest = name.Substring(sessionId.Length + 1);
        if (rest.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
        {
            gzipped = true;
            rest = rest.Substring(0, rest.Length - 3);
        }
        if (rest.EndsWith(".tjl", StringComparison.OrdinalIgnoreCase)) rest = rest.Substring(0, rest.Length - 4);
        else return -1;
        if (rest.Length == 0) return 0;
        return rest.All(c => c >= '0' && c <= '9') && rest.Length <= 6 && int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            ? index
            : -1;
    }

    /// <summary>流式读段：一次只持有当前行和下一行（以前整段读进 List 再解析）。</summary>
    private static JournalSegment ReadSegment(string path, int index, bool gz, Parser parser)
    {
        JournalSegment info = new JournalSegment { Path = path, Index = index, Gzipped = gz };
        bool endsWithNewline = gz || EndsWithNewline(path);
        try
        {
            using FileStream raw = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using Stream stream = gz ? new GZipStream(raw, CompressionMode.Decompress) : raw;
            using StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), false, 1 << 16);
            string? current = SafeReadLine(reader, info);
            while (current != null)
            {
                string? next = info.Truncated ? null : SafeReadLine(reader, info);
                bool last = next == null;
                ProcessLine(current, last && !endsWithNewline, info, parser);
                if (info.Truncated && last) break;
                current = next;
            }
        }
        catch (Exception)
        {
            info.Truncated = true;
        }
        return info;
    }

    private static string? SafeReadLine(StreamReader reader, JournalSegment info)
    {
        try
        {
            return reader.ReadLine();
        }
        catch (InvalidDataException)
        {
            // gzip 尾部不完整：已经读出来的行仍然有效。
            info.Truncated = true;
            return null;
        }
        catch (IOException)
        {
            info.Truncated = true;
            return null;
        }
    }

    private static void ProcessLine(string line, bool unterminatedLast, JournalSegment info, Parser parser)
    {
        if (line.Length == 0) return;
        bool ok;
        try
        {
            ok = line.Length <= MaxLineChars && parser.ParseLine(line, info);
        }
        catch (Exception)
        {
            ok = false;
        }
        if (ok)
        {
            info.Records++;
            return;
        }
        if (unterminatedLast)
        {
            // 最后一行没有换行且解析不了 = 正在写 / 崩溃截断：读到这里为止。
            info.Truncated = true;
            parser.DiscardLastMissingReference();
            return;
        }
        info.BadLines++;
        parser.ParseErrors++;
    }

    private static bool EndsWithNewline(string path)
    {
        try
        {
            using FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length == 0) return true;
            fs.Seek(-1, SeekOrigin.End);
            return fs.ReadByte() == '\n';
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static JournalSession ReadHeaderOnly(List<(int Index, string Path, bool Gzipped)> segs)
    {
        JournalSession s = new JournalSession();
        if (segs.Count == 0) return s;
        // 只扫第一段的前若干行：列表页要快，完整解析留给 Read。
        try
        {
            using FileStream raw = new FileStream(segs[0].Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using Stream stream = segs[0].Gzipped ? new GZipStream(raw, CompressionMode.Decompress) : raw;
            using StreamReader reader = new StreamReader(stream, new UTF8Encoding(false));
            for (int i = 0; i < 64; i++)
            {
                string? line = reader.ReadLine();
                if (line == null) break;
                if (line.Length > 1 << 20) continue;
                if (PyJson.LoadsOr(line, null) is not PyDict d) continue;
                string t = Py.Str(Py.Or(d.Get("t"), ""));
                if (t == "hdr")
                {
                    s.Header = HeaderFrom(d);
                    return s;
                }
            }
        }
        catch (Exception)
        {
        }
        return s;
    }

    /// <summary>数字字段的默认值不能走 Py.Or：0 是合法值但会被 Python 式 or 当成假值。</summary>
    private static long LongOf(PyDict d, string key, long fallback)
    {
        object? raw = d.Get(key);
        return raw is null ? fallback : Py.Int(raw);
    }

    internal static JournalHeader HeaderFrom(PyDict d)
    {
        return new JournalHeader
        {
            Version = (int)LongOf(d, "v", 1L),
            Session = Py.Str(Py.Or(d.Get("session"), "")),
            World = Py.Str(Py.Or(d.Get("world"), "")),
            Mc = Py.Str(Py.Or(d.Get("mc"), "")),
            Loader = Py.Str(Py.Or(d.Get("loader"), "")),
            Mod = Py.Str(Py.Or(d.Get("mod"), "")),
            DataVersion = (int)LongOf(d, "dv", 0L),
            StartMs = TimeUnits.ToMs(LongOf(d, "start", 0L)),
            Launch = Py.Str(Py.Or(d.Get("launch"), "")),
        };
    }

    /// <summary>逐行解析器：跨段共享字符串表、玩家表与变化列表。</summary>
    private sealed class Parser
    {
        private readonly JournalSession _session;
        private readonly BlockStateTable _table;
        private readonly Dictionary<int, string> _strings = new Dictionary<int, string>();
        private readonly Dictionary<int, JournalPlayer> _players = new Dictionary<int, JournalPlayer>();
        /// <summary>每格最后一条变化（以前每条 be 倒序扫全表，O(n²)）。</summary>
        private readonly Dictionary<(string, int, int, int), BlockChange> _lastByCell = new Dictionary<(string, int, int, int), BlockChange>();
        private bool _lastLineMissingRef;

        public int Records;
        public int ParseErrors;
        public int MissingReferences;

        public Parser(JournalSession session, BlockStateTable table)
        {
            _session = session;
            _table = table;
        }

        /// <summary>被当成「截断」的最后一行不算缺索引。</summary>
        public void DiscardLastMissingReference()
        {
            if (_lastLineMissingRef && MissingReferences > 0) MissingReferences--;
            _lastLineMissingRef = false;
        }

        public bool ParseLine(string line, JournalSegment segment)
        {
            _lastLineMissingRef = false;
            object? parsed = PyJson.LoadsOr(line, null);
            if (parsed is not PyDict d)
            {
                // LoadsOr 只吞 PyException；JSON 里的坏 UTF-8 之类交给外层 catch。
                return false;
            }
            string type = Py.Str(Py.Or(d.Get("t"), ""));
            switch (type)
            {
                case "hdr":
                    _session.Header = HeaderFrom(d);
                    if (segment.FirstTimeMs == 0) segment.FirstTimeMs = _session.Header.StartMs;
                    break;

                case "str":
                    {
                        int index = IndexOf(d, "i");
                        string value = Py.Str(Py.Or(d.Get("s"), ""));
                        if (value.Length == 0) throw new FormatException("str 空串"); // i18n:ignore(诊断)
                        SetString(index, value);
                        break;
                    }

                case "plr":
                    {
                        int index = IndexOf(d, "i");
                        JournalPlayer player = new JournalPlayer
                        {
                            Index = index,
                            Uuid = Py.Str(Py.Or(d.Get("uuid"), "")),
                            Name = Py.Str(Py.Or(d.Get("name"), "")),
                        };
                        // 同一 i 改名时再写一条：以最后一条为准。
                        if (_players.TryGetValue(index, out JournalPlayer? existing)) _session.Players.Remove(existing);
                        _players[index] = player;
                        _session.Players.Add(player);
                        break;
                    }

                case "blk":
                    AddBlockChange(d, segment, isBlockEntity: false);
                    break;

                case "be":
                    AddBlockChange(d, segment, isBlockEntity: true);
                    break;

                case "nat":
                    {
                        long tick = LongOf(d, "tick", 0L);
                        int n = (int)Math.Max(0L, Math.Min(int.MaxValue, LongOf(d, "n", 0L)));
                        _session.NaturalCounts[tick] = _session.NaturalCounts.TryGetValue(tick, out int old) ? old + n : n;
                        break;
                    }

                case "rb":
                    {
                        JournalRollback rb = new JournalRollback
                        {
                            Seq = LongOf(d, "q", 0L),
                            TimeMs = LongOf(d, "ts", 0L),
                            Id = Py.Str(Py.Or(d.Get("rollback"), "")),
                        };
                        if (d.Get("ops") is IEnumerable<object> ops)
                        {
                            foreach (object o in ops) rb.Operations.Add(Py.Str(o));
                        }
                        _session.Rollbacks.Add(rb);
                        if (segment.FirstTimeMs == 0 || rb.TimeMs < segment.FirstTimeMs) segment.FirstTimeMs = rb.TimeMs;
                        if (rb.TimeMs > segment.LastTimeMs) segment.LastTimeMs = rb.TimeMs;
                        break;
                    }

                case "hb":
                    ReadDropped(d, known: false);
                    break;

                case "end":
                    _session.HasEnd = true;
                    _session.EndReason = Py.Str(Py.Or(d.Get("reason"), "normal"));
                    ReadDropped(d, known: true);
                    break;

                case "err":
                    _session.HasError = true;
                    _session.ErrorCode = Py.Str(Py.Or(d.Get("code"), d.Get("type"), ""));
                    _session.ErrorMessage = Py.Str(Py.Or(d.Get("msg"), Py.Or(d.Get("message"), d.Get("reason"), "")));
                    if (_session.ErrorCode.Length == 0 && _session.ErrorMessage.Length == 0)
                        _session.ErrorMessage = PyJson.DumpsU(d);
                    ReadDropped(d, known: false);
                    break;

                default:
                    // 未知记录类型：向后兼容时直接跳过。
                    break;
            }
            Records++;
            return true;
        }

        private void ReadDropped(PyDict d, bool known)
        {
            object? raw = d.Get("dropped");
            if (raw is null) return;
            long n = Math.Max(0L, Py.Int(raw));
            if (n > _session.Dropped) _session.Dropped = n;
            if (known) _session.DroppedKnown = true;
        }

        private static int IndexOf(PyDict d, string key)
        {
            long raw = LongOf(d, key, -1L);
            if (raw < 0 || raw > MaxTableIndex) throw new FormatException("索引越界: " + key + "=" + raw); // i18n:ignore(诊断)
            return (int)raw;
        }

        private void AddBlockChange(PyDict d, JournalSegment segment, bool isBlockEntity)
        {
            long q = LongOf(d, "q", 0L);
            long ts = LongOf(d, "ts", 0L);
            int x = (int)LongOf(d, "x", 0L);
            int y = (int)LongOf(d, "y", 0L);
            int z = (int)LongOf(d, "z", 0L);
            // 维度 / 来源 / 玩家缺索引 = 索引记录丢了：整条判坏，不再回退成主世界 / 空来源 / 匿名。
            string dimension = RequireString(LongOf(d, "d", -1L), "d");
            object? rawCause = d.Get("c");
            string cause = rawCause is null ? "" : RequireString(Py.Int(rawCause), "c");
            object? rawPlayer = d.Get("p");
            string actor = "";
            string actorUuid = "";
            if (rawPlayer is not null)
            {
                long p = Py.Int(rawPlayer);
                if (p < 0 || p > MaxTableIndex || !_players.TryGetValue((int)p, out JournalPlayer? player)) throw Missing("p=" + p);
                actor = player.Name;
                actorUuid = player.Uuid;
            }

            BlockChange change = new BlockChange
            {
                Dimension = dimension,
                X = x,
                Y = y,
                Z = z,
                Seq = q,
                TimeMs = ts,
                Cause = cause.Length == 0 ? null : cause,
                Actor = actor.Length == 0 ? null : actor,
            };

            (string, int, int, int) cell = (dimension, x, y, z);
            if (isBlockEntity)
            {
                change.BeBefore = DecodeBase64(d.Get("f"), "f");
                change.BeAfter = DecodeBase64(d.Get("to"), "to");
                if (change.BeBefore == null && change.BeAfter == null) return;
                // be 记录明确记了方块实体：null 一端就是「没有方块实体」（RC-01：与 blk 的「没记录」区分）。
                change.BeRecorded = true;
                object? rawState = d.Get("s");
                if (rawState is not null)
                {
                    // 新版模组在 be 里带上当时的方块状态。
                    change.Before = _table.Intern(RequireString(Py.Int(rawState), "s"));
                    change.After = change.Before;
                }
                else
                {
                    // 旧日志：be 记录本身不带方块状态；先用本会话里该坐标最后一次已知状态占位（-1 = 未知，由来源层补）。
                    _lastByCell.TryGetValue(cell, out BlockChange? known);
                    change.Before = known?.After ?? -1;
                    change.After = change.Before;
                }
            }
            else
            {
                long f = LongOf(d, "f", -1L);
                long to = LongOf(d, "to", -1L);
                if (f < 0 || to < 0)
                {
                    // 方块状态索引缺失 = 坏记录，别把空气写进时间线。
                    throw new FormatException("blk 缺 f/to"); // i18n:ignore(诊断)
                }
                change.Before = _table.Intern(RequireString(f, "f"));
                change.After = _table.Intern(RequireString(to, "to"));
            }

            if (segment.FirstTimeMs == 0 || ts < segment.FirstTimeMs) segment.FirstTimeMs = ts;
            if (ts > segment.LastTimeMs) segment.LastTimeMs = ts;
            _session.Changes.Add(change);
            if (actorUuid.Length > 0) _session.ActorUuids[change] = actorUuid;
            _lastByCell[cell] = change;
        }

        private static byte[]? DecodeBase64(object? raw, string field)
        {
            if (raw is null) return null;
            if (raw is not string s) throw new FormatException("be." + field + " 不是字符串"); // i18n:ignore(诊断)
            if (s.Length == 0) return null;
            // 坏 base64 不能当成「没有方块实体」：那样回滚会删掉箱子里的东西。
            return Convert.FromBase64String(s);
        }

        private void SetString(int index, string value)
        {
            _strings[index] = value;
            if (index < _session.Strings.Count)
            {
                _session.Strings[index] = value;
                return;
            }
            // 索引是连续分配的；稀疏的大索引只进字典，不把列表撑到百万级。
            if (index > _session.Strings.Count + 4096) return;
            while (_session.Strings.Count < index) _session.Strings.Add("");
            _session.Strings.Add(value);
        }

        private string RequireString(long index, string field)
        {
            if (index >= 0 && index <= MaxTableIndex && _strings.TryGetValue((int)index, out string? s) && s.Length > 0) return s;
            throw Missing(field + "=" + index);
        }

        private Exception Missing(string what)
        {
            MissingReferences++;
            _lastLineMissingRef = true;
            string warning = "字符串表 / 玩家表缺索引 " + what; // i18n:ignore(诊断)
            if (_session.Warnings.Count < 200) _session.Warnings.Add(warning);
            return new FormatException(warning);
        }
    }
}
