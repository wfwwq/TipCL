using System;
using System.IO;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Data-only display policy. Preflight, its blocking decisions and all log data stay in the host.</summary>
internal sealed class LaunchPresentation
{
    internal const string Capability = "service.launch";
    internal string Kind { get; }
    internal long MinWidth { get; }
    internal long MinHeight { get; }
    internal bool ShowReady { get; }

    internal LaunchPresentation(string kind, long width, long height, bool showReady) =>
        (Kind, MinWidth, MinHeight, ShowReady) = (kind, width, height, showReady);

    // With no usable plan, preserve the requested dimensions and mandatory diagnostics.
    private static readonly LaunchPresentation Neutral = new("off", 0, 0, false);
    internal static LaunchPresentation Standard { get; } = Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "launch-display.json"));
    internal static LaunchPresentation Load(string path) => OfficialPlan.Load(path, "a9bffa70fc11dfa16b92691830f95ee8be0100be358a9a6d1bf6d9b395b2f35c",
        spec => ProviderManifest.LaunchDisplayRules(spec, "publisher"), Neutral);
    internal static LaunchPresentation Current(CompositionHost host) => host.ResolveKeepingPending(Capability, Standard, Neutral);

    internal void CheckActive()
    {
        if (Current(CompositionHost.Current) != this)
            throw new LaunchError(I18nCore.Tr("启动显示规则已更改，请重新启动游戏。"));
    }
}

public static partial class ProviderManifest
{
    internal static LaunchPresentation LaunchDisplayRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "schema", "fullscreenFloor", "showReady");
        var floor = Items(spec.Get("fullscreenFloor"), 2);
        if (spec.Get("capability") is not LaunchPresentation.Capability || spec.Get("schema") is not 1L ||
            floor.Count != 2 || floor[0] is not long width || width is < 320 or > 1920 ||
            floor[1] is not long height || height is < 240 or > 1080 || spec.Get("showReady") is not bool ready)
            throw Error("invalid launch display policy");
        return new LaunchPresentation(source, width, height, ready);
    }
}
