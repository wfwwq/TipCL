using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using TipCL.Core;
using TipCL.Core.Launcher;

namespace TipCL.App.Common;

/// <summary>
/// 自更新任务的"发起 + 结果回报"小门面(M4-H R22)。
///
/// 为什么需要它:下载/校验失败发生在**后台任务**里(`Api.start_self_update`),而任务失败只体现在任务页上 ——
/// 从对话框或设置页发起更新的那条路上,用户**什么都看不到**(真机验证时实测:失败前后三张截图逐字节相同)。
/// 所以发起之后要盯着这个任务的 `finished` 事件,失败就把原因说出来。
///
/// 成功不在这里报:任务成功会 emit `update_staged`,由外壳弹「更新已下载 / 立即重启 / 稍后重启」。
/// </summary>
internal static class SelfUpdate
{
    /// <summary>发起自更新任务;失败时用 <paramref name="toast"/> 把原因告诉用户(成功保持安静)。</summary>
    public static async Task StartAsync(IApi api, Action<string, string, ToastKind> toast)
    {
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reported = 0;
        async void Finished(ApiEvent ev)
        {
            if (ev.Event != "finished") return;
            string id = await started.Task.ConfigureAwait(false);
            if (id.Length == 0 || ev.TaskId != id || Interlocked.Exchange(ref reported, 1) != 0) return;
            api.BridgeEvent -= Finished;
            if (ev.Success) return;
            string why = (ev.Message ?? "").Trim();
            string body = why.Length > 0 ? why : "下载或校验没有通过,可以到「下载任务」页看详情";
            Dispatcher.UIThread.Post(() => toast(I18nCore.Tr("更新失败"), body, ToastKind.Error));
        }

        // A fast check can finish before the caller receives its task ID.
        api.BridgeEvent += Finished;
        string taskId = "";
        try
        {
            taskId = await api.TryCallAsync<string>("start_self_update") ?? "";
            if (taskId.Length == 0)
                toast(I18nCore.Tr("更新失败"), "没能启动更新任务", ToastKind.Warning);
        }
        catch (Exception ex)
        {
            toast(I18nCore.Tr("更新失败"), ex.Message, ToastKind.Error);
        }
        finally
        {
            if (taskId.Length == 0) api.BridgeEvent -= Finished;
            started.SetResult(taskId);
        }
    }
}
