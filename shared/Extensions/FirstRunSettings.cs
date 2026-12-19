using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>The wizard must not report a best-effort or delayed config write as completion.</summary>
internal static class FirstRunSettings
{
    internal const string CommitArgument = "first_run_commit";

    internal static void Validate(PyDict changes)
    {
        if (changes.Get("first_run") is not false || changes.Keys.Any(key =>
            key is not ("first_run" or "download_source" or "default_memory_mb" or "default_isolation" or "ai_model" or "ai_api_key")))
            throw new ValueError("Invalid first-run settings.");
    }

    internal static void Commit(LauncherConfig config, PyDict changes)
    {
        lock (config._lock)
        {
            var next = config.data.Copy();
            next.Update(changes);
#if NETFRAMEWORK
            Utils.WriteJson(Config.CONFIG_FILE, next);
#else
            Utils.WriteJson(Config.CONFIG_FILE, next, allowDirectWrite: false);
#endif
            config.data = next;
            config.revision++;
        }
    }
}
