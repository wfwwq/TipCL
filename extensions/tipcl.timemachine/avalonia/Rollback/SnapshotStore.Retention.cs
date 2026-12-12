using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace TipCL.Core.Launcher.Rollback;

public sealed class SnapshotRetentionPlan
{
    public long UsageBytes;
    public long LogicalBytes;
    public long ObjectBytes;
    public long PinnedBytes;
    public long ReclaimableBytes;
    public long LimitBytes;
    public string Token = "";
    public List<string> RemoveSessions = new List<string>();
    public List<string> RemoveSnapshots = new List<string>();
    public HashSet<string> KeepSnapshots = new HashSet<string>(StringComparer.Ordinal);
    public List<string> Notes = new List<string>();
    public bool Blocked;
    public bool OverLimit => LimitBytes > 0 && UsageBytes - ReclaimableBytes > LimitBytes;
}

public sealed partial class SnapshotStore
{
    public long CapacityLimit()
    {
        string? path = ReadRoots.Select(root => Path.Combine(root, "retention-policy.json")).FirstOrDefault(File.Exists);
        if (path == null) return 0;
        PyDict d = Utils.ReadJson(path) as PyDict ?? throw new IOException("Invalid retention policy");
        return Math.Max(0, Py.Int(d.Get("capacity_bytes")));
    }

    public void SetCapacityLimit(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        using IDisposable gate = WorldLocks.Acquire(WorldPath, I18nCore.Tr("设置存档容量"));
        TimelineStore.WriteDurable(Path.Combine(Root, "retention-policy.json"), PyDict.Of("capacity_bytes", bytes));
    }

    private Dictionary<string, long> StorageReferences(SnapshotManifest manifest)
    {
        Dictionary<string, long> refs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (SnapshotFile file in manifest.Files.Values)
        {
            bool found = false;
            foreach (string root in _readRoots)
            {
                string objects = Path.Combine(root, "objects");
                string path = ObjectPathAt(objects, file.Sha);
                if (File.Exists(path))
                {
                    refs[path] = new FileInfo(path).Length;
                    found = true;
                    break;
                }
                string descriptor = path + ".parts";
                if (!File.Exists(descriptor)) continue;
                refs[descriptor] = new FileInfo(descriptor).Length;
                foreach (var piece in ReadPieces(descriptor, file.Sha, out _))
                {
                    string p = PiecePath(objects, piece.Sha);
                    if (!File.Exists(p)) throw new IOException("Missing snapshot piece: " + piece.Sha);
                    refs[p] = new FileInfo(p).Length;
                }
                found = true;
                break;
            }
            if (!found) throw new IOException("Missing snapshot object: " + file.Sha);
        }
        return refs;
    }

