using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

namespace TipCL.App.Pages.Version;

internal interface ITimeMachineUi
{
    Control Bar(Func<Task> refresh);
    Control Card(SaveGroup group, WorldSummary summary, Func<Task> refresh, Window? owner,
        Func<bool> isCurrent, Func<Func<Task>, string?, Task> runAction);
    Task ShowAsync(string instance, string version, string name, Window? owner);
    void SeedDemo(string game, string world, string mc, DateTimeOffset now);
}

internal static class TimelineUi
{
    internal static ITimeMachineUi? Open() => PlayerPack.Timeline == null ? null :
        PlayerPack.Open<ITimeMachineUi>(ExtensionPacks.TimeMachine, "TimeMachineUi");
}
