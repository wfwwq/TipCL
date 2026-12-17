using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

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