    private long ReclaimableStorage(ISet<string> keep)
    {
        HashSet<string> referenced = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (string root in _readRoots)
            foreach (string path in SafeEnumerate(Path.Combine(root, "sessions"), "*.json"))
            {
                SnapshotManifest m = LoadManifestFile(path) ?? throw new IOException("Invalid snapshot manifest");
                if (!_gcRoots.Contains(root) || m.Pinned || keep.Count == 0 || keep.Contains(m.Id))
                    referenced.UnionWith(m.Files.Values.Select(f => f.Sha));
                else bytes += new FileInfo(path).Length;
            }
        HashSet<string> pieces = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in _readRoots)
            foreach (string sha in referenced)
            {
                string descriptor = ObjectPathAt(Path.Combine(root, "objects"), sha) + ".parts";
                if (File.Exists(descriptor)) pieces.UnionWith(ReadPieces(descriptor, sha, out _).Select(p => p.Sha));
            }
        foreach (string root in _gcRoots)
        {
            foreach (string dir in SafeEnumerateDirs(Path.Combine(root, "objects")))
                foreach (string path in SafeEnumerate(dir, "*"))
                {
                    string name = Path.GetFileName(path);
                    bool removable = name.EndsWith(".mca", StringComparison.OrdinalIgnoreCase)
                        ? !referenced.Contains(Path.GetFileNameWithoutExtension(name))
                        : name.EndsWith(".mca.parts", StringComparison.Ordinal)
                            ? !referenced.Contains(name.Substring(0, name.Length - ".mca.parts".Length))
                            : name.EndsWith(".blk", StringComparison.Ordinal) && !pieces.Contains(Path.GetFileNameWithoutExtension(name));
                    if (removable) bytes += new FileInfo(path).Length;
                }
            foreach (string path in SafeEnumerate(Path.Combine(root, "materialized"), "*.mca"))
                bytes += new FileInfo(path).Length;
        }
        return bytes;
    }

    public SnapshotRetentionPlan PlanRetention(RollbackOptions options, ISet<string> protectedSnapshots)
    {
        using IDisposable gate = WorldLocks.Acquire(WorldPath, I18nCore.Tr("计算存档容量"));
        SnapshotRetentionPlan plan = new SnapshotRetentionPlan { UsageBytes = DiskUsage(), LimitBytes = CapacityLimit() };
        if (_readRoots.Any(root => File.Exists(Path.Combine(root, "apply-intent.json"))))
        {
            plan.Blocked = true;
            plan.Notes.Add(I18nCore.Tr("回档事务尚未完成，暂不清理"));
            return plan;
        }
        List<SnapshotManifest> manifests = ListManifests();
        List<SessionRecord> sessions = TimelineStore.LoadSessions(this, out bool damaged);
        // ListManifests 跳过坏文件；清理预览必须显式检测它们，不能误认为没有引用。
        bool invalidManifest = _readRoots.Any(root => SafeEnumerate(Path.Combine(root, "sessions"), "*.json").Any(p => LoadManifestFile(p) == null));
        if (damaged || invalidManifest)
        {
            plan.Blocked = true;
            plan.Notes.Add(I18nCore.Tr("时间线或快照清单损坏，已停止清理"));
            return plan;
        }
        Dictionary<string, Dictionary<string, long>> refs = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
        Dictionary<string, long> all = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, long> pinned = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (SnapshotManifest m in manifests)
            {
                refs[m.Id] = StorageReferences(m);
                plan.LogicalBytes += m.Files.Values.Sum(f => f.Size);
                foreach (var r in refs[m.Id]) { all[r.Key] = r.Value; if (m.Pinned) pinned[r.Key] = r.Value; }
            }
        }
        catch (Exception ex)
        {
            plan.Blocked = true;
            plan.Notes.Add(ex.Message);
            return plan;
        }
        plan.ObjectBytes = all.Values.Sum();
        plan.PinnedBytes = pinned.Values.Sum();
        HashSet<string> mandatory = new HashSet<string>(protectedSnapshots, StringComparer.Ordinal);
        foreach (SnapshotManifest m in manifests.Where(m => m.Pinned)) mandatory.Add(m.Id);
        HashSet<string> sessionProtection = new HashSet<string>(mandatory, StringComparer.Ordinal);
        // 只读回退仓库不会被 GC 删除，容量规划也不能假定它们能够释放。
        foreach (string root in _readRoots.Where(root => !_gcRoots.Contains(root)))
            foreach (string path in SafeEnumerate(Path.Combine(root, "sessions"), "*.json"))
                mandatory.Add(LoadManifestFile(path)!.Id);
        SnapshotManifest? latest = manifests.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id, StringComparer.Ordinal).FirstOrDefault();
        if (latest != null) mandatory.Add(latest.Id);
        var dependencies = sessions.ToDictionary(s => s.Id, s =>
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            if (s.SnapshotId.Length > 0) ids.Add(s.SnapshotId);
            if (s.HeadSnapshotId.Length > 0) ids.Add(s.HeadSnapshotId);
            else
                foreach (SnapshotManifest m in manifests.Where(m => m.Id.StartsWith("head-", StringComparison.Ordinal)
                    && m.CreatedAt >= s.StartedAt && m.CreatedAt <= (s.EndedAt > 0 ? s.EndedAt : s.StartedAt) + 120))
                    ids.Add(m.Id);
            return ids;
        }, StringComparer.Ordinal);
        HashSet<string> crash = new HashSet<string>(sessions.Where(s => s.Crashed).OrderByDescending(s => s.StartedAt)
            .Take(Math.Max(0, options.KeepCrashedSessions)).Select(s => s.Id), StringComparer.Ordinal);
        HashSet<string> retainedSessions = new HashSet<string>(StringComparer.Ordinal);
        long cutoff = (long)Py.Time() - (long)options.KeepDays * 86400L;
        int count = 0;
        foreach (SessionRecord session in sessions.OrderByDescending(s => s.StartedAt))
        {
            bool protectedSession = crash.Contains(session.Id) || dependencies[session.Id].Overlaps(sessionProtection);
            if (protectedSession || ((options.KeepDays <= 0 || session.StartedAt >= cutoff)
                && (options.KeepSessions <= 0 || count < options.KeepSessions)))
            {
                retainedSessions.Add(session.Id);
                if (!protectedSession) count++;
            }
        }
        HashSet<string> manual = new HashSet<string>(manifests.Where(m => m.Id.StartsWith("manual-", StringComparison.Ordinal))
            .OrderByDescending(m => m.CreatedAt).Take(Math.Max(0, options.KeepManualSnapshots)).Select(m => m.Id), StringComparer.Ordinal);

        void Recalculate()
        {
            plan.KeepSnapshots = new HashSet<string>(mandatory, StringComparer.Ordinal);
            plan.KeepSnapshots.UnionWith(manual);
            foreach (string id in retainedSessions) plan.KeepSnapshots.UnionWith(dependencies[id]);
            // 与 CollectGarbage 相同的物理引用图：包含重复对象、只读回退引用、孤儿分块与可重建缓存。
            plan.ReclaimableBytes = ReclaimableStorage(plan.KeepSnapshots);
        }
        try { Recalculate(); }
        catch (Exception ex) { plan.Blocked = true; plan.Notes.Add(ex.Message); return plan; }
        if (plan.OverLimit)
        {
            foreach (SessionRecord s in sessions.OrderBy(s => s.StartedAt))
            {
                if (!plan.OverLimit) break;
                if (crash.Contains(s.Id) || dependencies[s.Id].Overlaps(mandatory)) continue;
                retainedSessions.Remove(s.Id);
                Recalculate();
            }
            foreach (SnapshotManifest m in manifests.OrderBy(m => m.CreatedAt))
            {
                if (!plan.OverLimit) break;
                if (mandatory.Contains(m.Id)) continue;
                manual.Remove(m.Id);
                Recalculate();
            }
        }
        if (retainedSessions.Any(id => dependencies[id].Any(snapshot => !refs.ContainsKey(snapshot))))
        {
            plan.Blocked = true;
            plan.Notes.Add(I18nCore.Tr("保留会话的快照缺失，已停止清理"));
            return plan;
        }
        plan.RemoveSessions = sessions.Where(s => !retainedSessions.Contains(s.Id)).Select(s => s.Id).ToList();
        plan.RemoveSnapshots = manifests.Where(m => !plan.KeepSnapshots.Contains(m.Id)).Select(m => m.Id).ToList();
        if (plan.OverLimit) plan.Notes.Add(I18nCore.Tr("锁定恢复点、活动事务或必要数据占用超过上限，保护内容不会自动删除"));
        using SHA256 hash = SHA256.Create();
        string signature = string.Join("|", manifests.OrderBy(m => m.Id).Select(m => m.Id + ":" + m.Pinned + ":" + string.Join(",", m.Files.OrderBy(f => f.Key).Select(f => f.Key + "=" + f.Value.Sha))))
            + "|" + string.Join(",", plan.RemoveSessions) + "|" + string.Join(",", plan.KeepSnapshots.OrderBy(s => s)) + "|" + plan.LimitBytes;
        plan.Token = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", "");
        return plan;
    }
}
