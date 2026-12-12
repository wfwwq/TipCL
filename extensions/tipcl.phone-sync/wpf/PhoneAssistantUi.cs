using System.Threading.Tasks;
using System.Windows;
using TipCL.Services;

namespace TipCL.Core.Launcher.Sync;

internal sealed partial class PhoneAssistant
{
    private static Task<bool> ConfirmOnUiAsync()
    {
        var app = Application.Current;
        // Backend tools run on a worker. Never synchronously block the dispatcher on its own dialog.
        if (app == null || app.Dispatcher.CheckAccess()) return Task.FromResult(false);
        return app.Dispatcher.Invoke(() => app.MainWindow == null ? Task.FromResult(false)
            : Dlg.Confirm("手机同步", Prompt, "允许这一次", "拒绝", danger: true));
    }
}
