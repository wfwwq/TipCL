using System;

namespace TipCL.Core.Launcher.Ai;

/// <summary>Compatibility boundary for AI tools. All world access is in tipcl.timemachine.</summary>
public static class TimeMachineTools
{
    public static readonly string[] Names =
    {
        "list_world_sessions", "list_operations", "preview_rollback", "rollback_operations", "undo_rollback"
    };
    public const string NeedsGameClosed = "needs_game_closed";
    public const string LowConfidenceHint = "这是自动识别/未记录的变化，建议先预览";
    public static Func<bool> GameRunningProbe { get; set; } = DefaultGameRunning;
    public static bool DefaultGameRunning() => PlayerPack.Timeline?.GameRunning() ?? false;
    public static bool IsWriteTool(string name) => name is "rollback_operations" or "undo_rollback";
    public static bool NeverAlwaysAllow(string name) => IsWriteTool(name);

    public static object Run(string name, PyDict args, string? defaultInstance) => Invoke(name, args, defaultInstance);
    public static PyDict ListWorldSessions(PyDict args, string? instance) => Invoke("list_world_sessions", args, instance);
    public static PyDict ListOperations(PyDict args, string? instance) => Invoke("list_operations", args, instance);
    public static PyDict PreviewRollback(PyDict args, string? instance) => Invoke("preview_rollback", args, instance);
    public static PyDict Rollback(PyDict args, string? instance) => Invoke("rollback_operations", args, instance);
    public static PyDict UndoRollback(PyDict args, string? instance) => Invoke("undo_rollback", args, instance);
    public static PyDict PreviewUndo(PyDict args, string? instance) => Invoke("preview_undo", args, instance);

    private static PyDict Invoke(string name, PyDict args, string? instance)
    {
        ITimeMachineFeature? timeline = PlayerPack.Timeline;
        if (timeline == null)
            return PyDict.Of("ok", false, "error", "extension_disabled", "message", "tipcl.timemachine");
        if (IsWriteTool(name) && GameRunningProbe())
            return PyDict.Of("ok", false, "error", NeedsGameClosed, "message", "游戏正在运行，请先退出游戏");
        return timeline.RunTool(name, args, instance);
    }
}
