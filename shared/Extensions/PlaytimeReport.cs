using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

// All consumers, including weekly charts and "last played", see the same projected
// sessions. RecordSession and ClearPlaytime work only on the original ledger.
public static partial class Playtime
{
    private static PlaytimePlan Plan => PlaytimePlan.Current(CompositionHost.Current);
    public static bool SummaryAvailable => Plan.Available;
    public static bool FilteredSummary => Plan is { Available: true, Mode: not PlaytimePlan.Aggregate.Ledger };
    public static string SummaryLabel => Caption(Plan);

    private static string Caption(PlaytimePlan plan) => !plan.Available
        ? I18nCore.Tr("时长统计扩展不可用，原始记录已保留")
        : plan.Mode switch
        {
            PlaytimePlan.Aggregate.Ledger => I18nCore.Tr("累计游玩"),
            PlaytimePlan.Aggregate.LongestPerDay => I18nCore.Tr("每日最长 · 每实例最近 500 次中筛选"),
            _ => I18nCore.Tr("筛选合计 · 每实例最近 500 次中筛选")
        };

    public static string FormatSummary(object seconds)
    {
        var plan = Plan;
        if (!plan.Available) return Caption(plan);
        string text = FormatDuration(seconds);
        return plan.Mode == PlaytimePlan.Aggregate.Ledger ? text : Caption(plan) + " · " + text;
    }

    internal static string SessionText(string version, long start, long duration)
    {
        if (start is <= 0 or > 253402300799L) return "";
        string date = DateTimeOffset.FromUnixTimeSeconds(start).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        return version + " · " + date + " · " + FormatDuration(duration);
    }

    internal static string SessionNotice(string instance, long elapsed)
    {
        string actual = I18nCore.Tr("本次游玩 ") + FormatDuration(elapsed);
        var plan = Plan;
        if (!plan.Available) return actual + " · " + Caption(plan);
        if (plan.Mode == PlaytimePlan.Aggregate.Ledger) return actual;
        string summary = FormatSummary(GetPlaytime(instance).Get("total"));
        return plan == Plan ? actual + " · " + summary : actual;
    }

    private static PyDict EmptyReport() => PyDict.Of("total", 0L, "versions", new PyDict(), "sessions", new List<object>());
    private static long Seconds(object value) => value switch
    {
        long n when n > 0 => n,
        double d when d > 0 && d < long.MaxValue => (long)d,
        _ => 0L
    };
    // Preserve fractional totals from older ledgers. New process observations use whole seconds.
    private static object StoredTotal(object value) =>
        value is double d && d >= 0 && d < long.MaxValue ? (object)d : Seconds(value);
    private static long Plus(long left, long right) => right > long.MaxValue - left ? long.MaxValue : left + right;

    private static T ReadReport<T>(Func<PlaytimePlan, PyDict, long, T> project, T empty)
    {
        var plan = Plan;
        if (!plan.Available) return empty;
        PyDict instances;
        lock (_lock)
        {
            if (Utils.ReadJson(_path()) is not PyDict data || data.Get("instances") is not PyDict rows) return empty;
            instances = rows;
        }
        var result = project(plan, instances, (long)Py.Time());
        // A revoke may happen during a full-library projection. Do not return a stale
        // report or silently disclose the unfiltered history when a choice is pending.
        return plan == Plan ? result : empty;
    }

    private static PyDict Project(PlaytimePlan plan, PyDict stored, long now)
    {
        var sessions = new List<(long Start, long Duration, string Version)>();
        if (stored.Get("sessions") is List<object> raw)
        {
            foreach (var entry in raw.Skip(Math.Max(0, raw.Count - 500)).OfType<PyDict>())
            {
                long start = Seconds(entry.Get("start"));
                long duration = Seconds(entry.Get("duration", entry.Get("seconds")));
                if (start is <= 0 or > 253402300799L || duration == 0 ||
                    entry.Get("version") is not string version || version.Length == 0 ||
                    !plan.Matches(duration, now - start)) continue;
                sessions.Add((start, duration, version));
            }
        }
        if (plan.Mode == PlaytimePlan.Aggregate.LongestPerDay)
            sessions = sessions.GroupBy(s => DateTimeOffset.FromUnixTimeSeconds(s.Start).LocalDateTime.Date)
                .Select(day => day.OrderByDescending(s => s.Duration).ThenByDescending(s => s.Start).First()).ToList();

        var versions = new PyDict();
        object total;
        if (plan.Mode == PlaytimePlan.Aggregate.Ledger)
        {
            total = StoredTotal(stored.Get("total"));
            if (stored.Get("versions") is PyDict history)
                foreach (var pair in history) versions[pair.Key] = StoredTotal(pair.Value);
        }
        else
        {
            long sum = 0;
            foreach (var session in sessions)
            {
                sum = Plus(sum, session.Duration);
                versions[session.Version] = Plus(Seconds(versions.Get(session.Version)), session.Duration);
            }
            total = sum;
        }
        var rows = sessions.OrderBy(s => s.Start)
            .Select(s => (object)PyDict.Of("start", s.Start, "duration", s.Duration, "version", s.Version)).ToList();
        return PyDict.Of("total", total, "versions", versions, "sessions", rows);
    }

    public static PyDict GetPlaytime(object instance_name) =>
        ReadReport((plan, instances, now) => instances.Get(Py.Str(instance_name)) is PyDict stored
            ? Project(plan, stored, now) : EmptyReport(), EmptyReport());

    public static object GetAllPlaytime() => ReadReport((plan, instances, now) =>
    {
        var all = new PyDict();
        foreach (var pair in instances)
            if (pair.Value is PyDict stored)
            {
                var row = Project(plan, stored, now);
                if (plan.Mode == PlaytimePlan.Aggregate.Ledger || Seconds(row.Get("total")) > 0) all[pair.Key] = row;
            }
        return all;
    }, new PyDict());

    public static object GetTotalPlaytime() => ReadReport<object>((plan, instances, now) =>
    {
        object total = 0L;
        foreach (var stored in instances.Values.OfType<PyDict>())
        {
            var row = plan.Mode == PlaytimePlan.Aggregate.Ledger ? stored : Project(plan, stored, now);
            var value = StoredTotal(row.Get("total"));
            total = total is long a && value is long b ? (object)Plus(a, b) : Add(total, value);
        }
        return total;
    }, 0L);
}
