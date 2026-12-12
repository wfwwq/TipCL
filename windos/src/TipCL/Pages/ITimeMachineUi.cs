using System;
using System.Threading.Tasks;
using System.Windows;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

namespace TipCL.Pages;

internal interface ITimeMachineUi
{
    UIElement Bar(Func<Task> refresh);
    UIElement Card(SaveGroup group, WorldSummary summary, Func<Task> refresh);
    Task ShowAsync(string instance, string version, string name);
    Func<string> ShowDemo(bool running);
}

internal static class TimelineUi
{
    internal static ITimeMachineUi? Open() => PlayerPack.Timeline == null ? null :
        PlayerPack.Open<ITimeMachineUi>(ExtensionPacks.TimeMachine, "TimeMachineUi");
}
