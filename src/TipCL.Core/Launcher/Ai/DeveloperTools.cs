#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher.Ai;

/// <summary>Mod development is local to the launcher. Never exported as an MCP capability.</summary>
internal interface IDeveloperTools
{
    IEnumerable<object> Schemas();
    string Prompt { get; }
    string? Label(string name, PyDict? args);
    PyDict? ChangePreview(string name, PyDict? args, string instance);
    List<string>? AffectedPaths(string name, PyDict? args, string instance);
    void SnapshotNewDirs(string chat, string turn, string name, PyDict? args, string instance);
    bool ForceAsk(ToolCall call, string instance);
    string NonDevReason { get; }
    Task<object?> RunAsync(ToolRunner runner, ToolCall call, PyDict args, CancellationToken ct);
    Task SelfCheckAsync(Action<string, bool> check);
}

internal static class DeveloperTools
{
    private static readonly Lazy<IDeveloperTools?> Module = new(() =>
        AdvancedExtensions.Create<IDeveloperTools>(ExtensionPacks.DevTools, "TipCL.Core.Launcher.Ai.DeveloperModule"));

    internal static IDeveloperTools? Current =>
        ExtensionPacks.IsEnabled(ExtensionPacks.DevTools) ? Module.Value : null;
}
