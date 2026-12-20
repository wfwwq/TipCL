// P1「取消」的 Api 侧语义:任务被取消后必须落成「已取消」,不能翻成「已完成 100%」。
//
// 审计现场是 StartDetached:以前 work 一返回就无条件 TaskStore.Finish(row, true) —— 取消只是把
// CTS 置位,工作体(或它下面被吞掉「用户取消」的下载层)照常收尾,任务卡最后显示完成。
// 现在两条路都按「已取消」收尾:
//   1) work 返回时令牌已经按下 → 不算成功;
//   2) 异常是 OperationCanceledException / TaskCancelled / DownloadError("用户取消") → 不算失败。
using System;
using System.Threading;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.App;

public class ApiCancelTaskTests
{
    private readonly InProcessApi _api = InProcessApi.Instance;

    [Fact]
    public Task WorkThatReturnsAfterCancel_IsMarkedCancelled_NotCompleted() => TestApp.RunAsync(async () =>
    {
        TaskStore.ClearFinished();
        TaskRow row = await _api.StartTaskAsync("会被取消的任务", async (progress, ct) =>
        {
            progress.Report("进行中", 10, 100);
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(10, CancellationToken.None);
            }
            // 故意「自己收尾返回」:模拟底层把取消吞成正常结束(以前的假取消现场)
        });

        Assert.True(_api.CancelTask(row.Id));
        for (int i = 0; i < 100 && !row.Finished; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(row.Finished, "取消后任务没结束");
        Assert.False(row.Success, "取消被记成了成功");
        Assert.Equal(I18nCore.Tr("已取消"), row.Status);
        TaskStore.ClearFinished();
    });

    [Fact]
    public Task CancelLaunchTask_KillsRegisteredGameProcess() => TestApp.RunAsync(async () =>
    {
        TaskStore.ClearFinished();
        var proc = new FakeTrackedGame();
        TaskRow row = await _api.StartTaskAsync("启动游戏", async (_, _) =>
        {
            // 模拟 LaunchCore 等游戏退出:只有进程真的被杀掉,工作体才会收尾。
            while (!proc.Killed) await Task.Delay(10, CancellationToken.None);
        });
        LaunchedGames.Register(row.Id, proc, "inst", "ver");
        try
        {
            Assert.True(_api.CancelTask(row.Id));
            for (int i = 0; i < 100 && !row.Finished; i++)
            {
                await Task.Delay(20);
            }

            Assert.True(proc.Killed, "取消启动任务后没有杀掉这一局拉起的游戏进程");
            Assert.True(row.Finished, "取消后任务没结束");
            Assert.False(row.Success);
            Assert.Equal(I18nCore.Tr("已取消"), row.Status);
        }
        finally
        {
            LaunchedGames.Unregister(row.Id, proc);
            TaskStore.ClearFinished();
        }
    });

    [Fact]
    public Task DownloadErrorUserCancel_IsMarkedCancelled_NotFailed() => TestApp.RunAsync(async () =>
    {
        TaskStore.ClearFinished();
        // 下载层抛的是 DownloadError("用户取消") 而不是 OperationCanceledException
        TaskRow row = await _api.StartTaskAsync("下载任务", (_, _) => Task.FromException(new DownloadError("用户取消")));
        for (int i = 0; i < 100 && !row.Finished; i++)
        {
            await Task.Delay(20);
        }

        Assert.True(row.Finished);
        Assert.False(row.Success);
        Assert.Equal(I18nCore.Tr("已取消"), row.Status);
        TaskStore.ClearFinished();
    });
}

internal sealed class FakeTrackedGame : ITrackedGameProcess
{
    public long Pid => 0x5A5A;
    public bool Killed { get; private set; }
    public bool HasExited => Killed;
    public void Kill() => Killed = true;
}
