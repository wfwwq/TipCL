using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>Host-side boundary for the already expanded launch command.</summary>
internal static class LaunchPrivacy
{
    private const string SessionKey = "-Dtipcl.session";
    private static readonly Regex Session = new(@"\A-Dtipcl\.session=[A-Za-z0-9_-]{1,80}\z",
        RegexOptions.CultureInvariant);

    // A mutable hook can redirect Java, replace the classpath or change the environment.
    // Substituting a placeholder and re-inserting credentials afterwards would not be safe.
    internal static (List<string> cmd, PyDict env) Before(List<string> command, string main, string instance,
        string version, PyDict properties, Action<string> log)
    {
        if (properties.Get("user_type") is not "legacy" || properties.Get("token") is not "0")
        {
            if (PluginHooks.Any("launch.before"))
                log(I18nCore.Tr("本次启动包含登录凭据，已跳过可修改启动命令的扩展钩子。"));
            return (command, null);
        }
        return LaunchHooks.Before(command, main, instance, version,
            PyDict.Of("name", Py.S(properties.Get("name")), "type", "legacy"), log);
    }

    // The timeline ABI uses a mutable command list only for the companion's session
    // property. Pass a slot rather than exposing Java, user arguments or a login token.
    internal static T Timeline<T>(List<string> command, Func<List<string>, T> begin)
    {
        bool available = command.Count > 1 && !command.Any(arg => arg == SessionKey ||
            (arg != null && arg.StartsWith(SessionKey + "=", StringComparison.Ordinal)));
        var slot = available ? new List<string> { "", "" } : new List<string>();
        T result = begin(slot);
        if (available && slot.Count == 3 && slot[0] == "" && slot[2] == "" &&
            slot[1] != null && Session.IsMatch(slot[1]))
            command.Insert(1, slot[1]);
        return result;
    }

    // Manual crash reports and companion logs may outlive the active session.
    // Redact named fields before truncating, including quoted JSON and legacy --session.
    private static readonly Regex Field = new(
        @"((?:\b(?:access[_-]?token|session[_-]?token|refresh[_-]?token|client[_-]?secret|authorization)[""']?[ \t]*[:=][ \t]*|--(?:accessToken|session|uuid|xuid|clientId)\b[""']?(?:[ \t]*[,=:][ \t]*|[ \t]+))[""']?(?:Bearer[ \t]+)?)[^\s""',\]}]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string Filter(string text) =>
        string.IsNullOrEmpty(text) ? "" : Field.Replace(text, "$1***");
}
