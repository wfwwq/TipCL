using System.Threading.Tasks;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.Core.Layout;

namespace TipCL.Extensions;

internal sealed partial class LayoutFeature
{
    private static void WireDialogs()
    {
        PageLayoutIO.SaveFileDialog = (filter, suggestedName) => WaitDialog(Dlg.SaveFile(LayoutFx.ExportDialogTitle(), suggestedName));
        PageLayoutIO.PickFileDialog = filter => WaitDialog(Dlg.PickFile(LayoutFx.ImportDialogTitle(), "*.json"));
        PageLayoutIO.Toast = LayoutFx.ShowToast;
    }

    // 文件框是异步的，但导入导出接口是同步的。在 UI 线程上直接 GetResult 会把消息循环堵死，
    // 文件框永远等不到自己的回调。已经在 UI 线程时改用嵌套消息循环，等框关掉再继续。
    private static string? WaitDialog(Task<string?> task)
    {
        if (task.IsCompleted || !Dispatcher.UIThread.CheckAccess())
        {
            return task.GetAwaiter().GetResult();
        }
        DispatcherFrame frame = new DispatcherFrame();
        // 不走 SynchronizationContext：测试线程或还没装上同步上下文时，FromCurrentSynchronizationContext 会直接抛，导入导出还没弹框就失败。
        task.ContinueWith(delegate
        {
            Dispatcher.UIThread.Post(delegate
            {
                frame.Continue = false;
            });
        });
        Dispatcher.UIThread.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }
}
