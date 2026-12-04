// 伴生模组日志读取（路线 B §6）：段文件（.tjl / .tjl.gz）、字符串表、玩家表、坏行与未关闭的段。
// 契约：每行一条 NDJSON；hdr/str/plr/blk/be/nat/rb/hb/end/err。
// 读不了的会话由 SourceSelector 退回快照来源，这里只负责「尽可能多地把能读的读出来」。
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
    public long StartMs;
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
    public long FirstTimeMs;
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
    public long Records;
    public List<string> Players = new List<string>();
    public List<string> Dimensions = new List<string>();
    public Dictionary<string, int> Causes = new Dictionary<string, int>(StringComparer.Ordinal);
    public long StartMs;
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

/// <summary>一次会话的完整日志内容。</summary>
public sealed class JournalSession
{
    public string Id = "";
    public string JournalDir = "";
    public JournalHeader? Header;
    /// <summary>字符串表：方块状态、维度、来源。按 i 索引。</summary>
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

    /// <summary>格式版本高于本版认识的版本：仍然按已知字段读，但来源选择会退回快照。</summary>
    public bool FutureVersion;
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

/// <summary>会话摘要（列时间线用，不解压段）。</summary>
public sealed class JournalSummary
{
    public string Id = "";
    public JournalHeader? Header;
    public JournalIndex? Index;
    public long StartMs;
    public long EndMs;
    public int Records;
    public int Segments;
    public bool HasEnd;
    public bool HasError;
}

public static class JournalReader
{
    public const int CurrentVersion = 1;
    public const string JournalFolder = "journal";

    /// <summary>世界目录下的日志根：&lt;世界&gt;/tipcl/journal。</summary>
    public static string JournalDir(string worldDir)
        => string.IsNullOrWhiteSpace(worldDir) ? "" : Path.Combine(worldDir, "tipcl", JournalFolder);

    /// <summary>读一个会话的全部段。目录不存在 / 没有段时返回空会话（<see cref="JournalSession.Exists"/> 为 false）。</summary>
    public static JournalSession Read(string journalDir, string sessionId, BlockStateTable? table = null, Action<string>? log = null)
    {
        JournalSession session = new JournalSession
        {
            Id = sessionId ?? "",
            JournalDir = journalDir ?? "",
        };
        table ??= BlockStateTable.Shared;
        if (string.IsNullOrEmpty(sessionId) || !Directory.Exists(journalDir)) return session;

        session.Index = ReadIndex(journalDir, sessionId);
        if (session.Index != null && session.Index.Session.Length > 0) session.Id = session.Index.Session;

        List<(int Index, string Path, bool Gzipped)> segments = EnumerateSegments(journalDir, sessionId);
        if (segments.Count == 0) return session;

        Parser parser = new Parser(session, table);
        for (int i = 0; i < segments.Count; i++)
        {
            (int index, string path, bool gz) = segments[i];
            JournalSegment info = ReadSegment(path, index, gz, parser);
            info.Closed = i < segments.Count - 1;
            session.Segments.Add(info);
        }

        ResolveUnknownBlockEntityStates(session);
        if (session.Segments.Count > 0 && session.HasEnd) session.Segments[session.Segments.Count - 1].Closed = true;
        session.RecordCount = parser.Records;
        session.ParseErrors = parser.ParseErrors;

        if (session.Header == null)
        {
            session.Warnings.Add("缺少 hdr 记录");
        }
        else if (session.Header.Version > CurrentVersion)
        {
            session.FutureVersion = true;
            session.Warnings.Add("日志格式 v" + session.Header.Version + " 高于本版支持的 v" + CurrentVersion);
        }
        else if (session.Header.Version <= 0)
        {
            session.Warnings.Add("日志格式版本无效: " + session.Header.Version);
        }

        if (session.ParseErrors > 0) session.Warnings.Add("跳过 " + session.ParseErrors + " 条坏行");
        if (session.Segments.Any(s => s.Truncated)) session.Warnings.Add("日志段在最后一条完整记录后被截断");
        session.Incomplete = !session.HasEnd || session.ParseErrors > 0 || session.Segments.Any(s => s.Truncated);

        log?.Invoke($"日志: {session.Id} {session.Segments.Count} 段，{session.Changes.Count} 条变化，{session.ParseErrors} 条坏行"
            + (session.HasEnd ? "，正常结束" : "，未正常结束"));
        return session;
    }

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

