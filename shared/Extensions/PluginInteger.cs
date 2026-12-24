using System;
using System.Globalization;

namespace TipCL.Core.Plugins;

/// <summary>Integer settings accept integral decimal/exponent text, never a rounded floating-point approximation.</summary>
internal static class PluginInteger
{
    public static bool TryParse(object value, out long result)
    {
        if (value is long n) { result = n; return true; }
        if (value is double || value is float)
        {
            double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (d >= long.MinValue && d < 9223372036854775808d && d == Math.Truncate(d))
            { result = (long)d; return true; }
            result = 0;
            return false;
        }
        return long.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
            CultureInfo.InvariantCulture, out result);
    }

    // Sliders use double coordinates; outside this interval not every adjacent integer is representable.
    public static bool NeedsTextSlider(object min, object max, object current)
    {
        const long safe = 9007199254740991L;
        return Compare(-safe, min) > 0 || Compare(safe, max) < 0
            || Compare(-safe, current) > 0 || Compare(safe, current) < 0;
    }

    /// <summary>Compare to an optional declared bound without converting adjacent integral limits to doubles.</summary>
    public static int? Compare(long value, object bound)
    {
        if (TryParse(bound, out long n)) return value.CompareTo(n);
        string text = Convert.ToString(bound, CultureInfo.InvariantCulture);
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal exact) && exact != 0)
            return ((decimal)value).CompareTo(exact);
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d))
            return ((double)value).CompareTo(d);
        return null;
    }
}
