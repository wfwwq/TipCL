using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Launcher.Sync;

namespace TipCL.App.Pages.Settings;

public sealed class PhoneSyncSettings : Border
{
    public PhoneSyncSettings()
    {
        TipCL.Core.Plugins.ServiceLifetime.Phone.Connected = () => PhoneLink.Current != null;
        Child = BuildPhoneSyncCard();
    }

    private static async void Run(Func<Task> work, string title)
    {
        using var activity = TipCL.Core.Plugins.ServiceLifetime.Phone.Enter();
        try { await work(); }
        catch (Exception ex) { ToastHost.Show(title, ex.Message, ToastKind.Warning); }
    }

    /// <summary>手机同步卡：IP+配对码 / USB（adb）连接，走 Core 的 PhoneLink。</summary>
    private Border BuildPhoneSyncCard()
    {
        var status = UiClass.Small("");
        var ip = UiClass.Input(I18nCore.Tr("手机上显示的地址，例如 192.168.1.5:27531"), "", 240);
        var token = UiClass.Input(I18nCore.Tr("配对码"), "", 120);
        token.PasswordChar = '●';
        void SetStatus(string text)
        {
            // PhoneLink 的进度回调来自后台线程,控件更新必须回 UI 线程
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) status.Text = text;
            else Avalonia.Threading.Dispatcher.UIThread.Post(() => status.Text = text);
        }
        var connect = UiClass.Btn(I18nCore.Tr("连接"), BtnKind.Soft, (_, _) => Run(async () =>
        {
            SetStatus(I18nCore.Tr("连接中..."));
            // 控件取值留在 UI 线程;Task.Run 里只碰纯字符串
            string addrText = ip.Text!.Trim();
            string tokenText = token.Text!.Trim();
            var info = await Task.Run(() => PhoneLink.Connect(addrText, tokenText));
            SetStatus(string.Format(I18nCore.Tr("已连接:{0}"), info.Device));
            ToastHost.Show(I18nCore.Tr("已连接手机"), info.Device ?? "", ToastKind.Success);
        }, I18nCore.Tr("连接失败")));
        var usb = UiClass.Btn(I18nCore.Tr("USB 自动连接"), BtnKind.Chip, (_, _) => Run(async () =>
        {
            SetStatus(I18nCore.Tr("USB 连接中..."));
            string tokenText = token.Text!.Trim();
            var info = await Task.Run(() => PhoneLink.ConnectUsb(tokenText, log => SetStatus(log)));
            SetStatus(string.Format(I18nCore.Tr("已连接:{0}"), info.Device));
            ToastHost.Show(I18nCore.Tr("已连接手机"), info.Device ?? "", ToastKind.Success);
        }, I18nCore.Tr("USB 连接失败")));
        var disconnect = UiClass.Btn(I18nCore.Tr("断开"), BtnKind.Ghost, (_, _) => Run(async () =>
        {
            await Task.Run(PhoneLink.Disconnect);
            token.Text = "";
            SetStatus(I18nCore.Tr("已断开"));
        }, I18nCore.Tr("断开失败")));
        // 同步面板入口(照 Windows 版 SettingsPage.PhoneSync 的「打开同步面板」)
        var panelBtn = UiClass.Btn(I18nCore.Tr("同步面板"), BtnKind.Normal, (_, _) => OpenPhoneSyncPanel());
        if (PhoneLink.Current != null)
            SetStatus(string.Format(I18nCore.Tr("已连接：{0}"), PhoneLink.LastDevice));
        else
            SetStatus(I18nCore.Tr("未连接。手机端装 TipCL 同步 App，同一局域网内输入地址与配对码"));
        return UiClass.Card(UiClass.V(4, UiClass.Small(I18nCore.Tr("实验功能：仅支持兼容 TipCL 同步协议的手机端。请在可信的局域网或 USB 上传输世界存档。")).Wrap(),
            UiClass.V(4,
                UiClass.Field(I18nCore.Tr("手机地址"), UiClass.H(8, ip, token, connect.VCenter()), I18nCore.Tr("格式 地址:端口")),
                UiClass.Field("USB", UiClass.H(8, usb, disconnect.VCenter()), I18nCore.Tr("手机插 USB 且开了 USB 调试（adb）时可用")),
                UiClass.Field(I18nCore.Tr("同步"), UiClass.H(8, panelBtn.VCenter(), status.VCenter()), I18nCore.Tr("对比电脑与手机的世界存档,逐个传或一键同步")))));
    }

    /// <summary>
    /// 打开手机同步面板。没连接手机时只提示、不开面板 —— 面板里的「对比/传输」全都要先有连接,
    /// 空面板只会让人以为能用(照 Windows 版 open.IsEnabled = PhoneLink.Current != null 的同一意图)。
    /// </summary>
    internal static void OpenPhoneSyncPanel()
    {
        if (PhoneLink.Current == null)
        {
            ToastHost.Show(I18nCore.Tr("还没连接手机"), I18nCore.Tr("先点上面的「连接」或「USB 自动连接」"), ToastKind.Warning);
            return;
        }
        Dlg.OpenPanel(I18nCore.Tr("手机同步"), new PhoneSyncPanel(), 880);
    }
}
