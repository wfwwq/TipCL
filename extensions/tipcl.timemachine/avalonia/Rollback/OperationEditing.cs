using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.Core.Launcher.Rollback;

public sealed class RollbackArea
{
    public string Dimension = Dimensions.Overworld;
    public int MinX, MinY = -2048, MinZ, MaxX, MaxY = 2047, MaxZ;
    public bool Contains(BlockChange c) => c.Dimension == Dimension && c.X >= MinX && c.X <= MaxX
        && c.Y >= MinY && c.Y <= MaxY && c.Z >= MinZ && c.Z <= MaxZ;
    public void Validate()
    {
        if (string.IsNullOrEmpty(Dimension) || MinX > MaxX || MinY > MaxY || MinZ > MaxZ)
            throw new ArgumentException(I18nCore.Tr("区域范围不合法"));
    }
}

/// <summary>编辑只写独立覆盖层，原始时间线和变化文件保持不动。</summary>
public static class OperationEditing
{
    private static string FilePath(SnapshotStore store, string id)
    {
        if (!SnapshotStore.IsSafeId(id)) throw new ArgumentException("Invalid session id");
        return Path.Combine(store.Root, "edits", id + ".json");
    }

    internal static SessionRecord? Read(SnapshotStore store, string id)
    {
        _ = FilePath(store, id);
        string? source = store.ReadRoots.FirstOrDefault(root => File.Exists(Path.Combine(root, "edits", id + ".json")));
        if (source == null) return null;
        string path = Path.Combine(source, "edits", id + ".json");
        if (Utils.ReadJson(path) is PyDict marker && Py.Truthy(marker.Get("reset"))) return null;
        int[]? map = SnapshotStore.SamePath(source, store.Root) ? null : TimelineStore.StateMap(store, source);
        SessionRecord edited = TimelineStore.ReadSessionData(path, map);
        if (edited.Id != id) throw new IOException("Operation overlay identity mismatch");
        return edited;
    }

    internal static void ApplyIndex(SnapshotStore store, SessionRecord session)
    {
        SessionRecord? edited = Read(store, session.Id);
        if (edited != null) session.Operations = edited.Operations;
    }

    private static SessionRecord Editable(SnapshotStore store, string session)
    {
        SessionRecord s = TimelineStore.LoadFull(store, session) ?? throw new IOException(I18nCore.Tr("会话不存在"));
        if (s.External || s.IsRollback) throw new IOException(I18nCore.Tr("外部会话和撤销记录不支持编辑"));
        return s;
    }

    private static void Save(SnapshotStore store, SessionRecord session)
        => TimelineStore.WriteSessionData(store, session, FilePath(store, session.Id));

