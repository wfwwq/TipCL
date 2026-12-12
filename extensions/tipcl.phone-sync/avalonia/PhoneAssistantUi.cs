using System.Threading.Tasks;
using Avalonia.Threading;
using TipCL.App.Common;

namespace TipCL.Core.Launcher.Sync;

internal sealed partial class PhoneAssistant
{
    private static async Task<bool> ConfirmOnUiAsync() =>
        await Dispatcher.UIThread.InvokeAsync(async () =>
            Dlg.Owner != null && await Dlg.Confirm("手机同步", Prompt, "允许这一次", "拒绝", danger: true));
}
