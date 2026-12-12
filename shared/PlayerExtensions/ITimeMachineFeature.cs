using System;
using System.Collections.Generic;

namespace TipCL.Core.Launcher;

// No reference to a codec, operation, journal or UI type in the host contract.
internal interface ITimeMachineFeature
{
    int BeginSession(Instance instance, string gameDir, PyDict version, List<string> command, Action<string, long, long> progress);
    void EndSession(Instance instance, string gameDir, Action<string> log,
        Action<string, string, int> report, Func<PyDict?>? settings);
    void Describe(WorldSummary summary);
    string SnapshotNow(string gameDir, string folder, Action<string, long, long>? progress);
    bool AiNaming { get; }
    PyDict RunTool(string name, PyDict args, string? instance);
    bool GameRunning();
}
