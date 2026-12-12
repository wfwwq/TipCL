using System;
using System.Collections.Generic;

namespace TipCL.Core.Launcher;

// A launch handle keeps the baseline of this run separate from previous sessions.
// No snapshot, journal, or mod implementation is linked into the launcher.
internal interface ITimelineCapture
{
    ITimelineLaunch? BeginLaunch(Instance instance, string gameDir, PyDict version,
        List<string> command, Action<string, long, long> progress, Action<string> log, Func<bool> cancelled);
}

internal sealed record TimelineReport(string WorldName, string Id, int OperationCount, int ChangeCount);

internal interface ITimelineLaunch
{
    int Worlds { get; }
    IReadOnlyList<KeyValuePair<string, string>> Failures { get; }
    IReadOnlyList<string> Warnings { get; }
    IReadOnlyList<TimelineReport> Recovered { get; }
    void Discard();
    void Abandon();
    IDisposable ReserveEnd();
    IReadOnlyList<TimelineReport> End(Action<string> log, IDisposable? hold, bool crashed);
}
