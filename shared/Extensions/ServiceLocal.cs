using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Order names supplied by the local directory adapters. Never invent or create an instance.</summary>
internal sealed class InstanceIndex
{
    internal static readonly InstanceIndex Standard = new(false);
    private readonly bool _sorted;
    internal InstanceIndex(bool sorted) => _sorted = sorted;

    internal List<object> Names(string root, IEnumerable<object> local, IEnumerable<string> external)
    {
        var result = new List<object> { root };
        foreach (object item in local)
        {
            string name = Py.Str(item);
            if (name.Length != 0 && name != root) result.Add(name);
        }
        foreach (string item in external)
            if (!result.Contains(item)) result.Add(item);
        if (_sorted)
            result.Sort(1, result.Count - 1, Comparer<object>.Create((a, b) =>
                StringComparer.OrdinalIgnoreCase.Compare(Py.Str(a), Py.Str(b))));
        return result;
    }
}

/// <summary>
/// Index visible saves and ordinary backups. File enumeration, path checks,
/// locking, archive handling and recovery never pass through this module.
/// </summary>
internal sealed class SaveIndex
{
    internal static readonly SaveIndex Standard = new(false);
    private readonly bool _latest;
    internal SaveIndex(bool latest) => _latest = latest;

    internal List<object> Worlds(List<object> worlds) => _latest
        ? worlds.OrderByDescending(o => Py.Int(((PyDict)o)["mtime"])).ToList()
        : worlds;
    internal List<object> Backups(List<PyDict> backups) =>
        backups.OrderByDescending(row => (long)row["mtime"]).Cast<object>().ToList();

    internal bool Matches(object filter, string save)
    {
        if (!Py.Truthy(filter)) return true;
#if NETFRAMEWORK
        return Py.Eq(save, filter);
#else
        return string.Equals(save, Py.Str(filter), StringComparison.OrdinalIgnoreCase);
#endif
    }
}

/// <summary>
/// Only presentation data crosses this boundary, never the account dictionary,
/// access or refresh credentials, storage, entitlement or login decisions.
/// </summary>
internal sealed class AccountStatus
{
    internal static readonly AccountStatus Standard = new();

    internal PyDict Row(object name, object kind, object uuid, object api,
        string avatar, string body, object skinFile, string skinModel, bool active)
    {
        return PyDict.Of("name", Py.Or(name, ""), "type", Py.Or(kind, "offline"),
            "uuid", Py.Or(uuid, ""), "api", Py.Or(api, ""), "avatar", avatar, "body", body,
            "skin_file", Py.Or(skinFile, ""), "skin_model", skinModel, "active", active);
    }
}

/// <summary>Display decisions only. Neither preflight checks nor the command builder are replaceable.</summary>
internal sealed class LaunchPresentation
{
    internal static readonly LaunchPresentation Standard = new();

    internal object[] Resolution(object width, object height, object mode)
    {
        if (mode is string value && VersionSettings.FULLSCREEN_MODES.Contains(value))
        {
            width = Math.Max(Py.Int(Py.Or(width, 0L)), 1280L);
            height = Math.Max(Py.Int(Py.Or(height, 0L)), 720L);
        }
        return new[] { width, height };
    }

    internal IEnumerable<string> Notices(IEnumerable<PyDict> items)
    {
        foreach (var item in items)
        {
            object level = item.Get("level");
            if (Py.Eq(level, "error") || Py.Eq(level, "warn"))
                yield return "[预检:" + Py.Str(level) + "] " + Py.Str(item.Get("title")) + ": " + Py.Str(item.Get("detail"));
        }
    }
}

/// <summary>
/// The same model name feeds the UI and request builder. No endpoint, API key,
/// prompt, session contents or permission policy crosses this boundary.
/// </summary>
internal sealed class AiPresentation
{
    internal static readonly AiPresentation Standard = new();

    internal PyDict Session(string id, string title, string preset, string view, long updated,
        bool running, bool active) =>
        PyDict.Of("chatId", id, "title", title, "preset", preset, "view", view,
            "updatedAt", updated * 1000, "running", running, "active", active);

    internal string Model(bool customEndpoint, string configured, string builtIn)
    {
#if NETFRAMEWORK
        // WPF historically permits an override only with a custom endpoint.
        return customEndpoint ? configured : builtIn;
#else
        // Avalonia also honours per-turn built-in fallback model selections.
        return customEndpoint || configured.Length > 0 ? configured : builtIn;
#endif
    }
}
