using System;
using System.Globalization;
using System.IO;

namespace TipCL.Core.Plugins;

// The rule specifies formatting only; no session or launch data goes to the package.
internal sealed class PlaytimeFormat
{
    internal const string Capability = "service.playtime";
    internal enum Units { Seconds, Words, Clock }
    internal static readonly PlaytimeFormat Clock = new("clock", Units.Clock, false);
    private static readonly PlaytimeFormat Off = new("off", Units.Seconds, false);
    internal static PlaytimeFormat Standard { get; } = Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "playtime-format.json"));
    internal static PlaytimeFormat Load(string path) => OfficialPlan.Load(path, "0231eff696e6ce9e4bc493ae572826f68bf845b002746d71dc04a2c1e4f0dac1",
        spec => ProviderManifest.PlaytimeFormatRules(spec, "publisher"), Off);
    internal static PlaytimeFormat Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Standard, Off);

    internal string Kind { get; }
    internal Units Mode { get; }
    internal bool ShowSecondsWithHours { get; }
    internal PlaytimeFormat(string kind, Units mode, bool showSecondsWithHours) =>
        (Kind, Mode, ShowSecondsWithHours) = (kind, mode, showSecondsWithHours);
}

internal static class DurationText
{
    internal static string Render(PlaytimeFormat plan, object seconds)
    {
        if (seconds is double fraction)
        {
            fraction = Math.Max(0d, fraction);
            if (plan.Mode == PlaytimeFormat.Units.Clock && fraction < long.MaxValue)
                return Clock((long)Math.Floor(fraction));
            if (plan.Mode != PlaytimeFormat.Units.Words)
                return Py.FloatRepr(fraction) + " 秒";
            double hours = Math.Floor(fraction / 3600d);
            double minutes = Math.Floor(PyMod(fraction, 3600d) / 60d);
            return Words(plan, hours > 0, minutes > 0, Py.FloatRepr(hours), Py.FloatRepr(minutes),
                Py.FloatRepr(PyMod(fraction, 60d)));
        }
        if (seconds is not (long or bool))
            throw new TypeError("'<' not supported between instances of '" + Py.TypeName(seconds) + "' and 'int'");

        long total = Math.Max(0L, Py.Int(seconds));
        if (plan.Mode == PlaytimeFormat.Units.Clock) return Clock(total);
        if (plan.Mode == PlaytimeFormat.Units.Seconds) return total.ToString(CultureInfo.InvariantCulture) + " 秒";
        long h = total / 3600, m = total % 3600 / 60;
        return Words(plan, h > 0, m > 0, h.ToString(CultureInfo.InvariantCulture), m.ToString(CultureInfo.InvariantCulture),
            (total % 60).ToString(CultureInfo.InvariantCulture));
    }

    private static string Clock(long total) => string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}",
        total / 3600, total % 3600 / 60, total % 60);

    private static string Words(PlaytimeFormat plan, bool hasHours, bool hasMinutes, string hours, string minutes, string seconds)
    {
        string mm = minutes + " 分钟", ss = seconds + " 秒";
        if (hasHours) return hours + " 小时 " + mm + (plan.ShowSecondsWithHours ? " " + ss : "");
        return hasMinutes ? mm + " " + ss : ss;
    }

    private static double PyMod(double a, double b)
    {
        double num = a % b;
        if (num != 0.0 && num < 0.0 != b < 0.0)
        {
            num += b;
        }
        return num;
    }
}

public static partial class ProviderManifest
{
    internal static PlaytimeFormat PlaytimeFormatRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "schema", "mode", "showSecondsWithHours");
        if (spec.Get("capability") is not PlaytimeFormat.Capability || spec.Get("schema") is not 1L ||
            spec.Get("showSecondsWithHours") is not bool showSeconds)
            throw Error("invalid playtime format contract");
        var mode = spec.Get("mode") switch
        {
            "words" => PlaytimeFormat.Units.Words,
            "clock" when !showSeconds => PlaytimeFormat.Units.Clock,
            _ => throw Error("invalid playtime format mode")
        };
        return new PlaytimeFormat(source, mode, showSeconds);
    }
}
