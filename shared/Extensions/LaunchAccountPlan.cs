using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Only source availability and agreement flags enter this decision.
/// Neither account identity nor the result of authentication is exposed.</summary>
internal sealed class LaunchAccountPlan
{
    internal const string Capability = "service.launch.account";
    internal enum Source { CheckAgreement, Bound, Requested, Remembered, Active, Sole, First, Conflict, None }
    private readonly Source[] _steps;
    internal string Kind { get; }
    internal bool Available => _steps.Length != 0;
    internal bool UsesRemembered => _steps.Contains(Source.Remembered);

    internal LaunchAccountPlan(string kind, Source[] steps) => (Kind, _steps) = (kind, steps);

    internal Source Decide(bool conflict, bool bound, bool requested, bool remembered, bool active, bool sole, bool any)
    {
        foreach (var step in _steps)
        {
            switch (step)
            {
                case Source.CheckAgreement when conflict: return Source.Conflict;
                case Source.Bound when bound:
                case Source.Requested when requested:
                case Source.Remembered when remembered:
                case Source.Active when active:
                case Source.Sole when sole:
                case Source.First when any: return step;
            }
        }
        return Source.None;
    }

    private static readonly LaunchAccountPlan Off = new("off", Array.Empty<Source>());
    internal static LaunchAccountPlan Default { get; } = OfficialPlan.Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "launch-account.json"), "0e7183283d698c4715a605be4463bec8efb598664bd28d79a2a6e6fa55a38128",
        spec => ProviderManifest.LaunchAccountRules(spec, "publisher"), Off);

    internal static LaunchAccountPlan Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Default, Off);
    internal static LaunchAccountPlan Require()
    {
        var plan = Current(CompositionHost.Current);
        if (!plan.Available) throw new LaunchError(I18nCore.Tr("启动账号扩展不可用，请恢复扩展或重新选择账号规则。"));
        return plan;
    }

    internal void CheckActive()
    {
        if (Require() != this) throw new LaunchError(I18nCore.Tr("启动账号规则已更改，请重新选择。"));
    }
}

public static partial class ProviderManifest
{
    internal static LaunchAccountPlan LaunchAccountRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "schema", "steps");
        if (spec.Get("capability") is not LaunchAccountPlan.Capability || spec.Get("schema") is not 1L)
            throw Error("invalid launch account contract");
        var steps = Items(spec.Get("steps"), 6).Select(value => value switch
        {
            "checkAgreement" => LaunchAccountPlan.Source.CheckAgreement,
            "bound" => LaunchAccountPlan.Source.Bound,
            "requested" => LaunchAccountPlan.Source.Requested,
            "remembered" => LaunchAccountPlan.Source.Remembered,
            "active" => LaunchAccountPlan.Source.Active,
            "sole" => LaunchAccountPlan.Source.Sole,
            "first" => LaunchAccountPlan.Source.First,
            _ => throw Error("unknown account source")
        }).ToArray();
        // A fallback can never override an explicit choice or silently switch
        // away from an existing active identity to an unrelated account.
        if (!steps.Contains(LaunchAccountPlan.Source.Bound) || !steps.Contains(LaunchAccountPlan.Source.Requested) ||
            !steps.SequenceEqual(steps.Distinct().OrderBy(step => step)) ||
            (steps.Contains(LaunchAccountPlan.Source.First) && (!steps.Contains(LaunchAccountPlan.Source.Active) ||
                steps.Contains(LaunchAccountPlan.Source.Sole))))
            throw Error("unsafe or duplicate account source");
        return new LaunchAccountPlan(source, steps);
    }
}
