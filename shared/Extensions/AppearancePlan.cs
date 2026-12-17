using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Data-only desktop appearance. There is no access to files, resources or settings
/// from an extension; the renderer keeps final text contrast and motion accessibility checks.</summary>
public sealed class AppearancePlan
{
    public const string Capability = "service.appearance";
    public string Kind { get; }
    public bool Available => Kind != "off";
    public bool AllowMotion { get; }
    public int FpsSampleMs { get; }
    private readonly string[] _sections;
    private readonly string _order;
    private readonly Dictionary<(string, bool), IReadOnlyList<string>> _backgrounds;

    internal AppearancePlan(string kind, string[] sections, string order, bool motion, int sampleMs,
        Dictionary<(string, bool), IReadOnlyList<string>> backgrounds)
    {
        Kind = kind;
        _sections = sections;
        _order = order;
        AllowMotion = motion;
        FpsSampleMs = sampleMs;
        _backgrounds = backgrounds;
    }

    private static readonly AppearancePlan Off = new("off", Array.Empty<string>(), "name", false, 1000, new());
    internal static readonly AppearancePlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "appearance.json"),
        "114994666cabd3bf348cb8e615a8a3e2eae4f2df340ec12ac0f2aaddf8b26d28", spec => ProviderManifest.AppearanceRules(spec, "publisher"), Off);

    public static AppearancePlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);

    public IReadOnlyList<string>? Background(string preset, bool dark) =>
        _backgrounds.TryGetValue((preset, dark), out var stops) ? stops : null;

    internal List<object> Order(List<object> rows) => _order == "name" ? rows :
        rows.OrderByDescending(row => Py.Truthy(((PyDict)row)["ui_dark"]) == (_order == "dark-first")).ToList();

    // Never enumerate arbitrary configuration keys from a package. This is also the
    // filter on previously stored themes when a user chooses a more limited provider.
    internal PyDict Project(PyDict source)
    {
        var result = new PyDict();
        foreach (var pair in source)
        {
            string section = pair.Key switch
            {
                "theme_color" or "ui_dark" or "ui_sidebar_opacity" or "ui_bg_preset" => "palette",
                "ui_background" or "ui_background_blur" or "ui_background_dim" or "ui_background_folder"
                    or "ui_background_shuffle" or "ui_background_interval" => "wallpaper",
                "window_mode" => "window",
                "custom_homepage" or "homepage_mode" => "homepage",
                _ => ""
            };
            if (_sections.Contains(section)) result[pair.Key] = pair.Value;
        }
        return result;
    }
}

public static partial class ProviderManifest
{
    internal static AppearancePlan AppearanceRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "sections", "order", "motion", "fpsSampleMs", "backgrounds");
        var sections = Items(spec.Get("sections"), 4).Select(value => Text(value, 10)).ToArray();
        string order = Text(spec.Get("order"), 11), motion = Text(spec.Get("motion"), 7);
        if (!sections.Contains("palette") || sections.Distinct().Count() != sections.Length ||
            sections.Any(key => key is not ("palette" or "wallpaper" or "window" or "homepage")) ||
            order is not ("name" or "light-first" or "dark-first") || motion is not ("reduced" or "user") ||
            !(spec.Get("fpsSampleMs") is long interval) || interval < 250 || interval > 2000)
            throw Error("invalid appearance rules");
        var presets = Object(spec.Get("backgrounds"));
        Fields(presets, "eye", "warm", "mist");
        var backgrounds = new Dictionary<(string, bool), IReadOnlyList<string>>();
        foreach (string key in new[] { "eye", "warm", "mist" })
        {
            var variants = Object(presets.Get(key));
            Fields(variants, "light", "dark");
            foreach (bool dark in new[] { false, true })
            {
                var colors = Items(variants.Get(dark ? "dark" : "light"), 4).Select(value => Text(value, 7)).ToArray();
                if (colors.Length != 4) throw Error("expected a background color and three gradient stops");
                foreach (string color in colors)
                {
                    if (color.Length != 7 || color[0] != '#') throw Error("expected #RRGGBB");
                    // Limit every stop, not just the canvas. Users must be able to read
                    // the native labels and switch back even after loading a new palette.
                    for (int i = 1; i < color.Length; i += 2)
                        if (!byte.TryParse(color.Substring(i, 2), NumberStyles.AllowHexSpecifier,
                                CultureInfo.InvariantCulture, out var channel) || (dark ? channel > 64 : channel < 192))
                            throw Error("invalid or low-contrast background");
                }
                backgrounds[(key, dark)] = Array.AsReadOnly(colors);
            }
        }
        return new AppearancePlan(source, sections, order, motion == "user", (int)interval, backgrounds);
    }
}
