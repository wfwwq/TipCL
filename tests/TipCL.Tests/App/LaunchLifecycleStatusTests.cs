// F2：游戏真正起来后，启动页状态必须从「游戏启动中」推进到「游戏进程已启动」。
// LaunchCore 广播的 game_started / game_exited 不带任务 id（只带实例/版本/pid），
// 页面却把它们和 progress 一样按 TaskId 过滤，事件全被丢掉，文案一直停在启动中。
using System.Reflection;
using Avalonia.Controls;
using TipCL.App.Common;
using TipCL.App.Pages.Launch;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LaunchLifecycleStatusTests
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;

    private static LaunchPage PageWithLaunch(string? taskId)
    {
        var page = new LaunchPage();
        typeof(LaunchPage).GetField("_eventWired", Flags)!.SetValue(page, true);
        typeof(LaunchPage).GetField("_taskId", Flags)!.SetValue(page, taskId);
        return page;
    }

    private static void Raised(LaunchPage page, ApiEvent ev) =>
        typeof(LaunchPage).GetMethod("OnApiEvent", Flags)!.Invoke(page, new object[] { ev });

    private static TextBlock Status(LaunchPage page) =>
        (TextBlock)typeof(LaunchPage).GetField("_status", Flags)!.GetValue(page)!;

    [Fact]
    public void GameStartedWithoutTaskId_AdvancesTheLaunchingStatus()
    {
        TestApp.Run(() =>
        {
            LaunchPage page = PageWithLaunch("task-f2");
            Raised(page, new ApiEvent
            {
                Event = "progress",
                TaskId = "task-f2",
                Message = I18nCore.Tr("游戏启动中"),
                Current = 3,
                Total = 4,
            });
            Assert.Equal(I18nCore.Tr("游戏启动中"), Status(page).Text);

            // 启动链真正广播的样子：没有 TaskId
            Raised(page, new ApiEvent { Event = "game_started", Message = "实例", Text = "1.20.1", Current = 4242 });

            Assert.Equal(I18nCore.Tr("游戏进程已启动，正在加载世界…"), Status(page).Text);
        });
    }

    [Fact]
    public void GameExitedWithoutTaskId_ReportsExit()
    {
        TestApp.Run(() =>
        {
            LaunchPage page = PageWithLaunch("task-f2");

            Raised(page, new ApiEvent { Event = "game_exited", Message = "实例", Text = "1.20.1" });

            Assert.Equal(I18nCore.Tr("游戏已退出"), Status(page).Text);
        });
    }

    [Fact]
    public void GameLifecycle_WithoutAnActiveLaunch_DoesNotChangeTheStatus()
    {
        TestApp.Run(() =>
        {
            LaunchPage page = PageWithLaunch(null);

            Raised(page, new ApiEvent { Event = "game_started", Message = "实例", Text = "1.20.1" });

            Assert.Equal(I18nCore.Tr("就绪"), Status(page).Text);
        });
    }
}