    public static void Rename(SnapshotStore store, string session, string operation, string name)
    {
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, I18nCore.Tr("重命名操作"));
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160) throw new ArgumentException(I18nCore.Tr("操作名称需为 1–160 个字符"));
        SessionRecord s = Editable(store, session);
        WorldOperation op = s.Operations.FirstOrDefault(o => o.Id == operation) ?? throw new IOException("Operation missing");
        op.Name = name.Trim();
        if (!op.Tags.Contains("user-named")) op.Tags.Add("user-named");
        Save(store, s);
    }

    public static string Merge(SnapshotStore store, string session, IEnumerable<string> operations, string name)
    {
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, I18nCore.Tr("合并操作"));
        SessionRecord s = Editable(store, session);
        HashSet<string> ids = new HashSet<string>(operations, StringComparer.Ordinal);
        List<WorldOperation> selected = s.Operations.Where(o => ids.Contains(o.Id)).ToList();
        if (selected.Count < 2 || selected.Count != ids.Count) throw new ArgumentException(I18nCore.Tr("请选择同一会话中的至少两个操作"));
        if (selected.Select(o => o.Dimension).Distinct().Count() != 1)
            throw new ArgumentException(I18nCore.Tr("请按维度分别合并操作"));
        // 非相邻操作合并后移到第一项；若跳过的操作改过同一目标，会颠倒净变化的先后次序。
        var blockKeys = new HashSet<(string, int, int, int)>(selected.SelectMany(o => o.Changes).Select(Key));
        var entityKeys = new HashSet<(string, int, int)>(selected.SelectMany(o => o.EntityChanges).Select(c => (c.Dimension, c.ChunkX, c.ChunkZ)));
        var fileKeys = new HashSet<string>(selected.SelectMany(o => o.FileChanges).Select(c => c.RelativePath.Replace((char)92, '/')), StringComparer.Ordinal);
        foreach (WorldOperation between in s.Operations.Skip(s.Operations.IndexOf(selected[0])).Take(s.Operations.IndexOf(selected[selected.Count - 1]) - s.Operations.IndexOf(selected[0])))
        {
            if (ids.Contains(between.Id)) continue;
            if (between.Changes.Any(c => blockKeys.Contains(Key(c)))
                || between.EntityChanges.Any(c => entityKeys.Contains((c.Dimension, c.ChunkX, c.ChunkZ)))
                || between.FileChanges.Any(c => fileKeys.Contains(c.RelativePath.Replace((char)92, '/'))))
                throw new IOException(I18nCore.Tr("合并会改变交错操作的先后顺序，请同时选择中间修改过相同位置的操作"));
        }
        WorldOperation merged = Copy(selected[0], name);
        merged.Changes = selected.SelectMany(o => o.Changes).ToList();
        merged.EntityChanges = selected.SelectMany(o => o.EntityChanges).ToList();
        merged.FileChanges = selected.SelectMany(o => o.FileChanges).ToList();
        merged.Tags = selected.SelectMany(o => o.Tags.Concat(new[] { "edited-from:" + o.Id })).Concat(new[] { "user-named" }).Distinct().ToList();
        merged.Confidence = selected.Min(o => o.Confidence);
        merged.DefaultSelected = selected.All(o => o.DefaultSelected);
        Refresh(merged);
        int first = s.Operations.IndexOf(selected[0]);
        s.Operations.RemoveAll(o => ids.Contains(o.Id));
        s.Operations.Insert(first, merged);
        Save(store, s);
        return merged.Id;
    }

    public static string Split(SnapshotStore store, string session, string operation, RollbackArea area)
    {
        area.Validate();
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, I18nCore.Tr("拆分操作"));
        SessionRecord s = Editable(store, session);
        WorldOperation op = s.Operations.FirstOrDefault(o => o.Id == operation) ?? throw new IOException("Operation missing");
        List<BlockChange> inside = op.Changes.Where(area.Contains).ToList();
        if (inside.Count == 0 || inside.Count == op.Changes.Count)
            throw new ArgumentException(I18nCore.Tr("框选范围必须包含操作的一部分方块"));
        ValidatePartners(op.Changes, inside, RollbackService.TableFor(store));
        WorldOperation part = Copy(op, op.Name + " · " + I18nCore.Tr("选区"));
        WorldOperation rest = Copy(op, op.Name + " · " + I18nCore.Tr("其余"));
        part.Changes = inside;
        rest.Changes = op.Changes.Where(c => !area.Contains(c)).ToList();
        // 实体当前是整区块，玩家数据是整文件；不能随方块矩形默默裁掉一部分。
        rest.EntityChanges = new List<EntityChange>(op.EntityChanges);
        rest.FileChanges = new List<PlayerDataChange>(op.FileChanges);
        Refresh(part); Refresh(rest);
        int index = s.Operations.IndexOf(op);
        s.Operations.RemoveAt(index);
        s.Operations.Insert(index, rest);
        s.Operations.Insert(index, part);
        Save(store, s);
        return part.Id;
    }

    public static void Reset(SnapshotStore store, string session)
    {
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, I18nCore.Tr("恢复原始操作划分"));
        string path = FilePath(store, session);
        // 主仓库中的重置标记也屏蔽只读旧仓库里的编辑，不改动历史数据。
        TimelineStore.WriteDurable(path, PyDict.Of("reset", true));
    }

    private static WorldOperation Copy(WorldOperation source, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 160) throw new ArgumentException("Invalid operation name");
        SessionRecord wrapper = new SessionRecord { Operations = new List<WorldOperation> { source } };
        WorldOperation copy = TimelineStore.SessionFromJson(TimelineStore.SessionToJson(wrapper)).Operations[0];
        copy.Id = "edit-" + Guid.NewGuid().ToString("N");
        copy.Name = name;
        copy.Tags.Add("edited-from:" + source.Id);
        copy.Tags.Add("user-named");
        copy.Changes = new List<BlockChange>();
        copy.EntityChanges = new List<EntityChange>();
        copy.FileChanges = new List<PlayerDataChange>();
        return copy;
    }

    private static void Refresh(WorldOperation op)
    {
        op.CountHint = op.Changes.Count;
        op.EntityCountHint = op.EntityChanges.Sum(c => c.EntityCount);
        op.FileCountHint = op.FileChanges.Count;
        if (op.Changes.Count > 0) op.Recompute();
    }

    public static void ValidatePartners(IEnumerable<BlockChange> all, IEnumerable<BlockChange> chosen, BlockStateTable table)
    {
        HashSet<(string, int, int, int)> selected = new HashSet<(string, int, int, int)>(chosen.Select(Key));
        Dictionary<(string, int, int, int), BlockChange> lookup = all.GroupBy(Key).ToDictionary(g => g.Key, g => g.Last());
        foreach (BlockChange change in chosen)
        {
            foreach (int state in new[] { change.Before, change.After })
            {
                var partner = Partner(table, state, change);
                if (partner == null) continue;
                // 配对方块没有变化时无需选它（例如只改变双箱一侧的物品），不能凭空要求时间线里不存在的记录。
                if (lookup.ContainsKey(partner.Value) && !selected.Contains(partner.Value))
                    throw new IOException(I18nCore.Tr("选区切断关联方块，请将门、床或双箱的另一部分一并选中：")
                        + partner.Value.Item2 + "," + partner.Value.Item3 + "," + partner.Value.Item4);
            }
        }
    }

    private static (string, int, int, int) Key(BlockChange c) => (c.Dimension, c.X, c.Y, c.Z);

    private static (string, int, int, int)? Partner(BlockStateTable table, int state, BlockChange c)
    {
        string name = table.NameOf(state);
        string properties = table.PropertiesOf(state).Trim('[', ']');
        var props = properties.Split(',').Where(p => p.Contains("=")).Select(p => p.Split('='))
            .ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        string Get(string p) => props.TryGetValue(p, out string? value) ? value : "";
        int x = c.X, y = c.Y, z = c.Z;
        if (name.EndsWith("_door", StringComparison.Ordinal) || Get("half") == "upper" || Get("half") == "lower")
        {
            if (Get("half") != "upper" && Get("half") != "lower") return null;
            y += Get("half") == "lower" ? 1 : -1;
        }
        else if (name.EndsWith("_bed", StringComparison.Ordinal))
        {
            (int dx, int dz) = Facing(Get("facing"));
            int sign = Get("part") == "foot" ? 1 : -1;
            x += dx * sign; z += dz * sign;
        }
        else if ((name == "minecraft:chest" || name == "minecraft:trapped_chest") && (Get("type") == "left" || Get("type") == "right"))
        {
            (int dx, int dz) = Facing(Get("facing"));
            int sign = Get("type") == "left" ? 1 : -1;
            x += -dz * sign; z += dx * sign;
        }
        else return null;
        return (c.Dimension, x, y, z);
    }

    private static (int, int) Facing(string facing)
        => facing == "north" ? (0, -1) : facing == "south" ? (0, 1) : facing == "west" ? (-1, 0) : (1, 0);
}
