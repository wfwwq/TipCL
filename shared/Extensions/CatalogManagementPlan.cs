using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

public sealed class CatalogManagementPlan
{
    public const string Capability = "service.catalog.manage";
    public string Kind { get; }
    public bool Available => Kind != "off";
    private readonly bool _reverse, _disabledFirst;
    private readonly string[] _actions;

    internal CatalogManagementPlan(string kind, bool reverse, bool disabledFirst, string[] actions)
    {
        Kind = kind;
        _reverse = reverse;
        _disabledFirst = disabledFirst;
        _actions = actions;
    }

    private static readonly CatalogManagementPlan Off = new("off", false, false, Array.Empty<string>());
    public static CatalogManagementPlan Default { get; } = OfficialPlan.Load(
        Path.Combine(AppContext.BaseDirectory, "official-runtime", "catalog-manage.json"),
        "3188548b514de9411e41a6491a6be20a093b8fbae7801f9483c471af2f02ffd9",
        spec => ProviderManifest.ManagementRules(spec, "publisher"), Off);

    public static CatalogManagementPlan Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    // A rule can veto a host operation. It cannot initiate one, change its target or skip consent.
    internal static CatalogManagementPlan Require(string action = "")
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available)
            throw new InvalidOperationException(I18nCore.Tr("已装内容管理扩展不可用，请在扩展系统中恢复或重新选择。"));
        if (action.Length > 0 && !plan._actions.Contains(action))
            throw new InvalidOperationException(I18nCore.Tr("当前已装内容管理规则不允许此操作。"));
        return plan;
    }

    // Only the displayed projection changes. Launch, backup and dependency discovery see all files.
    internal List<T> Present<T>(List<T> rows)
    {
        if (!_reverse) return rows;
        var projected = new List<T>(rows);
        projected.Reverse();
        return projected;
    }

    internal List<object> PresentMods(List<object> rows) => _disabledFirst
        ? Present(rows).OrderBy(r => Py.Truthy(((PyDict)r)["enabled"])).ToList()
        : Present(rows);
}

public static partial class ProviderManifest
{
    internal static CatalogManagementPlan ManagementRules(PyDict spec, string kind)
    {
        Fields(spec, "capability", "requires", "order", "disabledFirst", "actions");
        var actions = Items(spec.Get("actions"), 6);
        if (spec.Get("order") is not ("native" or "reverse") || spec.Get("disabledFirst") is not bool disabled ||
            actions.Any(a => a is not ("enable" or "disable" or "delete-mod" or "delete-content" or "remove-pack" or "open-mods")) ||
            actions.Distinct().Count() != actions.Count)
            throw Error("invalid installed content rules");
        return new CatalogManagementPlan(kind, spec.Get("order") is "reverse", disabled, actions.Cast<string>().ToArray());
    }
}
