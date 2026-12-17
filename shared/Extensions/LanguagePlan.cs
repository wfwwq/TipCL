using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Providers select existing language tables, never supply translations for trusted UI.
/// Both original languages remain reachable regardless of a user-installed rule set.</summary>
public sealed class LanguagePlan
{
    public const string Capability = "service.language";
    public string Kind { get; }
    public bool Available => Kind != "off";
    public IReadOnlyList<string> Preview { get; }
    private readonly string[] _order;
    private readonly string _default;
    private readonly string _fallback;
    private readonly Dictionary<string, string> _aliases;

    internal LanguagePlan(string kind, string[] order, string initial, string fallback,
        Dictionary<string, string> aliases, string[] preview)
    {
        Kind = kind;
        _order = order;
        _default = initial;
        _fallback = fallback;
        _aliases = aliases;
        Preview = Array.AsReadOnly(preview);
    }

    internal static readonly LanguagePlan Off = new("off", Array.Empty<string>(), "", "", new(), Array.Empty<string>());
    internal static readonly LanguagePlan Default = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "language.json"),
        "70fc6087744165ea8236d9538a7de75bae0a1831300827486ed9ce746f0a10a4", spec => ProviderManifest.LanguageRules(spec, "publisher"), Off);

    public static LanguagePlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);

    internal IEnumerable<string> Order(IEnumerable<string> installed)
    {
        if (!Available) return Array.Empty<string>();
        var names = installed.ToArray();
        return _order.Where(names.Contains).Concat(names.Except(_order));
    }

    // Existing locale IDs always win; a package cannot silently reassign 'en' or a user locale.
    internal string Resolve(string requested, Func<string, bool> exists)
    {
        string code = requested.Trim().Replace('-', '_');
        if (exists(code)) return code;
        if (_aliases.TryGetValue(code, out var alias)) return alias;
        return _default;
    }

    internal string? Fallback(string code) => Available && code != "en" && code != "zh_CN" ? _fallback : null;

    internal string? Alias(string code) => _aliases.TryGetValue(code.Replace('-', '_'), out var alias) ? alias : null;
}

public static partial class ProviderManifest
{
    internal static LanguagePlan LanguageRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "order", "default", "fallback", "aliases", "preview");
        string Locale(object value) => value is "zh_CN" or "en" ? (string)value : throw Error("unsupported language");
        var order = Items(spec.Get("order"), 2).Select(Locale).ToArray();
        if (order.Distinct().Count() != 2) throw Error("keep both built-in languages");
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Object(spec.Get("aliases")))
        {
            string key = Text(pair.Key, 32);
            if (aliases.Count >= 32 || !Regex.IsMatch(key, @"\A[a-zA-Z]{2,3}(_[a-zA-Z0-9]{2,8})+\z") ||
                order.Contains(key, StringComparer.OrdinalIgnoreCase) || aliases.ContainsKey(key))
                throw Error("invalid locale alias");
            aliases.Add(key, Locale(pair.Value));
        }
        var preview = Items(spec.Get("preview"), 6).Select(k => Text(k, 32)).ToArray();
        if (preview.Length == 0 || preview.Distinct().Count() != preview.Length ||
            preview.Any(k => k is not ("设置" or "启动游戏" or "下载任务" or "实例库" or "下载" or "模组" or "扩展")))
            throw Error("invalid preview keys");
        return new LanguagePlan(source, order, Locale(spec.Get("default")), Locale(spec.Get("fallback")), aliases, preview);
    }
}
