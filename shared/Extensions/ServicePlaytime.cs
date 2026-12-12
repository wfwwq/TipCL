using System;
using System.Globalization;

namespace TipCL.Core.Plugins;

internal sealed class PlaytimeFormat
{
    internal static readonly PlaytimeFormat Standard = new(false);
    private readonly bool _clock;
    internal PlaytimeFormat(bool clock) => _clock = clock;

    internal string Format(object seconds)
    {
        if (_clock && (seconds is long || seconds is bool || seconds is double))
        {
            long total = seconds is double value
                ? (long)Math.Floor(Math.Max(0d, value))
                : Math.Max(0L, Py.Int(seconds));
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}",
                total / 3600, total % 3600 / 60, total % 60);
        }
        return DefaultFormat(seconds);
    }

    private static string DefaultFormat(object seconds)
    {
        if (seconds is double num)
        {
            if (num < 0.0)
            {
                num = 0.0;
            }
            double num2 = Math.Floor(num / 3600.0);
            double num3 = Math.Floor(PyMod(num, 3600.0) / 60.0);
            double d = PyMod(num, 60.0);
            if (num2 > 0.0)
            {
                return Py.FloatRepr(num2) + " 小时 " + Py.FloatRepr(num3) + " 分钟";
            }
            if (num3 > 0.0)
            {
                return Py.FloatRepr(num3) + " 分钟 " + Py.FloatRepr(d) + " 秒";
            }
            return Py.FloatRepr(d) + " 秒";
        }
        if (!(seconds is long) && !(seconds is bool))
        {
            throw new TypeError("'<' not supported between instances of '" + Py.TypeName(seconds) + "' and 'int'");
        }
        long num4 = ((seconds is bool flag) ? (flag ? 1 : 0) : ((long)seconds));
        if (num4 < 0)
        {
            num4 = 0L;
        }
        long num5 = num4 / 3600;
        long num6 = num4 % 3600 / 60;
        long num7 = num4 % 60;
        if (num5 > 0)
        {
            return num5 + " 小时 " + num6 + " 分钟";
        }
        if (num6 > 0)
        {
            return num6 + " 分钟 " + num7 + " 秒";
        }
        return num7 + " 秒";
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