    /// <summary>找会话：优先用启动器给的 session id；没有就取该世界里时间上最近的日志。</summary>
    public static string? LocateSession(string journalDir, string? preferredId, long sinceMs = 0)
    {
        if (!string.IsNullOrEmpty(preferredId) && HasJournal(journalDir, preferredId)) return preferredId;
        if (!Directory.Exists(journalDir)) return null;
        string? best = null;
        long bestStart = long.MinValue;
        foreach (JournalSummary s in List(journalDir))
        {
            long start = s.StartMs > 0 ? s.StartMs : s.EndMs;
            if (sinceMs > 0 && start > 0 && start < sinceMs - 60_000) continue;
            if (start > bestStart)
            {
                bestStart = start;
                best = s.Id;
            }
        }
        return best;
    }

    public static bool HasJournal(string journalDir, string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || !Directory.Exists(journalDir)) return false;
        return EnumerateSegments(journalDir, sessionId).Count > 0;
    }

    /// <summary>世界目录里任意会话的日志（不看 id）。</summary>
    public static bool HasAnyJournal(string journalDir)
        => Directory.Exists(journalDir) && Directory.EnumerateFiles(journalDir).Any(f => IsSegmentFile(Path.GetFileName(f)));

    /// <summary>列出所有会话：有摘要用摘要，没有就只报段文件。</summary>
    public static List<JournalSummary> List(string journalDir)
    {
        List<JournalSummary> list = new List<JournalSummary>();
        if (!Directory.Exists(journalDir)) return list;
        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(journalDir))
        {
            string? id = SessionIdOf(Path.GetFileName(file));
            if (id != null) ids.Add(id);
        }
        foreach (string id in ids)
        {
            JournalSummary summary = new JournalSummary { Id = id };
            summary.Index = ReadIndex(journalDir, id);
            if (summary.Index != null)
            {
                summary.StartMs = summary.Index.StartMs;
                summary.EndMs = summary.Index.EndMs;
                summary.Records = (int)summary.Index.Records;
                summary.HasEnd = summary.Index.HasEnd;
                summary.Segments = summary.Index.Segments.Count;
            }
            List<(int Index, string Path, bool Gzipped)> segs = EnumerateSegments(journalDir, id);
            summary.Segments = Math.Max(summary.Segments, segs.Count);
            if (summary.StartMs == 0 || summary.Records == 0)
            {
                // 摘要缺失 / 不完整：用段文件的 mtime 与大小兜底，保证列表可用。
                foreach ((_, string path, _) in segs)
                {
                    try
                    {
                        FileInfo fi = new FileInfo(path);
                        long mtime = new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                        if (summary.StartMs == 0 || mtime < summary.StartMs) summary.StartMs = mtime;
                        if (mtime > summary.EndMs) summary.EndMs = mtime;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            if (summary.Index == null)
            {
                JournalSession head = ReadHeaderOnly(journalDir, id);
                summary.Header = head.Header;
                summary.HasEnd = head.HasEnd;
                summary.HasError = head.HasError;
                if (summary.Header != null && summary.StartMs == 0) summary.StartMs = summary.Header.StartMs;
            }
            list.Add(summary);
        }
        list.Sort((a, b) => b.StartMs.CompareTo(a.StartMs));
        return list;
    }

    public static JournalIndex? ReadIndex(string journalDir, string sessionId)
    {
        string path = Path.Combine(journalDir ?? "", sessionId + ".idx.json");
        if (!File.Exists(path)) return null;
        try
        {
            if (Utils.ReadJson(path) is not PyDict d) return null;
            JournalIndex idx = new JournalIndex { Raw = d };
            idx.Session = Py.Str(Py.Or(d.Get("session"), d.Get("id"), ""));
            idx.World = Py.Str(Py.Or(d.Get("world"), ""));
            idx.Mc = Py.Str(Py.Or(d.Get("mc"), ""));
            idx.Records = Py.Int(Py.Or(d.Get("records"), Py.Or(d.Get("record_count"), d.Get("count"), 0L)));
            idx.StartMs = Py.Int(Py.Or(d.Get("start"), Py.Or(d.Get("start_ms"), d.Get("first_ts"), 0L)));
            idx.EndMs = Py.Int(Py.Or(d.Get("end"), Py.Or(d.Get("end_ms"), d.Get("last_ts"), 0L)));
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

    /// <summary>摘要校验：会话 id 一致、段文件都在、sha256 对得上。</summary>
    public static JournalIndexCheck VerifyIndex(JournalSession session)
    {
        if (session?.Index == null) return JournalIndexCheck.Pass(false, "没有摘要文件");
        JournalIndex idx = session.Index;
        if (idx.Session.Length > 0 && session.Id.Length > 0 && !string.Equals(idx.Session, session.Id, StringComparison.Ordinal))
            return JournalIndexCheck.Fail("摘要里的会话 id 与文件不一致: " + idx.Session);
        foreach (JournalIndexSegment seg in idx.Segments)
        {
            if (seg.File.Length == 0) continue;
            string path = Path.IsPathRooted(seg.File) ? seg.File : Path.Combine(session.JournalDir, seg.File);
            if (!File.Exists(path)) return JournalIndexCheck.Fail("摘要列出的段不存在: " + seg.File);
            if (seg.Sha256.Length == 0) continue;
            try
            {
                string sha = SnapshotStore.Sha256File(path);
                if (!string.Equals(sha, seg.Sha256, StringComparison.OrdinalIgnoreCase))
                    return JournalIndexCheck.Fail("段校验失败: " + seg.File);
            }
            catch (Exception ex)
            {
                return JournalIndexCheck.Fail("段校验读不了: " + seg.File + " " + ex.Message);
            }
        }
        return JournalIndexCheck.Pass(true, "摘要校验通过");
    }

    // —— 段文件 ——

    public static List<(int Index, string Path, bool Gzipped)> EnumerateSegments(string journalDir, string sessionId)
    {
        List<(int, string, bool)> list = new List<(int, string, bool)>();
        if (!Directory.Exists(journalDir) || string.IsNullOrEmpty(sessionId)) return list;
        foreach (string path in Directory.EnumerateFiles(journalDir))
        {
            string name = Path.GetFileName(path);
            int index = SegmentIndexOf(name, sessionId, out bool gz);
            if (index < 0) continue;
            list.Add((index, path, gz));
        }
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return list;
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
        return rest.All(char.IsDigit) && rest.Length <= 6 && int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            ? index
            : -1;
    }

    private static JournalSegment ReadSegment(string path, int index, bool gz, Parser parser)
    {
        JournalSegment info = new JournalSegment { Path = path, Index = index, Gzipped = gz };
        List<string> lines = new List<string>();
        try
        {
            using FileStream raw = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Stream stream = gz ? new GZipStream(raw, CompressionMode.Decompress) : raw;
            using StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), false, 1 << 16);
            string? line;
            while ((line = reader.ReadLine()) != null) lines.Add(line);
        }
        catch (InvalidDataException)
        {
            // gzip 尾部不完整：已经读出来的行仍然有效。
            info.Truncated = true;
        }
        catch (IOException)
        {
            info.Truncated = true;
        }

        bool endsWithNewline = gz || EndsWithNewline(path);
        for (int i = 0; i < lines.Count; i++)
        {
            string line = lines[i];
            if (line.Length == 0) continue;
            bool ok;
            try
            {
                ok = parser.ParseLine(line, info);
            }
            catch (Exception)
            {
                ok = false;
            }
            if (ok)
            {
                info.Records++;
                continue;
            }
            bool last = i == lines.Count - 1;
            if (last && !endsWithNewline)
            {
                // 最后一行没有换行且解析不了 = 正在写 / 崩溃截断：读到这里为止。
                info.Truncated = true;
                break;
            }
            info.BadLines++;
            parser.ParseErrors++;
        }
        return info;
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

    private static JournalSession ReadHeaderOnly(string journalDir, string sessionId)
    {
        JournalSession s = new JournalSession { Id = sessionId, JournalDir = journalDir };
        List<(int Index, string Path, bool Gzipped)> segs = EnumerateSegments(journalDir, sessionId);
        if (segs.Count == 0) return s;
        // 只扫第一段的前若干行：列表页要快，完整解析留给 Read。
        try
        {
            using FileStream raw = new FileStream(segs[0].Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Stream stream = segs[0].Gzipped ? new GZipStream(raw, CompressionMode.Decompress) : raw;
            using StreamReader reader = new StreamReader(stream, new UTF8Encoding(false));
            for (int i = 0; i < 64; i++)
            {
                string? line = reader.ReadLine();
                if (line == null) break;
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
            StartMs = LongOf(d, "start", 0L),
        };
    }

    /// <summary>逐行解析器：跨段共享字符串表、玩家表与变化列表。</summary>
    private sealed class Parser
    {
        private readonly JournalSession _session;
        private readonly BlockStateTable _table;

        public int Records;
        public int ParseErrors;

        public Parser(JournalSession session, BlockStateTable table)
        {
            _session = session;
            _table = table;
        }

        public bool ParseLine(string line, JournalSegment segment)
        {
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
                    SetString((int)LongOf(d, "i", 0L), Py.Str(Py.Or(d.Get("s"), "")));
                    break;

                case "plr":
                    _session.Players.Add(new JournalPlayer
                    {
                        Index = (int)Py.Int(Py.Or(d.Get("i"), 0L)),
                        Uuid = Py.Str(Py.Or(d.Get("uuid"), "")),
                        Name = Py.Str(Py.Or(d.Get("name"), "")),
                    });
                    break;

                case "blk":
                    AddBlockChange(d, segment, isBlockEntity: false);
                    break;

                case "be":
                    AddBlockChange(d, segment, isBlockEntity: true);
                    break;

                case "nat":
                    {
                        long tick = LongOf(d, "tick", 0L);
                        int n = (int)LongOf(d, "n", 0L);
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
                    break;

                case "end":
                    _session.HasEnd = true;
                    _session.EndReason = Py.Str(Py.Or(d.Get("reason"), "normal"));
                    break;

                case "err":
                    _session.HasError = true;
                    _session.ErrorCode = Py.Str(Py.Or(d.Get("code"), d.Get("type"), ""));
                    _session.ErrorMessage = Py.Str(Py.Or(d.Get("msg"), Py.Or(d.Get("message"), d.Get("reason"), "")));
                    if (_session.ErrorCode.Length == 0 && _session.ErrorMessage.Length == 0)
                        _session.ErrorMessage = PyJson.DumpsU(d);
                    break;

                default:
                    // 未知记录类型：向后兼容时直接跳过。
                    break;
            }
            Records++;
            return true;
        }

        private void AddBlockChange(PyDict d, JournalSegment segment, bool isBlockEntity)
        {
            long q = LongOf(d, "q", 0L);
            long ts = LongOf(d, "ts", 0L);
            string dimension = StringAt((int)LongOf(d, "d", -1L), Dimensions.Overworld);
            int x = (int)LongOf(d, "x", 0L);
            int y = (int)LongOf(d, "y", 0L);
            int z = (int)LongOf(d, "z", 0L);
            string cause = StringAt((int)LongOf(d, "c", -1L), "");
            int playerIndex = (int)LongOf(d, "p", -1L);
            string actor = playerIndex >= 0 ? _session.PlayerName(playerIndex) : "";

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

            if (isBlockEntity)
            {
                change.BeBefore = DecodeBase64(d.Get("f"));
                change.BeAfter = DecodeBase64(d.Get("to"));
                if (change.BeBefore == null && change.BeAfter == null) return;
                // be 记录本身不带方块状态；先用本会话里该坐标最后一次已知状态占位（-1 = 未知，由来源层补）。
                BlockChange? known = LastKnown(x, y, z, dimension);
                change.Before = known?.After ?? -1;
                change.After = change.Before;
            }
            else
            {
                int f = (int)LongOf(d, "f", -1L);
                int to = (int)LongOf(d, "to", -1L);
                if (f < 0 || to < 0)
                {
                    // 方块状态索引缺失 = 坏记录，别把空气写进时间线。
                    throw new FormatException("blk 缺 f/to");
                }
                change.Before = _table.Intern(StringAt(f, "minecraft:air"));
                change.After = _table.Intern(StringAt(to, "minecraft:air"));
            }

            if (segment.FirstTimeMs == 0 || ts < segment.FirstTimeMs) segment.FirstTimeMs = ts;
            if (ts > segment.LastTimeMs) segment.LastTimeMs = ts;
            _session.Changes.Add(change);
        }

        private BlockChange? LastKnown(int x, int y, int z, string dimension)
        {
            for (int i = _session.Changes.Count - 1; i >= 0; i--)
            {
                BlockChange c = _session.Changes[i];
                if (c.X == x && c.Y == y && c.Z == z && string.Equals(c.Dimension, dimension, StringComparison.Ordinal))
                    return c;
            }
            return null;
        }

        private static byte[]? DecodeBase64(object? raw)
        {
            if (raw is not string s || s.Length == 0) return null;
            try { return Convert.FromBase64String(s); }
            catch (FormatException) { return null; }
        }

        private void SetString(int index, string value)
        {
            if (index < 0) return;
            while (_session.Strings.Count <= index) _session.Strings.Add("");
            _session.Strings[index] = value;
        }

        private string StringAt(int index, string fallback)
        {
            if (index >= 0 && index < _session.Strings.Count)
            {
                string s = _session.Strings[index];
                if (!string.IsNullOrEmpty(s)) return s;
            }
            if (index >= 0) _session.Warnings.Add("字符串表缺索引 " + index);
            return fallback;
        }
    }
}
