using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

// Only the host reads raw preflight details and version settings. The selected plan
// supplies two bounded integers and a flag, never a callback or a sink for these records.
internal static class LaunchDisplay
{
    internal static object[] Resolution(LaunchPresentation plan, PyDict prep, object width, object height)
    {
        width = Py.Or(prep.Get("window_width"), width);
        height = Py.Or(prep.Get("window_height"), height);
        if (plan.MinWidth != 0 && prep.Get("window_mode") is string mode && VersionSettings.FULLSCREEN_MODES.Contains(mode))
        {
            width = Math.Max(Py.Int(Py.Or(width, 0L)), plan.MinWidth);
            height = Math.Max(Py.Int(Py.Or(height, 0L)), plan.MinHeight);
        }
        return new[] { width, height };
    }

    internal static IEnumerable<string> Notices(LaunchPresentation plan, IEnumerable<PyDict> items)
    {
        foreach (var item in items)
        {
            object level = item.Get("level");
            if (level is "error" or "warn" || plan.ShowReady && level is "ok" && item.Get("code") is "ready")
                yield return "[预检:" + Py.Str(level) + "] " + Py.Str(item.Get("title")) + ": " + Py.Str(item.Get("detail"));
        }
    }
}
