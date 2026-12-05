// 时间线持久化（§4 TimelineStore）：索引在 timeline.json，每个会话的变更块单独落 changes/<id>.json，
// 这样列表页不用把几万条坐标读进内存。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public static class TimelineStore
{
    public static string TimelinePath(SnapshotStore store) => Path.Combine(store.Root, "timeline.json");

    public static List<SessionRecord> LoadSessions(SnapshotStore store)
    {
        // 老时间线在按世界名的目录里：world-id 迁移后仍然读得到，新数据只写新目录。
        Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.Ordinal);
        List<SessionRecord> list = new List<SessionRecord>();
        ReadTimelineFile(TimelinePath(store), list, seen);
        if (store.LegacyRoot != null) ReadTimelineFile(Path.Combine(store.LegacyRoot, "timeline.json"), list, seen);
        list.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));
        return list;
    }

    private static void ReadTimelineFile(string path, List<SessionRecord> list, Dictionary<string, bool> seen)
    {
        if (!File.Exists(path)) return;
        try
        {
            if (Utils.ReadJson(path) is not PyDict d || d.Get("sessions") is not IEnumerable<object> sessions) return;
            foreach (object o in sessions)
            {
                if (o is not PyDict sd) continue;
                SessionRecord s = SessionFromJson(sd);
                if (s.Id.Length == 0 || seen.ContainsKey(s.Id)) continue;
                seen[s.Id] = true;
                list.Add(s);
            }
        }
        catch (Exception)
        {
        }
    }

    public static void SaveSessions(SnapshotStore store, IEnumerable<SessionRecord> sessions)
    {
        List<object> outList = new List<object>();
        foreach (SessionRecord s in sessions.OrderByDescending(x => x.StartedAt)) outList.Add(SessionToJson(s));
        Utils.WriteJson(TimelinePath(store), PyDict.Of("world", store.WorldName, "sessions", outList));
    }

    public static void Upsert(SnapshotStore store, SessionRecord session)
    {
        List<SessionRecord> all = LoadSessions(store);
        all.RemoveAll(s => s.Id == session.Id);
        all.Add(session);
        SaveSessions(store, all);
    }

    public static void Delete(SnapshotStore store, string sessionId)
    {
        List<SessionRecord> all = LoadSessions(store);
        all.RemoveAll(s => s.Id == sessionId);
        SaveSessions(store, all);
        string changes = Path.Combine(store.ChangesDir, sessionId + ".json");
        try { if (File.Exists(changes)) File.Delete(changes); } catch (Exception) { }
        if (store.LegacyRoot != null)
        {
            string legacy = Path.Combine(store.LegacyRoot, "changes", sessionId + ".json");
            try { if (File.Exists(legacy)) File.Delete(legacy); } catch (Exception) { }
        }
    }

    /// <summary>读一个会话的完整变更块（operations 的 Changes 会被填回）。</summary>
    public static SessionRecord? LoadFull(SnapshotStore store, string sessionId)
    {
        SessionRecord? s = LoadSessions(store).FirstOrDefault(x => x.Id == sessionId);
        if (s == null) return null;
        string path = Path.Combine(store.ChangesDir, sessionId + ".json");
        if (!File.Exists(path) && store.LegacyRoot != null)
            path = Path.Combine(store.LegacyRoot, "changes", sessionId + ".json");
        if (!File.Exists(path)) return s;
        try
        {
            if (Utils.ReadJson(path) is not PyDict d) return s;
            if (d.Get("operations") is PyDict ops)
            {
                foreach (string opId in ops.Keys)
                {
                    WorldOperation? op = s.Operations.FirstOrDefault(o => o.Id == opId);
                    if (op == null) continue;
                    op.Changes = ReadChanges(ops.Get(opId));
                }
            }
            if (d.Get("natural") is IEnumerable<object> nat)
            {
                s.NaturalChanges = ReadChanges(nat);
            }
            if (d.Get("natural_entities") is IEnumerable<object> natEnt)
            {
                s.NaturalEntityChanges = ReadEntityChanges(natEnt);
            }
            if (d.Get("entity_ops") is PyDict entOps)
            {
                foreach (string opId in entOps.Keys)
                {
                    WorldOperation? op = s.Operations.FirstOrDefault(o => o.Id == opId);
                    if (op != null) op.EntityChanges = ReadEntityChanges(entOps.Get(opId));
                }
            }
            if (d.Get("player_ops") is PyDict playerOps)
            {
                foreach (string opId in playerOps.Keys)
                {
                    WorldOperation? op = s.Operations.FirstOrDefault(o => o.Id == opId);
                    if (op != null) op.FileChanges = ReadFileChanges(playerOps.Get(opId));
                }
            }
            if (d.Get("unrecorded_ops") is IEnumerable<object> unrec)
            {
                // 索引里也带着 unrecorded（SessionToJson），这里先清掉再按明细重建，否则每读一次翻一倍。
                s.Unrecorded.Clear();
                foreach (object o in unrec)
                {
                    if (o is PyDict od) s.Unrecorded.Add(OperationFromJson(od));
                }
            }
        }
        catch (Exception)
        {
        }
        return s;
    }

    public static void SaveFull(SnapshotStore store, SessionRecord session)
    {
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
        List<object> unrec = UnrecordedJson(session.Unrecorded);
        Utils.WriteJson(Path.Combine(store.ChangesDir, session.Id + ".json"),
            PyDict.Of("id", session.Id, "operations", ops, "entity_ops", entityOps, "player_ops", playerOps,
                "natural", nat, "natural_entities", natEnt, "unrecorded_ops", unrec));
        Upsert(store, session);
    }

    private static List<object> UnrecordedJson(IEnumerable<WorldOperation> ops)
    {
        List<object> list = new List<object>();
        foreach (WorldOperation op in ops) list.Add(OperationToJson(op));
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

    private static List<BlockChange> ReadChanges(object? raw)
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
                Before = (int)Py.Int(Py.Or(d.Get("b"), 0L)),
                After = (int)Py.Int(Py.Or(d.Get("a"), 0L)),
                Natural = Py.Truthy(d.Get("n")),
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

    public static PyDict SessionToJson(SessionRecord s)
    {
        List<object> ops = new List<object>();
        foreach (WorldOperation op in s.Operations) ops.Add(OperationToJson(op));
        return PyDict.Of(
            "id", s.Id,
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
            "operations", ops);
    }

    public static SessionRecord SessionFromJson(PyDict d)
    {
        SessionRecord s = new SessionRecord
        {
            Id = Py.Str(Py.Or(d.Get("id"), "")),
            WorldName = Py.Str(Py.Or(d.Get("world"), "")),
            WorldPath = Py.Str(Py.Or(d.Get("world_path"), "")),
            StartedAt = Py.Int(Py.Or(d.Get("started"), 0L)),
            EndedAt = Py.Int(Py.Or(d.Get("ended"), 0L)),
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
        };
        if (d.Get("unrecorded") is IEnumerable<object> unrec)
        {
            foreach (object o in unrec)
            {
                if (o is PyDict od) s.Unrecorded.Add(OperationFromJson(od));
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
            "player", op.PlayerName,
            "ai_name", op.AiName,
            "ai_kind", op.AiKind);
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
        if (d.Get("ai_name") is string an && an.Length > 0) op.AiName = an;
        if (d.Get("ai_kind") is string ak && ak.Length > 0) op.AiKind = ak;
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
