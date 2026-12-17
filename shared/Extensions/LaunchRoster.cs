using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

/// <summary>Host-only selection. The plan returns a source, never a name or account index.
/// Authentication, refresh and all account writes stay with AccountManager.</summary>
internal sealed class LaunchRoster
{
    internal List<string> Names { get; }
    private readonly string? _active;

    internal LaunchRoster(IEnumerable<(string Name, bool Active)> rows)
    {
        var ordered = rows.Where(row => !IsSentinel(row.Name)).OrderByDescending(row => row.Active).ToList();
        Names = ordered.Select(row => row.Name).Distinct(StringComparer.Ordinal).ToList();
        _active = ordered.FirstOrDefault(row => row.Active).Name;
    }

    internal static bool IsSentinel(string? name)
    {
        string value = name?.Trim() ?? "";
        return value.Length == 0 || value == "离线模式" || value == I18nCore.Tr("离线模式");
    }

    private string? Decide(LaunchAccountPlan plan, string? bound, string? requested, string? remembered)
    {
        bool hasBound = !IsSentinel(bound), hasName = !IsSentinel(requested);
        var source = plan.Decide(hasBound && hasName && bound != requested, hasBound, hasName,
            remembered != null && Names.Contains(remembered), _active != null, Names.Count == 1, Names.Count > 0);
        return source switch
        {
            LaunchAccountPlan.Source.Bound => bound,
            LaunchAccountPlan.Source.Requested => requested,
            LaunchAccountPlan.Source.Remembered => remembered,
            LaunchAccountPlan.Source.Active => _active,
            LaunchAccountPlan.Source.Sole or LaunchAccountPlan.Source.First => Names[0],
            LaunchAccountPlan.Source.Conflict => throw new LaunchError(I18nCore.Tr("所选账号与版本绑定不一致，请核对后重新启动。")),
            _ => null
        };
    }

    // The picker may be rendered even if a provider is missing. Do not silently
    // preselect the first row: the user must still be able to make an explicit choice.
    internal string? Initial(string? remembered) =>
        Decide(LaunchAccountPlan.Current(CompositionHost.Current), null, null, remembered);

    internal string? BeforeLaunch(string? preferred, bool remembered = false)
    {
        var plan = LaunchAccountPlan.Require();
        if (Names.Count == 0) return null; // let the host offer its normal creation dialog
        string? name = preferred?.Trim();
        var explicitName = !remembered && name != null && Names.Contains(name) ? name : null;
        return Decide(plan, null, explicitName, remembered ? name : null) ?? throw NeedsChoice();
    }

    private static LaunchError NeedsChoice() => new(I18nCore.Tr("请先在启动页明确选择要使用的账号。"));

    internal static PyDict Select(LaunchAccountPlan plan, IEnumerable<PyDict> entries, object active,
        object binding, object account, object username)
    {
        var rows = entries.Where(row => !IsSentinel(Py.S(row.Get("name")))).ToList();
        string? bound = Py.S(binding);
        string? name = Py.S(account);
        bool offlineName = IsSentinel(name) && Py.Truthy(username) && IsSentinel(bound);
        if (IsSentinel(name)) name = Py.Strip(Py.S(username));
        var roster = new LaunchRoster(rows.Select(row => (Py.S(row.Get("name")), Py.Eq(row.Get("name"), active))));
        string? selected = roster.Decide(plan, bound, name, null);
        plan.CheckActive();
        if (selected == null)
        {
            if (rows.Count == 0) throw new LaunchError(I18nCore.Tr("启动游戏前请先创建一个离线用户（「账号」页 → 添加离线账号）"));
            throw NeedsChoice();
        }
        var result = rows.FirstOrDefault(row => Py.Eq(row.Get("name"), selected));
        if (offlineName && result?.Get("type") is not "offline")
            throw new LaunchError(Py.Fmt(I18nCore.Tr("离线用户「{0}」还没创建，请先到「账号」页添加"), selected));
        return result ?? throw new LaunchError(Py.Fmt(I18nCore.Tr("账号不存在: {0}"), selected));
    }

    internal static PyDict Require(LaunchAccountPlan plan, AccountManager manager,
        object binding, object account, object username)
    {
        var chosen = Select(plan, manager.accounts.OfType<PyDict>(), manager.active, binding, account, username);
        var valid = manager.EnsureValid(chosen);
        plan.CheckActive();
        return valid;
    }
}
