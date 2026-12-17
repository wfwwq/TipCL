using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Reviewed, inert instructions. No credentials, executable names, command arguments,
/// script bodies or paths are part of this contract. The caller alone can request a launch.</summary>
internal sealed class LaunchWorkflow
{
    internal const string Capability = "service.launch.workflow";
    internal enum Stage { Workspace, BeforeScript, Runtime, AfterScript }
    internal string Kind { get; }
    internal bool Available => Kind != "off";
    internal IReadOnlyList<Stage> Stages { get; }
    internal bool GlobalMods { get; }
    internal bool SavedServer { get; }
    internal bool DownloadJava { get; }

    internal LaunchWorkflow(string kind, Stage[] stages, string[] defaults)
    {
        Kind = kind;
        Stages = Array.AsReadOnly(stages);
        GlobalMods = defaults.Contains("globalMods");
        SavedServer = defaults.Contains("savedServer");
        DownloadJava = defaults.Contains("downloadJava");
    }

    private static readonly LaunchWorkflow Off = new("off", Array.Empty<Stage>(), Array.Empty<string>());
    internal static LaunchWorkflow Default { get; } = Load(Path.Combine(AppContext.BaseDirectory,
        "official-runtime", "launch-workflow.json"));
    internal static LaunchWorkflow Load(string path) => OfficialPlan.Load(path,
        "605bfe2dd843d05dc8c1b3c951e07aca6d21335708784ccc9035733cf13f8352",
        spec => ProviderManifest.LaunchRules(spec, "publisher"), Off);

    // Do not silently start scripts, change the game directory or download Java if a user
    // selected a local-only recipe and its installation was subsequently revoked.
    internal static LaunchWorkflow Current(CompositionHost host) =>
        host.ResolveKeepingPending(Capability, Default, Off);

    // A shortcut can run before general extension startup. Read only the owner's
    // exact choice, never scan directories or start other extensions in response.
    internal static string? PendingPackage(CompositionHost host)
    {
        if (host.SafeMode || !host.Pending.Contains(Capability)) return null;
        if (!CompositionProfile.Parse(host.ExportJson()).Choices().TryGetValue(Capability, out var choice)) return null;
        string owner = CompositionProfile.Reference(choice, out _);
        const string prefix = "community.";
        return owner.StartsWith(prefix, StringComparison.Ordinal) ? owner.Substring(prefix.Length) : null;
    }

    internal static LaunchWorkflow Require()
    {
        var workflow = Current(CompositionHost.Current);
        if (!workflow.Available)
            throw new LaunchError(I18nCore.Tr("启动流程扩展不可用。请恢复官方扩展，或在扩展页重新选择启动流程。"));
        return workflow;
    }

    internal void CheckActive()
    {
        if (Require() != this)
            throw new LaunchError(I18nCore.Tr("启动流程已更改，请重新启动游戏。"));
    }

    internal bool RunAfterScript => Stages.Contains(Stage.AfterScript) && Current(CompositionHost.Current) == this;
}

public static partial class ProviderManifest
{
    internal static LaunchWorkflow LaunchRules(PyDict spec, string source)
    {
        Fields(spec, "capability", "requires", "stages", "defaults");
        if (spec.Get("capability") is not LaunchWorkflow.Capability) throw Error("invalid launch capability");
        var stages = Items(spec.Get("stages"), 4).Select(stage => stage switch
        {
            "workspace" => LaunchWorkflow.Stage.Workspace,
            "beforeScript" => LaunchWorkflow.Stage.BeforeScript,
            "runtime" => LaunchWorkflow.Stage.Runtime,
            "afterScript" => LaunchWorkflow.Stage.AfterScript,
            _ => throw Error("invalid launch stage")
        }).ToArray();
        int workspace = Array.IndexOf(stages, LaunchWorkflow.Stage.Workspace);
        int before = Array.IndexOf(stages, LaunchWorkflow.Stage.BeforeScript);
        int after = Array.IndexOf(stages, LaunchWorkflow.Stage.AfterScript);
        if (stages.Distinct().Count() != stages.Length || workspace < 0 ||
            !stages.Contains(LaunchWorkflow.Stage.Runtime) || (before < 0) != (after < 0) ||
            before >= 0 && (before < workspace || after != stages.Length - 1))
            throw Error("invalid launch stage order");

        var defaults = Items(spec.Get("defaults"), 3).Select(item => Text(item, 16)).ToArray();
        if (defaults.Distinct().Count() != defaults.Length ||
            defaults.Any(item => item is not ("globalMods" or "savedServer" or "downloadJava")))
            throw Error("invalid launch default");
        return new LaunchWorkflow(source, stages, defaults);
    }
}
