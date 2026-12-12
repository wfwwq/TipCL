using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback.Companion;

/// <summary>Read historical correlation records; never load an executable named by one.</summary>
public sealed class CompanionLaunchRecord
{
    public const string FileName = "companion-launch.json";
    public const string DirName = "companion-launch";

    /// <summary>记录与 pending.started 的最大时间差：记录总是在 BeginSession 之前写。</summary>
    public const long MaxLeadMs = 30L * 60L * 1000L;

    /// <summary>按令牌分的记录文件保留这么久（之后启动时顺手清掉）。</summary>
    public const long KeepMs = 7L * 24L * 3600L * 1000L;

    public string Launch = "";
    public bool Injected;
    public string Reason = "";
    public string JarPath = "";
    public string Sha256 = "";
    public string Mc = "";
    public string Loader = "";
    /// <summary>毫秒。</summary>
    public long CreatedMs;

    /// <summary>旧版的单文件位置（只读兼容）。</summary>
    public static string PathFor(string gameDir) => Path.Combine(RollbackService.TimeMachineRoot(gameDir ?? ""), FileName);

    public static string DirFor(string gameDir) => Path.Combine(RollbackService.TimeMachineRoot(gameDir ?? ""), DirName);

    private static CompanionLaunchRecord? ReadFile(string path)
    {
        try
        {
            SaveSafety.RejectLink(path);
            if (!File.Exists(path) || new FileInfo(path).Length > 262144 || Utils.ReadJson(path) is not PyDict d) return null;
            CompanionLaunchRecord r = new CompanionLaunchRecord
            {
                Launch = Py.Str(Py.Or(d.Get("launch"), "")),
                Injected = Py.Truthy(d.Get("injected")),
                Reason = Py.Str(Py.Or(d.Get("reason"), "")),
                JarPath = Py.Str(Py.Or(d.Get("jar"), "")),
                Sha256 = Py.Str(Py.Or(d.Get("sha256"), "")),
                Mc = Py.Str(Py.Or(d.Get("mc"), "")),
                Loader = Py.Str(Py.Or(d.Get("loader"), "")),
                CreatedMs = TimeUnits.ToMs(Py.Int(Py.Or(d.Get("created"), 0L))),
            };
            if (!JournalReader.IsSafeSessionId(r.Launch)) r.Launch = "";
            return r;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>这个游戏目录的全部启动记录（按令牌分的 + 旧版单文件），按写入时间升序。</summary>
    public static List<CompanionLaunchRecord> ReadAll(string gameDir)
    {
        List<CompanionLaunchRecord> list = new List<CompanionLaunchRecord>();
        if (string.IsNullOrEmpty(gameDir)) return list;
        try
        {
            string dir = DirFor(gameDir);
            SaveSafety.RejectLink(dir);
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
                {
                    CompanionLaunchRecord? r = ReadFile(file);
                    if (r != null) list.Add(r);
                }
            }
        }
        catch (Exception)
        {
        }
        CompanionLaunchRecord? legacy = ReadFile(PathFor(gameDir));
        if (legacy != null && !list.Any(r => r.Launch.Length > 0 && r.Launch == legacy.Launch)) list.Add(legacy);
        list.Sort((a, b) => a.CreatedMs.CompareTo(b.CreatedMs));
        return list;
    }

    /// <summary>最近一次启动的记录。</summary>
    public static CompanionLaunchRecord? Read(string gameDir)
    {
        List<CompanionLaunchRecord> all = ReadAll(gameDir);
        return all.Count == 0 ? null : all[all.Count - 1];
    }

    /// <summary>按令牌找启动记录（pending 记下了令牌时用它，不靠时间猜）。</summary>
    public static CompanionLaunchRecord? ForLaunch(string gameDir, string launch)
    {
        if (string.IsNullOrEmpty(launch) || !JournalReader.IsSafeSessionId(launch)) return null;
        return ReadFile(Path.Combine(DirFor(gameDir), launch + ".json"))
            ?? ReadAll(gameDir).FirstOrDefault(r => r.Launch == launch);
    }

    /// <summary>
    /// 找属于某个 pending 会话的启动记录：记录写在 BeginSession 之前不久。
    /// <paramref name="sessionStart"/> 秒或毫秒都行；对不上（更早的启动 / 之后又启动过）返回 null。
    /// 同一目录同时有几次启动时取「会话开始前最近写的那一条」（都在之后才取最早的一条）。
    /// </summary>
    public static CompanionLaunchRecord? ForSession(string gameDir, long sessionStart)
    {
        long startMs = TimeUnits.ToMs(sessionStart);
        if (startMs <= 0) return null;
        CompanionLaunchRecord? before = null;
        CompanionLaunchRecord? after = null;
        foreach (CompanionLaunchRecord r in ReadAll(gameDir))
        {
            if (r.CreatedMs <= 0) continue;
            if (r.CreatedMs > startMs + 120_000L) continue;
            if (r.CreatedMs < startMs - MaxLeadMs) continue;
            if (r.CreatedMs <= startMs)
            {
                if (before == null || r.CreatedMs >= before.CreatedMs) before = r;
            }
            else if (after == null || r.CreatedMs < after.CreatedMs)
            {
                after = r;
            }
        }
        return before ?? after;
    }
}
