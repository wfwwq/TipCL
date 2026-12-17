using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public sealed class GlobalModPlan
{
    public const string Capability = "service.mods.global";
    public string Kind { get; }
    public bool Available => Kind != "off";
    internal bool Inject { get; }
    private readonly bool _disabledFirst;
    private readonly string[] _exclude, _actions;

    internal GlobalModPlan(string kind, bool disabledFirst, bool inject, string[] exclude, string[] actions)
    {
        Kind = kind;
        _disabledFirst = disabledFirst;
        Inject = inject;
        _exclude = exclude;
        _actions = actions;
    }

    private static readonly GlobalModPlan Off = new("off", false, false, Array.Empty<string>(), Array.Empty<string>());
    public static GlobalModPlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "global-mods.json"),
        "a946a0c90a78deab3e5c584b73094d55e2c7ae3e30bc9ad066c24d8b9ba6f296",
        spec => ProviderManifest.GlobalModRules(spec, "publisher"), Off);

    public static GlobalModPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    internal static GlobalModPlan Require(string action = "")
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available)
            throw new InvalidOperationException(I18nCore.Tr("全局模组扩展不可用，请在扩展系统中恢复或重新选择。"));
        if (action.Length > 0 && !plan._actions.Contains(action))
            throw new InvalidOperationException(I18nCore.Tr("当前全局模组规则不允许此操作。"));
        return plan;
    }

    internal bool Includes(string name) => Inject &&
        !_exclude.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    internal List<object> Present(List<object> rows) => _disabledFirst
        ? rows.OrderBy(row => Py.Truthy(((PyDict)row)["enabled"])).ToList() : rows;
}

public static partial class ProviderManifest
{
    internal static GlobalModPlan GlobalModRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "order", "inject", "excludePrefixes", "actions");
        var prefixes = Items(spec.Get("excludePrefixes"), 32);
        var actions = Items(spec.Get("actions"), 3);
        if (spec.Get("order") is not ("native" or "disabled-first") || spec.Get("inject") is not ("enabled" or "none")
            || prefixes.Any(v => v is not string s || s.Length is < 1 or > 64 || s.Trim() != s ||
                s.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c)))
            || prefixes.Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count() != prefixes.Count
            || actions.Any(a => a is not ("enable" or "disable" or "open")) || actions.Distinct().Count() != actions.Count)
            throw Error("invalid global mod rules");
        return new GlobalModPlan(kind, spec.Get("order") is "disabled-first", spec.Get("inject") is "enabled",
            prefixes.Cast<string>().ToArray(), actions.Cast<string>().ToArray());
    }
}
