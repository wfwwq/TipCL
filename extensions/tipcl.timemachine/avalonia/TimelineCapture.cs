using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Companion;

namespace TipCL.Extensions;

internal sealed partial class TimeMachineFeature : ITimelineCapture
{
    public ITimelineLaunch? BeginLaunch(Instance instance, string gameDir, PyDict version,
        List<string> command, Action<string, long, long> progress, Action<string> log, Func<bool> cancelled)
    {
        if (!RollbackService.Enabled) return null;
        const string key = "-Dtipcl.session";
        bool pair = command.Count > 1 &&
            !command.Any(x => x == key || (x != null && x.StartsWith(key + "=", StringComparison.Ordinal))) &&
            CompanionHandshake.Installed(gameDir, version);

        // The already installed mod reads tipcl.session. No downloads, no code
        // paths from launch records and no fabric.addMods/loader.addMods.
        string? token = pair ? RollbackService.NewSessionId() : null;
        TimeMachineLaunch launch = RollbackService.BeginLaunchCore(
            instance, gameDir, progress, log, cancelled, true, null, token);
        if (launch.Worlds > 0 && token != null) command.Insert(1, key + "=" + token);
        return new Capture(launch);
    }

    private sealed class Capture(TimeMachineLaunch launch) : ITimelineLaunch
    {
        public int Worlds => launch.Worlds;
        public IReadOnlyList<KeyValuePair<string, string>> Failures => launch.Failures;
        public IReadOnlyList<string> Warnings => launch.Warnings;
        public IReadOnlyList<TimelineReport> Recovered => launch.Recovered.Select(Report).ToArray();
        public void Discard() => RollbackService.DiscardLaunch(launch);
        public void Abandon() => RollbackService.AbandonLaunch(launch);
        public IDisposable ReserveEnd() => RollbackService.ReserveEnd(launch);

        public IReadOnlyList<TimelineReport> End(Action<string> log, IDisposable? hold, bool crashed) =>
            RollbackService.EndLaunch(launch, log, SourcePreference.Auto, hold, crashed)
                .Select(Report).ToArray();

        private static TimelineReport Report(SessionRecord s) =>
            new(s.WorldName, s.Id, s.Operations.Count, s.ChangeCount);
    }
}
