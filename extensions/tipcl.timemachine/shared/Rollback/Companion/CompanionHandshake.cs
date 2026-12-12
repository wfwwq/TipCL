using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback.Companion;

/// <summary>Correlate journals from an already installed mod. Never load or download
/// a JAR, alter the mod list, pass a path from disk, or override a user's JVM property.</summary>
internal static class CompanionHandshake
{
    private const string Property = "-Dtipcl.session";

    internal static bool Available(Instance instance, string version, string worldDir)
    {
        try
        {
            // Historical journals remain readable even after removing the mod.
            if (JournalReader.HasAnyJournal(JournalReader.JournalDir(worldDir))) return true;
            string? gameDir = Path.GetDirectoryName(Path.GetDirectoryName(worldDir));
            return !string.IsNullOrEmpty(gameDir) && Installed(gameDir!, instance.VersionJson(version) as PyDict);
        }
        catch (Exception) { return false; }
    }

    internal static bool Installed(string gameDir, PyDict? version)
    {
        try
        {
            if (CompanionInjector.LoaderKind(version) != "fabric"
                || CompanionInjector.McVersionOf(version) != "1.21.1"
                || !CompanionInjector.VersionAtLeast(CompanionInjector.FabricLoaderVersion(version), "0.15.0"))
                return false;

            string mods = Path.Combine(gameDir, "mods");
            return Directory.Exists(mods) && Directory.EnumerateFiles(mods, "tipcl-companion*.jar")
                .Select(Path.GetFileName).Any(name => name != null
                    && (name == "tipcl-companion.jar" || name.StartsWith("tipcl-companion-", StringComparison.Ordinal))
                    && name.EndsWith(".jar", StringComparison.Ordinal)
                    && !name.EndsWith("-sources.jar", StringComparison.Ordinal));
        }
        catch (Exception) { return false; }
    }

    internal static int Begin(Instance instance, string gameDir, PyDict version, List<string> command,
        Action<string, long, long>? progress = null)
    {
        if (!RollbackService.Enabled) return 0;
        bool pair = command.Count > 1 && !command.Any(x => x == Property
            || (x != null && x.StartsWith(Property + "=", StringComparison.Ordinal)))
            && Installed(gameDir, version);
        // One process has one JVM property. World IDs and journal directories
        // keep worlds distinct. Only EndSession's matching journal proves recording.
        string? session = pair ? RollbackService.NewSessionId() : null;
        int count = RollbackService.BeginSession(instance, gameDir, progress, session);
        if (count > 0 && session != null) command.Insert(1, Property + "=" + session);
        return count;
    }
}
