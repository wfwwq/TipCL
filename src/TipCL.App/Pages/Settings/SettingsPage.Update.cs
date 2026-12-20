// 设置页「检查更新」(M4-H R22)。
//
// 照 Windows `SettingsPage.CheckUpdateAsync`(参考版 `SettingsPage.cs:552` 的按钮 + `:1812` 的进度提示):
// 手动查一次清单 → 已是最新就报一句、有新版就问要不要现在下载。
// **下载完成之后的事不在这里**:任务会把包下好并发 `update_staged` 事件,由外壳(`MainWindow`)问
// "立即重启还是稍后"并真的替换文件(见 `Updater.ApplyStaged` 的注释:Linux 是当场替换)。
using System;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;

namespace TipCL.App.Pages.Settings;

public sealed partial class SettingsPage
{
    private async Task CheckUpdateAsync()
    {
        // 这里会真发一次 HTTP(最多 12 秒):CallAsync 内部跑在 Task.Run 上,所以 await 它不会卡界面。
        // (移植侧没有参考版的 Dlg.Busy,所以用 Toast 报结果。)
        // 先给一条「正在检查」的反馈:清单源坏 / 网络慢时这次调用要等好几秒,
        // 一声不吭会让用户以为按钮没生效(坏校验值的更新源尤其分不清是失败还是无更新)。
        Toast(I18nCore.Tr("正在检查更新…"));
        PyDict? info = await Api.TryCallAsync<PyDict>("check_update");
        if (info == null)
        {
            Toast(I18nCore.Tr("检查更新失败"), "拿不到更新清单,检查网络后再试", ToastKind.Warning);
            return;
        }
        if (UpdateCheckToast(info) is { } toast)
            Toast(toast.Title, toast.Body, toast.Kind);
        string latest = Py.S(info["latest"]);
        if (!Py.Truthy(info["has_update"]))
            return;
        string dialogBody = ("TipCL " + latest + " 已发布。\n" + Py.S(info["notes"])).Trim();
        if (await Dlg.Confirm(I18nCore.Tr("发现新版本"), dialogBody + "\n\n现在下载更新?下载完会提示你重启。", I18nCore.Tr("下载更新"), I18nCore.Tr("以后再说")))
            await SelfUpdate.StartAsync(Api, Toast);   // 发起 + 盯失败(下载/校验失败要在界面上说出来)
    }

    /// <summary>
    /// 检查更新结果 → 界面反馈。校验值非法 / 清单拉取失败（ok=false）必须给失败提示；
    /// 确实是最新才报「已是最新版本」；有新版走确认对话框，由调用方处理。
    /// </summary>
    internal static (string Title, string Body, ToastKind Kind)? UpdateCheckToast(PyDict info)
    {
        if (Py.Truthy(info.Get("has_update")))
            return null;
        if (!Py.Truthy(info.Get("ok")))
            return (I18nCore.Tr("检查更新失败"), Py.S(info.Get("message")), ToastKind.Warning);
        string current = Py.S(info.Get("current"));
        string latest = Py.S(info.Get("latest"));
        return (I18nCore.Tr("已是最新版本"),
            current + (latest.Length > 0 && latest != current ? " (清单:" + latest + ")" : ""),
            ToastKind.Success);
    }
}
