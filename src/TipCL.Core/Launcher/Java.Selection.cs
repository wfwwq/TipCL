using System;
using System.Collections.Generic;

namespace TipCL.Core.Launcher;

public static partial class Java
{
    private static bool IsAcquisitionCancelled(Exception error)
        => error is OperationCanceledException || Downloader.IsCancel(error);

    // runtime.meta.json describes the original install. The JDK at that path may
    // have changed since; use the current executable's version before running it.
    private static string FindRunnableJava(long required, bool allowHigher, bool preferExact, bool needX86 = false)
    {
        return Match(ListInstalledJavas()) ?? Match(FindSystemJavas());

        string Match(IEnumerable<object> candidates)
        {
            string best = null;
            long bestMajor = long.MaxValue;
            foreach (PyDict row in candidates)
            {
                string exe = Py.Str(row["exe"]);
                if (needX86 && !Py.S(row.Get("dir")).Contains("x86") && !exe.Contains("x86")) continue;
                long? major = GetJavaMajor(exe);
                if (major == required) return exe;
                if (!allowHigher || !major.HasValue || major.Value < required) continue;
                if (!preferExact) return exe;
                if (best == null || major.Value < bestMajor) { best = exe; bestMajor = major.Value; }
            }
            return best;
        }
    }

    public static string PickJavaForVersion(PyDict version_json, object prefer = null)
    {
        long required = RequiredJavaMajor(version_json);
        if (Py.Truthy(prefer))
        {
            string exe = _PreferToExe(prefer);
            if (exe != null && GetJavaMajor(exe) >= required) return exe;
        }
        bool needX86 = _IsLegacy32bit(version_json);
        return FindRunnableJava(required, allowHigher: !needX86 && required >= 17, preferExact: true, needX86: needX86);
    }

    public static string JavaForInstaller(string loader, DownloadManager dm, Action<string, long, long> on_progress = null, long minMajor = 17L)
    {
        bool legacy = loader == "forge-legacy";
        long required = legacy ? 8L : Math.Max(17L, minMajor);
        return FindRunnableJava(required, allowHigher: !legacy, preferExact: false)
            ?? InstallAdoptiumCore(dm, required, on_progress, false, null, forExecution: true);
    }

    public static string EnsureJavaForVersion(PyDict version_json, DownloadManager dm, Action<string, long, long> on_progress = null, bool force = false)
    {
        string selected = PickJavaForVersion(version_json);
        if (!force && selected != null) return selected;
        long required = RequiredJavaMajor(version_json);
        object component = Py.DictOr(version_json?.Get("javaVersion")).Get("component");
        if (Py.Truthy(component) && !Py.Eq(component, "jre-legacy"))
        {
            try
            {
                string exe = InstallMojangRuntimeCore(dm, Py.Str(component), on_progress, force, required);
                if (exe != null && GetJavaMajor(exe) >= required) return exe;
            }
            catch (Exception e) when (!IsAcquisitionCancelled(e))
            {
                Utils.log.Warning("Mojang 运行时下载失败，回退 Adoptium: %s", Py.ExcStr(e));
            }
        }
        string arch = _IsLegacy32bit(version_json) ? "x86" : null;
        return InstallAdoptiumCore(dm, required, on_progress, force, arch, forExecution: true);
    }
}
