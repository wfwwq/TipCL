// i18n:ignore-file（回给插件的 ui 错误文案）
// 插件宿主 API 的界面后端（Core 的 IPluginUiBackend 在 App 侧的实现）：
// ui.toast / ui.confirm / ui.prompt / ui.openExternal / ui.openPage 落到真的 Avalonia 界面。
//
// 两个硬约束：
//   1. 插件请求跑在线程池线程上，对话框必须在 UI 线程上开 —— 这里统一走 Dispatcher；
//   2. 没有窗口（无头 / 启动早期 / 测试）时不能假装弹过：确认框回 false、输入框回 null，
//      与 Windows 版「没人可问 = 否」同一口径。
//
// ui.overlayUpdate 没有对应物（Linux 侧没有浮层宿主），在 Core 的 PluginHostApi 里就回 unsupported，
// 根本到不了这里。
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using TipCL.Core;
using TipCL.Core.Plugins;
using PluginFacade = TipCL.App.Common.Plugins.PluginRuntime;

namespace TipCL.App.Common.Plugins;

/// <summary>ui.* 的进程内实现。</summary>
public sealed class PluginUiBackend : IPluginUiBackend
{
    /// <summary>等用户点按钮的最长时间（对齐 Windows 版 UiRequest 的 10 分钟）。超时按取消处理。</summary>
    public static TimeSpan WaitTimeout = TimeSpan.FromMinutes(10);

    public void Toast(string plugin, string text, string kind)
    {
        ToastKind k = kind switch
        {
            "success" => ToastKind.Success,
            "warning" => ToastKind.Warning,
            "error" => ToastKind.Error,
            _ => ToastKind.Info,
        };
        ToastHost.Show(text, "", k);
    }

    public bool Confirm(string plugin, PyDict payload)
    {
        if (!CanShowDialog())
        {
            return false;
        }
        string title = TitleOf(plugin, payload);
        string text = Py.S(payload.Get("text"));
        string ok = Py.S(payload.Get("ok"));
        string cancel = Py.S(payload.Get("cancel"));
        bool? result = RunDialog(() => Dlg.Confirm(title, text,
            string.IsNullOrEmpty(ok) ? null : ok,
            string.IsNullOrEmpty(cancel) ? null : cancel));
        return result ?? false;
    }

    public string? Prompt(string plugin, PyDict payload)
    {
        if (!CanShowDialog())
        {
            return null;
        }
        string title = TitleOf(plugin, payload);
        string label = Py.S(payload.Get("text"));
        string initial = Py.S(payload.Get("default"));
        string placeholder = Py.S(payload.Get("placeholder"));
        return RunDialog(() => Dlg.Prompt(title, label, initial, string.IsNullOrEmpty(placeholder) ? null : placeholder));
    }

    public void OpenExternal(string plugin, string url)
    {
        ShellOpen.Url(url);
    }

    /// <summary>ai.chats.open：请 MainWindow 切到 AI 页并装载这个对话（UI 线程上执行）。</summary>
    public void OpenChat(string plugin, string chatId, string view)
    {
        PluginChatFocus.Request(chatId, view);
    }

    /// <summary>
    /// 打开本插件的页面贡献：走 <see cref="PluginFacade.Dispatch"/>（现有页面分发口），
    /// 它回 openInBrowser 就直接开浏览器；找不到这个页面 → invalid_args（不假装打开了别的页）。
    /// </summary>
    public void OpenPage(string plugin, string page)
    {
        bool found = false;
        foreach (PyDict contribution in PluginFacade.UiContributions())
        {
            if (Py.S(contribution.Get("plugin")) != plugin
                || Py.S(contribution.Get("kind")) != "page"
                || Py.S(contribution.Get("id")) != page)
            {
                continue;
            }
            found = true;
            // manifest 的静态页只有 id、没有 URL（URL 要等宿主把本地服务端口起来才知道），
            // 同名页往往还有一条运行时 ui.register 带 viewUrl 的贡献 —— 跳过打不开的那条，
            // 否则「先命中 manifest 的那条」会让插件页永远打不开。
            PyDict? dispatched = PluginFacade.Dispatch(contribution);
            string url = dispatched == null ? "" : Py.S(dispatched.Get("openInBrowser"));
            if (url.Length == 0) continue;
            ShellOpen.Url(url);
            return;
        }
        if (!found)
        {
            throw new PluginRpcException("invalid_args", "这个插件没有页面：" + page);
        }
        throw new PluginRpcException("unsupported", "Linux 版没有能承载插件页面的原生视图（页面分发没有给出可打开的目标）");
    }

    private static string TitleOf(string plugin, PyDict payload)
    {
        string title = Py.S(payload.Get("title"));
        return title.Length > 0 ? title : plugin;
    }

    /// <summary>有没有可用的宿主窗口；没有就别把对话框请求丢进一个不会有人处理的队列。</summary>
    private static bool CanShowDialog()
    {
        if (Dlg.Owner != null)
        {
            return true;
        }
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            return desktop.MainWindow != null;
        }
        return false;
    }

    /// <summary>
    /// 在 UI 线程上开对话框并等结果。调用方（插件请求线程）阻塞在这里。
    /// 如果调用方自己就在 UI 线程上，同步等会把 UI 线程锁死（对话框永远关不掉）——
    /// 这种调用形态是错误的，直接报错，不静默返回「取消」。
    /// </summary>
    private static T? RunDialog<T>(Func<Task<T?>> open)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            throw new PluginRpcException("unsupported", "ui.* 不能从 UI 线程同步调用（会把对话框锁死）");
        }
        TaskCompletionSource<T?> tcs = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                tcs.TrySetResult(await open());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        if (!tcs.Task.Wait(WaitTimeout))
        {
            return default;
        }
        return tcs.Task.Result;
    }
}
