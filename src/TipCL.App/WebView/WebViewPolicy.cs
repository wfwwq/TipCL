using System;

using TipCL.Core;
using TipCL.Core.Launcher;

namespace TipCL.App.WebView;

/// <summary>内嵌 / 外置浏览器的落点。</summary>
internal sealed record WebViewPlan(bool Embed, bool OpenExternal, string Notice);

/// <summary>
/// 纯决策逻辑(不碰 UI、不碰进程),单测直接覆盖:
///   * 缺 libwebkit2gtk-4.1-0 → 不内嵌,打开系统浏览器并在页面上说明;
///   * 组件齐全但图形环境不是 X11(如 Wayland 原生 / 无头测试)→ 不内嵌,
///     真机上同样退回浏览器;
///   * 齐全 + X11 → 内嵌。
/// allowExternal=false 只给无头测试用:测试环境不是真桌面,不该真去 xdg-open。
/// </summary>
internal static class WebViewPolicy
{
    public static string MissingLibNotice => I18nCore.Tr("系统缺 libwebkit2gtk-4.1-0，已在浏览器打开");

    public static WebViewPlan Decide(WebKitCheck check, bool x11, bool allowExternal = true)
    {
        if (!check.Available)
        {
            string notice = check.Why.Contains("libwebkit2gtk", StringComparison.Ordinal)
                ? MissingLibNotice + "（" + check.Why + "）"
                : "内嵌网页组件不可用（" + check.Why + "），已在浏览器打开";
            return new WebViewPlan(false, allowExternal, notice);
        }
        if (!x11)
        {
            return new WebViewPlan(false, allowExternal,
                I18nCore.Tr("当前图形环境不是 X11，无法把网页嵌进启动器主窗口")
                + (allowExternal ? I18nCore.Tr("，已在浏览器打开") : I18nCore.Tr("。")));
        }
        return new WebViewPlan(true, false, "");
    }
}
