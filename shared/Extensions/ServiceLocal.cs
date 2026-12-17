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
