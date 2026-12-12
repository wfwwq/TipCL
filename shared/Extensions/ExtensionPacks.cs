using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace TipCL.Core.Plugins;

/// <summary>
/// Only explicitly enabled, pinned packs participate in a session. Loading is lazy; updates
/// require new consent; a reversible host adapter may refresh resources from the same pinned bytes.
/// </summary>
public static class ExtensionPacks
{
    public const string TimeMachine = "tipcl.timemachine";
    public const string Layout = "tipcl.layout";
    public const string Wallpaper = "tipcl.wallpaper";
    public const string DevTools = "tipcl.devtools";
    public const string Mcp = "tipcl.mcp";
    public const string PhoneSync = "tipcl.phone-sync";

    public const string TimedWallpaper = "tipcl.timed-wallpaper";
    public const string InstanceIcons = "tipcl.instance-icons";
    public const string SimpleLayout = "tipcl.simple-layout";

    public static IDisposable RegisterRefresh(string id, Action callback, bool liveActivation = true, Action? validate = null)
        => Store.RegisterRefresh(id, callback, liveActivation, validate);
    public static bool CanApplyLive(string id) => Store.CanApplyLive(id);
    public static bool CanRefresh(string id) => Store.CanRefresh(id);
    public static void Refresh(string id) => Store.Refresh(id);

    private static readonly Lazy<ExtensionPackStore> Session = new Lazy<ExtensionPackStore>(
        () => new ExtensionPackStore(new PluginDirs(), ExtensionPack.Catalog()));
    private static readonly ConcurrentDictionary<string, Lazy<Assembly>> Loaded = new ConcurrentDictionary<string, Lazy<Assembly>>();
    public static ExtensionPackStore Store => Session.Value;
    private static readonly Lazy<ExtensionMarket> Official = new Lazy<ExtensionMarket>(() => ExtensionMarket.Open(Store));
    public static ExtensionMarket Market => Official.Value;

    public static bool IsEnabled(string id) => TestAssemblies.Value?.ContainsKey(id) ?? (Store.Active(id) != null);

    /// <summary>For ctx.launcher.call("extension_capabilities"). No file paths, credentials,
    /// disabled packages, diagnostic text, or lifecycle operations are exposed.</summary>
    public static List<object> Capabilities() => Store.Catalog.Where(pack => IsEnabled(pack.Id))
        .Select(pack => (object)PyDict.Of("id", pack.Id, "version", pack.Version, "hostApi", (long)pack.HostApi,
            "capabilities", pack.Capabilities.Cast<object>().ToList())).ToList();

    internal static Assembly Load(string id) => TestAssemblies.Value?[id] ??
        Loaded.GetOrAdd(id, key => new Lazy<Assembly>(() => Store.Active(key).Load())).Value;

    public static Type? ResolveType(string id, string typeName)
    {
        if (!IsEnabled(id) || !Store.Catalog.Single(pack => pack.Id == id).EntryPoints.Contains(typeName))
            return null;
        try
        {
            return Load(id).GetType(typeName, throwOnError: true);
        }
        catch (Exception ex)
        {
            Store.RecordFailure(id, ex.Message);
            return null;
        }
    }

    public static string? AssetPath(string id, string relative)
    {
        if (!IsEnabled(id)) return null;
        try { return Store.AssetPath(id, relative); }
        catch (Exception ex) { Store.RecordFailure(id, ex.Message); return null; }
    }

    // Test projects reference the packs directly, without creating a writable runtime bypass.
    private static readonly AsyncLocal<Dictionary<string, Assembly>> TestAssemblies = new AsyncLocal<Dictionary<string, Assembly>>();
    internal static IDisposable UseForTests(params Assembly[] assemblies)
    {
        var previous = TestAssemblies.Value;
        var catalog = ExtensionPack.Catalog();
        TestAssemblies.Value = assemblies.ToDictionary(
            assembly => catalog.Single(x => x.AssemblyName == assembly.GetName().Name).Id);
        return new Reset(() => TestAssemblies.Value = previous);
    }

    private sealed class Reset : IDisposable
    {
        private readonly Action _action;
        internal Reset(Action action) { _action = action; }
        public void Dispose() => _action();
    }
}
