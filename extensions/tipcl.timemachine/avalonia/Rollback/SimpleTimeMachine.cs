using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace TipCL.Core.Launcher.Rollback;

public sealed class SimpleSavePoint
{
    public string Id = "";
    public string Name = "";
    public long CreatedAt;
    public string Kind = "";
}

public sealed class SimpleSaveList
{
    public List<SimpleSavePoint> Points = new List<SimpleSavePoint>();
    public int UnavailableCount;
    public string UndoSessionId = "";
}

/// <summary>极简入口只展示完整世界恢复点；不把局部快照或内部临时备份冒充普通保存。</summary>
public static class SimpleTimeMachine
{
    public const string ViewKey = "timemachine.view";
    public static bool IsSimple(object? value) => string.Equals(Py.Str(value), "simple", StringComparison.Ordinal);
    public static bool ReadSimple() => IsSimple(Config.CONFIG.Get(ViewKey));

    public static void WriteSimple(bool simple)
    {
        Config.CONFIG.Set(ViewKey, simple ? "simple" : "advanced");
        Config.CONFIG.Save();
    }

    private static bool CompleteCoverage(SnapshotManifest manifest)
        => manifest.FullCoverage && manifest.FormatVersion >= SnapshotCoverage.FullFormat
            && manifest.FormatVersion <= SnapshotStore.CurrentFormat
            && manifest.Files.ContainsKey("level.dat") && manifest.Files.Keys.All(SnapshotCoverage.IsPersistentPath);

    public static RollbackApplyResult Restore(Instance instance, string gameDir, string world, string id)
    {
        SnapshotStore store = RollbackService.StoreFor(gameDir, world);
        using IDisposable gate = WorldLocks.Acquire(store.WorldPath, I18nCore.Tr("回滚写回"));
        SnapshotManifest? target = store.LoadManifest(id);
        if (target == null || !CompleteCoverage(target))
            throw new InvalidOperationException(I18nCore.Tr("这个保存暂时不能完整恢复，请重新查看记录。"));
        return RollbackService.RestoreSnapshot(instance, gameDir, world, id);
    }

    public static SimpleSaveList Load(SnapshotStore store, IEnumerable<SessionRecord> sessions, CancellationToken token = default)
    {
        var manifestList = store.ListManifests();
        var history = sessions.OrderByDescending(s => TimeUnits.ToSeconds(s.StartedAt))
            .ThenByDescending(s => s.EndedAt).ToList();
        var kinds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (SessionRecord session in history.Where(s => !s.External && !s.IsRollback))
        {
            if (!string.IsNullOrEmpty(session.SnapshotId)) kinds[session.SnapshotId] = I18nCore.Tr("这次游玩开始前");
            if (!string.IsNullOrEmpty(session.HeadSnapshotId)) kinds[session.HeadSnapshotId] = I18nCore.Tr("这次游玩结束后");
        }

        var result = new SimpleSaveList();
        var present = new Dictionary<string, bool>(StringComparer.Ordinal);
        var usable = new HashSet<string>(StringComparer.Ordinal);
        foreach (SnapshotManifest manifest in manifestList)
        {
            token.ThrowIfCancellationRequested();
            bool manual = manifest.Id.StartsWith("manual-", StringComparison.Ordinal);
            bool visible = manual || manifest.Name.Length > 0 || kinds.ContainsKey(manifest.Id);
            bool complete = CompleteCoverage(manifest) && TimelineSnapshots.IsSnapshotComplete(store, manifest, present);
            if (complete) usable.Add(manifest.Id);
            if (!visible) continue;
            if (!complete) { result.UnavailableCount++; continue; }
            result.Points.Add(new SimpleSavePoint
            {
                Id = manifest.Id, Name = manifest.Name, CreatedAt = TimeUnits.ToSeconds(manifest.CreatedAt),
                Kind = manual || manifest.Name.Length > 0 ? I18nCore.Tr("你保存的")
                    : kinds.TryGetValue(manifest.Id, out string? kind) ? kind : I18nCore.Tr("自动保存"),
            });
        }
        result.Points = result.Points.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id, StringComparer.Ordinal).ToList();
        SessionRecord? latest = history.FirstOrDefault();
        if (latest != null && latest.IsSnapshotRestore && usable.Contains(latest.SnapshotId))
            result.UndoSessionId = latest.Id;
        return result;
    }

    public static string TimeLabel(long seconds, DateTimeOffset now)
    {
        if (seconds <= 0) return I18nCore.Tr("时间未知");
        try
        {
            DateTime local = DateTimeOffset.FromUnixTimeSeconds(TimeUnits.ToSeconds(seconds)).ToLocalTime().DateTime;
            DateTime today = now.LocalDateTime.Date;
            string clock = local.ToString("HH:mm", CultureInfo.CurrentCulture);
            if (local.Date == today) return I18nCore.Tr("今天 {time}").Replace("{time}", clock);
            if (local.Date == today.AddDays(-1)) return I18nCore.Tr("昨天 {time}").Replace("{time}", clock);
            return local.ToString("yyyy/MM/dd HH:mm", CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException) { return I18nCore.Tr("时间未知"); }
    }

    public static string AutomaticName(DateTimeOffset now)
        => I18nCore.Tr("手动保存 {time}").Replace("{time}", now.LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.CurrentCulture));
}
