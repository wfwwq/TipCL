// i18n:ignore-file
// ai.chats.open 的界面聚焦请求：Core/UI 后端只负责发一条「请聚焦这个对话」，
// 真正切页与装载对话由 MainWindow / AiPage 在 UI 线程上做。
//
// 单独一层是为了让无头测试能只订阅请求、不用起整个窗口；也避免 PluginUiBackend 依赖具体页面类。
using System;
using Avalonia.Threading;

namespace TipCL.App.Common.Plugins;

/// <summary>插件请求「在 AI 页打开某个对话」。</summary>
public static class PluginChatFocus
{
    /// <summary>在 UI 线程上触发：(chatId, view)。</summary>
    public static event Action<string, string>? Requested;

    /// <summary>测试用：清掉上一轮窗口留下的订阅（页面/窗口对象常驻，生产不清）。</summary>
    internal static void ResetForTests() => Requested = null;

    /// <summary>从任意线程请求聚焦；没有界面（无头测试）时仍会触发订阅方。</summary>
    public static void Request(string chatId, string view)
    {
        if (string.IsNullOrEmpty(chatId))
        {
            return;
        }
        Action<string, string>? handler = Requested;
        if (handler == null)
        {
            return;
        }
        if (Dispatcher.UIThread.CheckAccess())
        {
            handler(chatId, view ?? "");
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                handler(chatId, view ?? "");
            }
            catch (Exception)
            {
            }
        });
    }
}
