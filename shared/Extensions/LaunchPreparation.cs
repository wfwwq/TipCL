using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>Host-side interpreter shared by the two real launchers. It runs once, after
/// preflight and authentication; no user operation is retried with a different recipe.</summary>
internal static class LaunchPreparation
{
    internal static (PyDict Options, string JavaPath, PyDict Version, PyDict RawVersion, JavaRuntimePlan? Runtime) Run(
        LaunchWorkflow workflow, Instance instance, string version, PyDict settings,
        IEnumerable<object> gameArgs, object memory, object java, Action<string> log,
        Action checkCancellation, Action checkingJava, Func<DownloadManager> downloader)
    {
        PyDict options = null, versionJson = null, raw = null;
        string javaPath = null;
        var preferred = PreferredRuntime(instance, settings, java);
        // Resolve pending choices before running workspace mutations or a saved script.
        var runtime = preferred == null ? JavaRuntimePlan.Require() : null;
        foreach (var stage in workflow.Stages)
        {
            checkCancellation();
            workflow.CheckActive();
            runtime?.CheckActive();
            switch (stage)
            {
                case LaunchWorkflow.Stage.Workspace:
                    options = Workspace(workflow, instance, version, settings, gameArgs, memory);
                    break;
                case LaunchWorkflow.Stage.BeforeScript:
                    LaunchFlow.RunHook(Py.S(settings.Get("pre_launch")), (string)options["game_dir"],
                        log, Py.Truthy(options.Get("pre_launch_wait", true)));
                    break;
                case LaunchWorkflow.Stage.Runtime:
                    checkingJava();
                    raw = instance.VersionJson(version) as PyDict ?? new PyDict();
                    try { versionJson = Manifest.ResolveInherits(raw, id => instance.VersionJson(id) as PyDict); }
                    catch (Exception) { versionJson = raw; }
                    javaPath = ResolveRuntime(workflow, runtime, preferred, versionJson, log,
                        checkCancellation, downloader);
                    break;
                case LaunchWorkflow.Stage.AfterScript:
                    // Post-exit dispatch belongs after process cleanup, never on a failed start.
                    break;
            }
        }
        checkCancellation();
        workflow.CheckActive();
        runtime?.CheckActive();
        return (options, javaPath, versionJson, raw, runtime);
    }

    internal static object PreferredRuntime(Instance instance, PyDict settings, object java)
    {
        bool Explicit(object value) => Py.Truthy(value) && !Py.Eq(value, "自动选择") &&
            !Py.Eq(value, I18nCore.Tr("自动选择")) && !Py.Eq(value, "auto") && !Py.Eq(value, "default");
        if (Explicit(settings.Get("java"))) java = settings["java"];
        if (!Explicit(java)) java = instance.JavaPref();
        if (!Explicit(java)) java = Config.CONFIG.Get("default_java");
        return Explicit(java) ? java : null;
    }

    private static string ResolveRuntime(LaunchWorkflow workflow, JavaRuntimePlan? runtime, object preferred,
        PyDict versionJson, Action<string> log, Action checkCancellation, Func<DownloadManager> downloader)
    {
        string path = Java.ResolveLaunchJava(versionJson, preferred);
        if (path == null)
        {
            checkCancellation();
            workflow.CheckActive();
            long required = Java.RequiredJavaMajor(versionJson);
            if (runtime == null)
                throw new LaunchError(Py.Fmt(I18nCore.Tr("手动指定的 Java 不可用，当前游戏需要 Java {0} 或更高版本。"), required));
            if (!workflow.DownloadJava)
                throw new LaunchError(Py.Fmt(I18nCore.Tr("当前启动流程只使用本机 Java，请先安装 Java {0} 或更高版本。"), required));
            runtime.CheckProvision(required);
            var dm = downloader();
            log(Py.Fmt(I18nCore.Tr("未找到 Java {0}，自动下载中…"), required));
            path = Java.ProvisionGame(runtime, versionJson, dm, dm.on_progress, false);
        }
        runtime?.CheckActive();
        string line = Py.SplitLines(Java.JavaVersionOutput(path) ?? "").Select(l => Py.Strip(l)).FirstOrDefault(l => l.Length > 0);
        log("Java -version: " + (line ?? "?"));
        log("使用 Java " + (Java.GetJavaMajor(path)?.ToString() ?? "?") + ": " + path);
        return path;
    }

    // Also used by the existing launch-command preparation API; it must not run
    // configured scripts, validate accounts, start a process or download a runtime.
    internal static PyDict Workspace(LaunchWorkflow workflow, Instance instance, string version,
        PyDict settings, IEnumerable<object> gameArgs, object memory, bool prepareFiles = true)
    {
        workflow.CheckActive();
        string gameDir = prepareFiles ? VersionSettings.ApplyIsolation(instance, version, settings)
            : VersionSettings.GameDir(instance, version, settings);
        bool manageMods = prepareFiles;
#if NETFRAMEWORK
        memory = Py.Or(settings.Get("memory_mb"), memory);
        object gc = Py.Or(settings.Get("gc"), Config.CONFIG.Get("gc_preset"), "auto");
#else
        manageMods &= !instance.IsExternal;
        // Keep the same precedence as preflight, including per-instance JVM tuning.
        PyDict effective = EffectiveJvm.Resolve(instance, version, memory, settings);
        memory = effective["memory_mb"];
        object gc = effective["gc_preset"];
#endif
        long globalMods = manageMods ? GlobalMods.Apply(PPath.Join(gameDir, "mods"), workflow.GlobalMods) : 0L;
        var args = new List<object>();
        foreach (object entry in gameArgs ?? Array.Empty<object>())
            if (entry != null && entry is not "") args.Add(Py.Str(entry));
        args.AddRange(ArgSplit.SplitArgs(settings.Get("game_args")));
        if (workflow.SavedServer && Py.Truthy(settings.Get("server")) && !args.Contains("--server"))
        {
            args.Add("--server");
            args.Add(Py.Str(settings["server"]));
            args.Add("--port");
            args.Add(Py.Str(Py.Or(settings.Get("port"), 25565L)));
        }
        object mode = Py.Or(settings.Get("window_mode"), Config.CONFIG.Get("window_mode"), "window");
        if (mode is string value && VersionSettings.FULLSCREEN_MODES.Contains(value) && !args.Contains("--fullscreen"))
            args.Add("--fullscreen");

        return PyDict.Of("settings", settings, "game_dir", gameDir, "memory_mb", memory, "extra_game_args", args,
            "jvm_args", Gc.Apply(gc, Py.Or(settings.Get("jvm_args"), "")),
            "priority", Py.Or(settings.Get("process_priority"), Config.CONFIG.Get("default_priority"), "normal"),
            "global_mods", globalMods, "pre_launch_wait", settings.Get("pre_launch_wait", true),
            "login_account", Py.Or(settings.Get("login_account"), ""), "nide8_id", Py.Or(settings.Get("nide8_id"), ""),
            "auth_server", Py.Or(settings.Get("auth_server"), ""), "window_mode", mode,
            "window_width", Positive(settings.Get("window_width")), "window_height", Positive(settings.Get("window_height")),
            "window_title", Py.Strip(Py.AsStr(Py.Or(settings.Get("window_title"), ""), "strip")));
    }

    private static object Positive(object value)
    {
        try
        {
            long number = Py.Int(value);
            return number > 0 ? number : null;
        }
        catch (Exception ex) when (ex is TypeError or ValueError) { return null; }
    }
}
