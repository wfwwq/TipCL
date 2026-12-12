// 时间线持久化（§4 TimelineStore）：索引在 timeline.json，每个会话的变更块单独落 changes/<id>.json，
// 这样列表页不用把几万条坐标读进内存。
// 并发：timeline.json 的读-改-写（Upsert / Delete / SaveFull / Update）按文件路径进程内互斥，
// EndSession、AI 命名、回滚登记、GC 同时写不会互相覆盖丢会话。
// 迁移：读按 SnapshotStore.ReadRoots 顺序合并（主目录优先），写只写主目录；删除会把所有目录里的同 id 一起删掉。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public static partial class TimelineStore
{
    public static string TimelinePath(SnapshotStore store) => Path.Combine(store.Root, "timeline.json");

    private static readonly object _locksGate = new object();
    private static readonly Dictionary<string, object> _locks = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

    private static object LockFor(string timelinePath)
    {
        string key;
        try { key = WorldLocks.RealPath(timelinePath); } catch (Exception) { key = timelinePath; }
        lock (_locksGate)
        {
            if (!_locks.TryGetValue(key, out object? gate))
            {
                gate = new object();
                _locks[key] = gate;
            }
            return gate;
        }
    }

    public static List<SessionRecord> LoadSessions(SnapshotStore store) => LoadSessions(store, out _);

    /// <summary>
    /// 读全部会话索引。老时间线在按世界名 / 旧游戏目录的仓库里：迁移后仍然读得到，新数据只写主目录。
    /// 文件不存在 = 空；存在但读不了 / 整个解析不了（且 .bak 也不行）→ 抛 IOException，调用方不能把它当成空时间线。
    /// 单条会话字段坏了只跳过这一条，<paramref name="damaged"/>=true（保留策略 / GC 据此跳过本次回收）。
    /// </summary>
    public static List<SessionRecord> LoadSessions(SnapshotStore store, out bool damaged)
    {
        damaged = false;
        // 尚无仓库时读取的是确定的空视图，不创建锁目录；写入口仍始终预留目标路径。
        if (!store.ReadRoots.Any(Directory.Exists)) return new List<SessionRecord>();
        // 索引以原子替换发布；游戏/整理持有世界锁时仍可显示最近一次完整索引。
        lock (LockFor(TimelinePath(store)))
        {
            Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.Ordinal);
            List<SessionRecord> list = new List<SessionRecord>();
            foreach (string root in store.ReadRoots)
            {
                ReadTimelineFile(Path.Combine(root, "timeline.json"), list, seen, out bool usedBackup, null, out bool bad);
                damaged |= bad || usedBackup;
            }
            foreach (SessionRecord session in list) OperationEditing.ApplyIndex(store, session);
            list.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));
            return list;
        }
    }

    /// <summary>
    /// 读一个 timeline.json 合并进 list。文件不存在什么都不做；读不了（IO / 权限，重试后仍失败）抛错；
    /// 整个解析失败时改读 timeline.json.bak（上一次成功写入前的版本），<paramref name="usedBackup"/>=true；.bak 也不行就抛错。
    /// 单条会话解析失败：跳过这条（<paramref name="badRaw"/> 不为空时把原始 JSON 收进去，写回时原样保留），<paramref name="bad"/>=true。
    /// </summary>
    private static void ReadTimelineFile(string path, List<SessionRecord> list, Dictionary<string, bool> seen, out bool usedBackup,
        List<object>? badRaw, out bool bad)
    {
        usedBackup = false;
        bad = false;
        PyDict? d = ReadTimelineDict(path);
        if (d == null && File.Exists(path))
        {
            d = ReadTimelineDict(path + ".bak");
            if (d == null)
            {
                throw new IOException(I18nCore.Tr("时间线文件已损坏，无法读取: {path}").Replace("{path}", path));
            }
            usedBackup = true;
        }
        if (d == null) return;
        object? raw = d.Get("sessions");
        if (raw == null)
        {
            bad = true;
            badRaw?.Add(d);
            return;
        }
        if (raw is not IEnumerable<object> sessions)
        {
            bad = true;
            badRaw?.Add(raw);
            return;
        }
        foreach (object o in sessions)
        {
            SessionRecord s;
            try
            {
                if (o is not PyDict sd) throw new InvalidDataException("not an object");
                s = SessionFromJson(sd);
                if (!SnapshotStore.IsSafeId(s.Id)) throw new InvalidDataException("Invalid session id");
            }
            catch (Exception)
            {
                // 一条坏了只跳过它，后面的照读；写回时原样保留（不能因为读不懂就删掉用户的记录）
                bad = true;
                badRaw?.Add(o);
                continue;
            }
            if (s.Id.Length == 0 || seen.ContainsKey(s.Id)) continue;
            seen[s.Id] = true;
            list.Add(s);
        }
    }

    /// <summary>文件不存在或解析失败返回 null；IO 读不了（重试后）抛错。</summary>
    private static PyDict? ReadTimelineDict(string path)
    {
        if (!File.Exists(path)) return null;
        byte[]? raw = null;
        Exception? last = null;
        for (int i = 0; i < 6 && raw == null; i++)
        {
            try
            {
                using FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using MemoryStream ms = new MemoryStream();
                fs.CopyTo(ms);
                raw = ms.ToArray();
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                last = ex;
                System.Threading.Thread.Sleep(100 + 60 * i);
            }
        }
        if (raw == null) throw new IOException(I18nCore.Tr("时间线文件读不了: {path}").Replace("{path}", path) + ": " + last?.Message, last);
        try
        {
            object parsed = PyJson.Loads(Utils.DecodeUtf8Sig(raw));
            if (parsed is PyDict d) return d;
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class WriteState
    {
        public List<SessionRecord> Sessions = new List<SessionRecord>();

        /// <summary>主目录 timeline.json 里读不懂的条目（原始 JSON），写回时原样带上。</summary>
        public List<object> BadRaw = new List<object>();
    }

    /// <summary>
    /// 读-改-写用：主目录 timeline.json 整个坏了就用 .bak 的内容继续，并把坏文件另存一份；.bak 也坏 / 读不了则抛错放弃本次写入。
    /// 有单条坏条目时也先另存一份，坏条目原样写回（不丢）。
    /// </summary>
    private static WriteState LoadForWrite(SnapshotStore store)
    {
        WriteState st = new WriteState();
        Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.Ordinal);
        string primary = TimelinePath(store);
        ReadTimelineFile(primary, st.Sessions, seen, out bool usedBackup, st.BadRaw, out bool bad);
        if (usedBackup || bad)
        {
            try
            {
                string keep = Path.Combine(store.Root, (usedBackup ? "timeline.corrupt-" : "timeline.damaged-") + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".json");
                bool already = !usedBackup && Directory.GetFiles(store.Root, "timeline.damaged-*.json").Length > 0;
                if (!already) File.Copy(primary, keep, overwrite: false);
            }
            catch (Exception)
            {
                if (usedBackup) throw new IOException("timeline.json 读不出来，也备份不了，拒绝覆盖: " + primary); // i18n:ignore(日志)
            }
        }
        foreach (string root in store.FallbackRoots) ReadTimelineFile(Path.Combine(root, "timeline.json"), st.Sessions, seen, out _, null, out _);
        return st;
    }

    public static void SaveSessions(SnapshotStore store, IEnumerable<SessionRecord> sessions)
    {
        using IDisposable worldLock = WorldLocks.Acquire(store.WorldPath, RollbackService.PurposeAnalyze);
        lock (LockFor(TimelinePath(store)))
        {
            WriteSessionsLocked(store, sessions, null);
        }
    }

    private static void WriteSessionsLocked(SnapshotStore store, IEnumerable<SessionRecord> sessions, List<object>? badRaw)
    {
        List<object> outList = new List<object>();
        foreach (SessionRecord s in sessions.OrderByDescending(x => x.StartedAt)) outList.Add(SessionToJson(s));
        if (badRaw != null) outList.AddRange(badRaw);
        string path = TimelinePath(store);
        // 写前留一份能读的旧版本（timeline.json.bak）：之后主文件坏了还能从它恢复
        try
        {
            if (File.Exists(path) && ReadTimelineDict(path) != null) File.Copy(path, path + ".bak", overwrite: true);
        }
        catch (Exception)
        {
        }
        WriteDurable(path, PyDict.Of("world", store.WorldName, "sessions", outList));
    }

    public static void Upsert(SnapshotStore store, SessionRecord session)
    {
        using IDisposable worldLock = WorldLocks.Acquire(store.WorldPath, RollbackService.PurposeAnalyze);
        lock (LockFor(TimelinePath(store)))
        {
            WriteState st = LoadForWrite(store);
            st.Sessions.RemoveAll(s => s.Id == session.Id);
            st.Sessions.Add(session);
            WriteSessionsLocked(store, st.Sessions, st.BadRaw);
        }
    }

    /// <summary>
    /// 在锁内读出最新的索引记录、交给 <paramref name="mutate"/> 改、再写回（返回 false 表示不用写）。
    /// 给「后来再改一下索引」的场景用（AI 命名等），不会拿手里的旧对象覆盖别人刚写的字段。返回是否找到并写回。
    /// </summary>
    public static bool Update(SnapshotStore store, string sessionId, Func<SessionRecord, bool> mutate)
    {
        using IDisposable worldLock = WorldLocks.Acquire(store.WorldPath, RollbackService.PurposeAnalyze);
        lock (LockFor(TimelinePath(store)))
        {
            WriteState st = LoadForWrite(store);
            SessionRecord? s = st.Sessions.FirstOrDefault(x => x.Id == sessionId);
            if (s == null || !mutate(s)) return false;
            WriteSessionsLocked(store, st.Sessions, st.BadRaw);
            return true;
        }
    }

    public static void Delete(SnapshotStore store, string sessionId)
    {
        using IDisposable worldLock = WorldLocks.Acquire(store.WorldPath, RollbackService.PurposePrune);
        lock (LockFor(TimelinePath(store)))
        {
            WriteState st = LoadForWrite(store);
            st.Sessions.RemoveAll(s => s.Id == sessionId);
            WriteSessionsLocked(store, st.Sessions, st.BadRaw);
        }
        // 回退目录的 timeline.json 里也删掉，否则下次读又从老目录冒出来
        foreach (string root in store.FallbackRoots)
        {
            string path = Path.Combine(root, "timeline.json");
            if (!File.Exists(path)) continue;
            try
            {
                lock (LockFor(path))
                {
                    if (Utils.ReadJson(path) is not PyDict d || d.Get("sessions") is not IEnumerable<object> sessions) continue;
                    List<object> kept = sessions.Where(o => !(o is PyDict sd && Py.Str(Py.Or(sd.Get("id"), "")) == sessionId)).ToList();
                    if (kept.Count == sessions.Count()) continue;
                    d["sessions"] = kept;
                    Utils.WriteJson(path, d);
                }
            }
            catch (Exception)
            {
            }
        }
        if (!SnapshotStore.IsSafeId(sessionId)) return;
        // 旧覆盖层不能在同 id 再次登记时复活；重置标记同时屏蔽只读回退中的编辑。
        OperationEditing.Reset(store, sessionId);
        foreach (string root in store.ReadRoots)
        {
            string changes = Path.Combine(root, "changes", sessionId + ".json");
            try { if (File.Exists(changes)) File.Delete(changes); } catch (Exception) { }
        }
    }

    /// <summary>读一个会话的完整变更块（operations 的 Changes 会被填回）。会重读 timeline.json；手里已有索引记录时用另一个重载。</summary>
    public static SessionRecord? LoadFull(SnapshotStore store, string sessionId)
    {
        if (!store.ReadRoots.Any(Directory.Exists)) return null;
        using IDisposable worldLock = WorldLocks.Acquire(store.WorldPath, RollbackService.PurposeAnalyze, SaveManager.BusyTimeout);
        SessionRecord? s = LoadSessions(store).FirstOrDefault(x => x.Id == sessionId);
        return s == null ? null : LoadFull(store, s);
    }

    /// <summary>
    /// 用手里的索引记录（<see cref="LoadSessions"/> 的结果）读完整变更块，不再重读 timeline.json。
    /// 传入的 <paramref name="index"/> 不会被修改：返回的是填好明细的副本。
    /// </summary>
    public static SessionRecord LoadFull(SnapshotStore store, SessionRecord index)
    {
        if (!store.ReadRoots.Any(Directory.Exists)) return SessionFromJson(SessionToJson(index));
        using IDisposable worldLock = WorldLocks.Acquire(store.WorldPath, RollbackService.PurposeAnalyze, SaveManager.BusyTimeout);
        SessionRecord s = SessionFromJson(SessionToJson(index));
        FillDetails(store, s);
        // 编辑层只覆盖操作。来源/完整性等会话元数据以及自然、未记录明细必须来自最新原始记录。
        OperationEditing.ApplyIndex(store, s);
        return s;
    }

    private static void FillDetails(SnapshotStore store, SessionRecord s)
    {
        if (!SnapshotStore.IsSafeId(s.Id)) return;
        string? path = null;
        string? fromRoot = null;
        foreach (string root in store.ReadRoots)
        {
            string p = Path.Combine(root, "changes", s.Id + ".json");
            if (File.Exists(p))
            {
                path = p;
                fromRoot = root;
                break;
            }
        }
        if (path == null) return;
        try
        {
            if (Utils.ReadJson(path) is not PyDict d) return;
            int[]? map = SnapshotStore.SamePath(fromRoot!, store.Root) ? null : StateMap(store, fromRoot!);
            Dictionary<string, WorldOperation> byId = new Dictionary<string, WorldOperation>(StringComparer.Ordinal);
            foreach (WorldOperation op in s.Operations)
            {
                if (!byId.ContainsKey(op.Id)) byId[op.Id] = op;
            }
            if (d.Get("operations") is PyDict ops)
            {
                foreach (string opId in ops.Keys)
                {
                    if (byId.TryGetValue(opId, out WorldOperation? op)) op.Changes = ReadChanges(ops.Get(opId), map);
                }
            }
            if (d.Get("natural") is IEnumerable<object> nat)
            {
                s.NaturalChanges = ReadChanges(nat, map);
            }
            if (d.Get("natural_entities") is IEnumerable<object> natEnt)
            {
                s.NaturalEntityChanges = ReadEntityChanges(natEnt);
            }
            if (d.Get("entity_ops") is PyDict entOps)
            {
                foreach (string opId in entOps.Keys)
                {
                    if (byId.TryGetValue(opId, out WorldOperation? op)) op.EntityChanges = ReadEntityChanges(entOps.Get(opId));
                }
            }
            if (d.Get("player_ops") is PyDict playerOps)
            {
                foreach (string opId in playerOps.Keys)
                {
                    if (byId.TryGetValue(opId, out WorldOperation? op)) op.FileChanges = ReadFileChanges(playerOps.Get(opId));
                }
            }
            if (d.Get("unrecorded_ops") is IEnumerable<object> unrec)
            {
                // 索引里也带着 unrecorded（SessionToJson），这里先清掉再按明细重建，否则每读一次翻一倍。
                s.Unrecorded.Clear();
                foreach (object o in unrec)
                {
                    if (o is not PyDict od) continue;
                    WorldOperation op = OperationFromJson(od);
                    if (od.Get("changes") is IEnumerable<object> uc) op.Changes = ReadChanges(uc, map);
                    if (od.Get("entity_changes") is IEnumerable<object> ue) op.EntityChanges = ReadEntityChanges(ue);
                    if (od.Get("file_changes") is IEnumerable<object> uf) op.FileChanges = ReadFileChanges(uf);
                    op.DefaultSelected = false; // RV-07：不能按操作回档
                    s.Unrecorded.Add(op);
                }
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// 回退目录里的明细用的是那个目录自己的 states.idx：编号与主表一致（前缀相同）时返回 null，
    /// 否则返回「旧编号 → 主表编号」的翻译表（按规范名 intern 进主表）。旧目录没有 states.idx 时不翻译。
    /// </summary>
    internal static int[]? StateMap(SnapshotStore store, string fromRoot)
    {
        string oldPath = Path.Combine(fromRoot, "states.idx");
        if (!File.Exists(oldPath)) return null;
        BlockStateTable old = BlockStateTable.Load(oldPath);
        BlockStateTable primary = BlockStateTable.Load(store.StatesPath);
        int n = old.Count;
        bool same = n <= primary.Count;
        for (int i = 0; same && i < n; i++)
        {
            if (!string.Equals(old.Get(i), primary.Get(i), StringComparison.Ordinal)) same = false;
        }
        if (same) return null;
        int[] map = new int[n];
        for (int i = 0; i < n; i++) map[i] = primary.Intern(old.Get(i));
        return map;
    }

    public static void SaveFull(SnapshotStore store, SessionRecord session)
    {
        using IDisposable worldLock = WorldLocks.Acquire(store.WorldPath, RollbackService.PurposeAnalyze);
        if (!SnapshotStore.IsSafeId(session.Id)) throw new ArgumentException("bad session id: " + session.Id); // i18n:ignore(内部错误)
        // 时间线里的方块编号必须已经稳稳落在 states.idx 上（断电后编号不变），否则宁可不写时间线
        BlockStateTable.SyncPath(store.StatesPath);
        PyDict ops = new PyDict();
        PyDict entityOps = new PyDict();
        PyDict playerOps = new PyDict();
        foreach (WorldOperation op in session.Operations)
        {
            ops[op.Id] = WriteChanges(op.Changes);
            if (op.EntityChanges.Count > 0) entityOps[op.Id] = WriteEntityChanges(op.EntityChanges);
            if (op.FileChanges.Count > 0) playerOps[op.Id] = WriteFileChanges(op.FileChanges);
        }
        List<object> nat = WriteChanges(session.NaturalChanges);
        List<object> natEnt = WriteEntityChanges(session.NaturalEntityChanges);
        List<object> unrec = UnrecordedDetailJson(session.Unrecorded);
        lock (LockFor(TimelinePath(store)))
        {
            WriteDurable(Path.Combine(store.ChangesDir, session.Id + ".json"),
                PyDict.Of("id", session.Id, "operations", ops, "entity_ops", entityOps, "player_ops", playerOps,
                    "natural", nat, "natural_entities", natEnt, "unrecorded_ops", unrec));
            Upsert(store, session);
        }
    }

    private static List<object> UnrecordedJson(IEnumerable<WorldOperation> ops)
    {
        List<object> list = new List<object>();
        foreach (WorldOperation op in ops) list.Add(OperationToJson(op));
        return list;
    }

    /// <summary>明细文件里的「未记录的变化」：索引字段 + 变化本身（RC-05：以前只存索引字段，重新加载后变化是空的）。</summary>
    private static List<object> UnrecordedDetailJson(IEnumerable<WorldOperation> ops)
    {
        List<object> list = new List<object>();
        foreach (WorldOperation op in ops)
        {
            PyDict d = OperationToJson(op);
            d["changes"] = WriteChanges(op.Changes);
            if (op.EntityChanges.Count > 0) d["entity_changes"] = WriteEntityChanges(op.EntityChanges);
            if (op.FileChanges.Count > 0) d["file_changes"] = WriteFileChanges(op.FileChanges);
            list.Add(d);
        }
        return list;
    }

    private static List<object> WriteChanges(IEnumerable<BlockChange> changes)
    {
        List<object> list = new List<object>();
        foreach (BlockChange c in changes)
        {
            PyDict d = PyDict.Of(
                "x", (long)c.X, "y", (long)c.Y, "z", (long)c.Z,
                "b", (long)c.Before, "a", (long)c.After);
            if (c.BeBefore != null) d["bb"] = Convert.ToBase64String(c.BeBefore);
            if (c.BeAfter != null) d["ba"] = Convert.ToBase64String(c.BeAfter);
            // 「记录了 BE、两端都没有」要单独落一个标记，否则读回来就成了「没记录 BE」（RC-01）
            if (c.BeRecorded && c.BeBefore == null && c.BeAfter == null) d["bk"] = true;
            if (c.Natural) d["n"] = true;
            if (c.Seq.HasValue) d["q"] = c.Seq.Value;
            if (c.TimeMs.HasValue) d["ts"] = c.TimeMs.Value;
            if (!string.IsNullOrEmpty(c.Cause)) d["c"] = c.Cause!;
            if (!string.IsNullOrEmpty(c.Actor)) d["p"] = c.Actor!;
            if (!string.IsNullOrEmpty(c.Dimension) && c.Dimension != Dimensions.Overworld) d["d"] = c.Dimension;
            list.Add(d);
        }
        return list;
    }

    private static List<object> WriteEntityChanges(IEnumerable<EntityChange> changes)
    {
        List<object> list = new List<object>();
        foreach (EntityChange c in changes)
        {
            PyDict d = PyDict.Of(
                "cx", (long)c.ChunkX, "cz", (long)c.ChunkZ,
                "ad", (long)c.Added, "rm", (long)c.Removed, "md", (long)c.Modified);
            if (c.Before != null) d["bb"] = Convert.ToBase64String(c.Before);
            if (c.After != null) d["ba"] = Convert.ToBase64String(c.After);
            if (c.Natural) d["n"] = true;
            if (c.TopType.Length > 0) d["t"] = c.TopType;
            if (!string.IsNullOrEmpty(c.Dimension) && c.Dimension != Dimensions.Overworld) d["d"] = c.Dimension;
            List<object> box = new List<object>
            {
                (long)c.MinX, (long)c.MinY, (long)c.MinZ,
                (long)c.MaxX, (long)c.MaxY, (long)c.MaxZ,
            };
            d["box"] = box;
            list.Add(d);
        }
        return list;
    }

    private static List<EntityChange> ReadEntityChanges(object? raw)
    {
        List<EntityChange> list = new List<EntityChange>();
        if (raw is not IEnumerable<object> items) return list;
        foreach (object o in items)
        {
            if (o is not PyDict d) continue;
            EntityChange c = new EntityChange
            {
                Dimension = Py.Str(Py.Or(d.Get("d"), Dimensions.Overworld)),
                ChunkX = (int)Py.Int(Py.Or(d.Get("cx"), 0L)),
                ChunkZ = (int)Py.Int(Py.Or(d.Get("cz"), 0L)),
                Added = (int)Py.Int(Py.Or(d.Get("ad"), 0L)),
                Removed = (int)Py.Int(Py.Or(d.Get("rm"), 0L)),
                Modified = (int)Py.Int(Py.Or(d.Get("md"), 0L)),
                Natural = Py.Truthy(d.Get("n")),
                TopType = Py.Str(Py.Or(d.Get("t"), "")),
            };
            if (d.Get("bb") is string bb) { try { c.Before = Convert.FromBase64String(bb); } catch (Exception) { } }
            if (d.Get("ba") is string ba) { try { c.After = Convert.FromBase64String(ba); } catch (Exception) { } }
            if (d.Get("box") is IEnumerable<object> box)
            {
                long[] v = box.Select(Py.Int).ToArray();
                if (v.Length >= 6)
                {
                    c.MinX = (int)v[0]; c.MinY = (int)v[1]; c.MinZ = (int)v[2];
                    c.MaxX = (int)v[3]; c.MaxY = (int)v[4]; c.MaxZ = (int)v[5];
                }
            }
            list.Add(c);
        }
        return list;
    }

    private static List<object> WriteFileChanges(IEnumerable<PlayerDataChange> changes)
    {
        List<object> list = new List<object>();
        foreach (PlayerDataChange c in changes)
        {
            list.Add(PyDict.Of(
                "p", c.RelativePath,
                "bs", c.BeforeSha,
                "as", c.AfterSha,
                "sb", c.BeforeSize,
                "sa", c.AfterSize,
                "k", c.Kind));
        }
        return list;
    }

    private static List<PlayerDataChange> ReadFileChanges(object? raw)
    {
        List<PlayerDataChange> list = new List<PlayerDataChange>();
        if (raw is not IEnumerable<object> items) return list;
        foreach (object o in items)
        {
            if (o is not PyDict d) continue;
            list.Add(new PlayerDataChange
            {
                RelativePath = Py.Str(Py.Or(d.Get("p"), "")),
                BeforeSha = Py.Str(Py.Or(d.Get("bs"), "")),
                AfterSha = Py.Str(Py.Or(d.Get("as"), "")),
                BeforeSize = Py.Int(Py.Or(d.Get("sb"), 0L)),
                AfterSize = Py.Int(Py.Or(d.Get("sa"), 0L)),
                Kind = Py.Str(Py.Or(d.Get("k"), PlayerDataKind.Player)),
            });
        }
        return list;
    }

    private static List<BlockChange> ReadChanges(object? raw, int[]? map = null)
    {
        List<BlockChange> list = new List<BlockChange>();
        if (raw is not IEnumerable<object> items) return list;
        foreach (object o in items)
        {
            if (o is not PyDict d) continue;
            BlockChange c = new BlockChange
            {
                Dimension = Py.Str(Py.Or(d.Get("d"), Dimensions.Overworld)),
                X = (int)Py.Int(Py.Or(d.Get("x"), 0L)),
                Y = (int)Py.Int(Py.Or(d.Get("y"), 0L)),
                Z = (int)Py.Int(Py.Or(d.Get("z"), 0L)),
                Before = MapState((int)Py.Int(Py.Or(d.Get("b"), 0L)), map),
                After = MapState((int)Py.Int(Py.Or(d.Get("a"), 0L)), map),
                Natural = Py.Truthy(d.Get("n")),
                BeRecorded = Py.Truthy(d.Get("bk")),
                Seq = d.Get("q") is null ? null : Py.Int(d.Get("q")),
                TimeMs = d.Get("ts") is null ? null : Py.Int(d.Get("ts")),
                Cause = d.Get("c") is string cs ? cs : null,
                Actor = d.Get("p") is string ps ? ps : null,
            };
            if (d.Get("bb") is string bb) { try { c.BeBefore = Convert.FromBase64String(bb); } catch (Exception) { } }
            if (d.Get("ba") is string ba) { try { c.BeAfter = Convert.FromBase64String(ba); } catch (Exception) { } }
            list.Add(c);
        }
        return list;
    }

    private static int MapState(int id, int[]? map) => map != null && id >= 0 && id < map.Length ? map[id] : id;

    public static PyDict SessionToJson(SessionRecord s)
    {
        List<object> ops = new List<object>();
        foreach (WorldOperation op in s.Operations) ops.Add(OperationToJson(op));
        return PyDict.Of(
            "id", s.Id,
            "head", s.HeadSnapshotId,
            "crashed", s.Crashed,
            "world", s.WorldName,
            "world_path", s.WorldPath,
            "started", s.StartedAt,
            "ended", s.EndedAt,
            "data_version", (long)s.DataVersion,
            "game_version", s.GameVersion,
            "is_rollback", s.IsRollback,
            "rollback_of", s.RollbackOf,
            "snapshot", s.SnapshotId,
            "change_count", (long)s.ChangeCount,
            "natural_count", (long)s.NaturalCount,
            "new_chunks", (long)s.NewChunkCount,
            "analyzed", s.Analyzed,
            "note", s.Note,
            "world_id", s.WorldId,
            "source", (long)(int)s.Source,
            "health", (long)(int)s.Health,
            "unrecorded", UnrecordedJson(s.Unrecorded),
            "external", s.External,
            "head_data_version", (long)s.HeadDataVersion,
            "head_game_version", s.HeadGameVersion,
            "warnings", s.Warnings.Cast<object>().ToList(),
            "diff_incomplete", s.DiffIncomplete,
            "journal_sessions", s.JournalSessions.Cast<object>().ToList(),
            "operations", ops);
    }

    public static SessionRecord SessionFromJson(PyDict d)
    {
        SessionRecord s = new SessionRecord
        {
            Id = Py.Str(Py.Or(d.Get("id"), "")),
            HeadSnapshotId = Py.Str(Py.Or(d.Get("head"), "")),
            Crashed = Py.Truthy(d.Get("crashed")),
            WorldName = Py.Str(Py.Or(d.Get("world"), "")),
            WorldPath = Py.Str(Py.Or(d.Get("world_path"), "")),
            // 时间线约定是秒；早期日志来源的会话把毫秒写了进来（C-P1-5），读的时候统一成秒
            StartedAt = TimeUnits.ToSeconds(Py.Int(Py.Or(d.Get("started"), 0L))),
            EndedAt = TimeUnits.ToSeconds(Py.Int(Py.Or(d.Get("ended"), 0L))),
            DataVersion = (int)Py.Int(Py.Or(d.Get("data_version"), 0L)),
            GameVersion = Py.Str(Py.Or(d.Get("game_version"), "")),
            IsRollback = Py.Truthy(d.Get("is_rollback")),
            RollbackOf = Py.Str(Py.Or(d.Get("rollback_of"), "")),
            SnapshotId = Py.Str(Py.Or(d.Get("snapshot"), "")),
            ChangeCount = (int)Py.Int(Py.Or(d.Get("change_count"), 0L)),
            NaturalCount = (int)Py.Int(Py.Or(d.Get("natural_count"), 0L)),
            NewChunkCount = (int)Py.Int(Py.Or(d.Get("new_chunks"), 0L)),
            Analyzed = Py.Truthy(d.Get("analyzed")),
            Note = Py.Str(Py.Or(d.Get("note"), "")),
            WorldId = Py.Str(Py.Or(d.Get("world_id"), "")),
            Source = (SourceKind)(int)Py.Int(Py.Or(d.Get("source"), 0L)),
            Health = (SessionHealth)(int)Py.Int(Py.Or(d.Get("health"), 0L)),
            External = Py.Truthy(d.Get("external")),
            HeadDataVersion = (int)Py.Int(Py.Or(d.Get("head_data_version"), 0L)),
            HeadGameVersion = Py.Str(Py.Or(d.Get("head_game_version"), "")),
            DiffIncomplete = Py.Truthy(d.Get("diff_incomplete")),
        };
        if (d.Get("warnings") is IEnumerable<object> warns)
        {
            foreach (object w in warns)
            {
                if (w is string ws && ws.Length > 0) s.Warnings.Add(ws);
            }
        }
        if (d.Get("journal_sessions") is IEnumerable<object> journals)
        {
            foreach (object j in journals)
            {
                if (j is string js && js.Length > 0 && !s.JournalSessions.Contains(js)) s.JournalSessions.Add(js);
            }
        }
        if (d.Get("unrecorded") is IEnumerable<object> unrec)
        {
            foreach (object o in unrec)
            {
                if (o is not PyDict od) continue;
                WorldOperation op = OperationFromJson(od);
                op.DefaultSelected = false; // RV-07：未记录的变化不能按操作回档（旧数据也一样）
                s.Unrecorded.Add(op);
            }
        }
        if (d.Get("operations") is IEnumerable<object> ops)
        {
            foreach (object o in ops)
            {
                if (o is PyDict od) s.Operations.Add(OperationFromJson(od));
            }
        }
        return s;
    }

    private static PyDict OperationToJson(WorldOperation op)
    {
        PyDict counts = new PyDict();
        foreach (KeyValuePair<BlockCategory, int> kv in op.CategoryCounts) counts[((int)kv.Key).ToString()] = (long)kv.Value;
        List<object> top = new List<object>();
        foreach (KeyValuePair<string, int> kv in op.TopBlocks)
        {
            List<object> pair = new List<object>();
            pair.Add(kv.Key);
            pair.Add((long)kv.Value);
            top.Add(pair);
        }
        List<object> bbox = new List<object>();
        bbox.Add((long)op.MinX); bbox.Add((long)op.MinY); bbox.Add((long)op.MinZ);
        bbox.Add((long)op.MaxX); bbox.Add((long)op.MaxY); bbox.Add((long)op.MaxZ);
        return PyDict.Of(
            "id", op.Id,
            "name", op.Name,
            "category", (long)(int)op.Category,
            "dim", op.Dimension,
            "placed", (long)op.Placed,
            "removed", (long)op.Removed,
            "count", (long)op.BlockCount,
            "entity_count", (long)op.EntityCount,
            "file_count", (long)op.FileCount,
            "default_selected", op.DefaultSelected,
            "bbox", bbox,
            "counts", counts,
            "top", top,
            "session", op.SessionId,
            "kind", (long)(int)op.Kind,
            "source", (long)(int)op.Source,
            "confidence", (long)(int)op.Confidence,
            "start", op.StartMs.HasValue ? op.StartMs.Value : (long?)null,
            "end", op.EndMs.HasValue ? op.EndMs.Value : (long?)null,
            "player_uuid", op.PlayerUuid,
            "note", op.Note,
            "tags", op.Tags.Cast<object>().ToList(),
            "player", op.PlayerName);
    }

    private static WorldOperation OperationFromJson(PyDict d)
    {
        WorldOperation op = new WorldOperation
        {
            Id = Py.Str(Py.Or(d.Get("id"), "")),
            Name = Py.Str(Py.Or(d.Get("name"), "")),
            Category = (BlockCategory)(int)Py.Int(Py.Or(d.Get("category"), 0L)),
            Dimension = Py.Str(Py.Or(d.Get("dim"), Dimensions.Overworld)),
            Placed = (int)Py.Int(Py.Or(d.Get("placed"), 0L)),
            Removed = (int)Py.Int(Py.Or(d.Get("removed"), 0L)),
            SessionId = Py.Str(Py.Or(d.Get("session"), "")),
            Kind = (OperationKind)(int)Py.Int(Py.Or(d.Get("kind"), 0L)),
            Source = (SourceKind)(int)Py.Int(Py.Or(d.Get("source"), 0L)),
            // 置信度 Low = 0:不能用 Py.Or 兜底(0 是假值,会被读回 Medium)。
            Confidence = d.Get("confidence") is null ? Confidence.Medium : (Confidence)(int)Py.Int(d.Get("confidence")),
            // 列表页只读索引时也要能显示块数(明细没加载时回退到它)
            CountHint = (int)Py.Int(Py.Or(d.Get("count"), 0L)),
            EntityCountHint = (int)Py.Int(Py.Or(d.Get("entity_count"), 0L)),
            FileCountHint = (int)Py.Int(Py.Or(d.Get("file_count"), 0L)),
            // 旧时间线没有这个键：默认按「可勾选」读，玩家数据操作新写入时才是 false。
            DefaultSelected = d.Get("default_selected") is null || Py.Truthy(d.Get("default_selected")),
        };
        if (d.Get("start") is not null) op.StartMs = Py.Int(d.Get("start"));
        if (d.Get("end") is not null) op.EndMs = Py.Int(d.Get("end"));
        if (d.Get("player_uuid") is string pu) op.PlayerUuid = pu;
        if (d.Get("player") is string pn) op.PlayerName = pn;
        if (d.Get("note") is string note) op.Note = note;
        if (d.Get("tags") is IEnumerable<object> tags)
        {
            foreach (object tg in tags)
            {
                if (tg is string ts && ts.Length > 0 && !op.Tags.Contains(ts)) op.Tags.Add(ts);
            }
        }
        if (d.Get("bbox") is IEnumerable<object> bbox)
        {
            long[] v = bbox.Select(Py.Int).ToArray();
            if (v.Length >= 6)
            {
                op.MinX = (int)v[0]; op.MinY = (int)v[1]; op.MinZ = (int)v[2];
                op.MaxX = (int)v[3]; op.MaxY = (int)v[4]; op.MaxZ = (int)v[5];
            }
        }
        if (d.Get("counts") is PyDict counts)
        {
            foreach (string k in counts.Keys)
            {
                if (int.TryParse(k, out int cat)) op.CategoryCounts[(BlockCategory)cat] = (int)Py.Int(counts[k]);
            }
        }
        if (d.Get("top") is IEnumerable<object> top)
        {
            foreach (object o in top)
            {
                if (o is IEnumerable<object> pair)
                {
                    object[] arr = pair.ToArray();
                    if (arr.Length >= 2) op.TopBlocks.Add(new KeyValuePair<string, int>(Py.Str(arr[0]), (int)Py.Int(arr[1])));
                }
            }
        }
        return op;
    }
}
