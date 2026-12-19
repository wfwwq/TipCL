using System;
using System.Linq;

namespace TipCL.App.Session;

// Desktop shortcut / scripting entry: open the save manager for an instance (optionally a version).
// Mirrors the dialog the GUI opens from the version row, so the native window is the same one.
internal static class OpenSavesCommand
{
    internal const string Flag = "--open-saves";

    internal static bool TryParse(string[] args, out string? instance, out string? version)
    {
        instance = null;
        version = null;
        int at = Array.IndexOf(args, Flag);
        if (at < 0 || at + 1 >= args.Length) return false;
        instance = args[at + 1];
        if (at + 2 < args.Length && !args[at + 2].StartsWith("--", StringComparison.Ordinal))
            version = args[at + 2];
        return instance.Length > 0;
    }
}
