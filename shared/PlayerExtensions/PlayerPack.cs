using System;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>All entry types live in the host-verified pack, never in the launcher.
/// Resolve on use: an unavailable or incompatible pack leaves the ordinary UI intact.</summary>
internal static class PlayerPack
{
    internal static T? Open<T>(string id, string entry) where T : class
    {
        try
        {
            Type? type = ExtensionPacks.ResolveType(id, "TipCL.Extensions." + entry);
            return type != null && typeof(T).IsAssignableFrom(type)
                ? Activator.CreateInstance(type) as T : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Cannot activate {0}: {1}", id, ex.Message);
            return null;
        }
    }

    internal static bool LayoutAvailable =>
        ExtensionPacks.ResolveType(ExtensionPacks.Layout, "TipCL.Extensions.LayoutPack") != null;

    internal static ITimeMachineFeature? Timeline =>
        Open<ITimeMachineFeature>(ExtensionPacks.TimeMachine, "TimeMachineFeature");
}
