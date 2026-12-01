// 网页承载的统一接口:Linux 是 WebKitGTK 辅助进程(WebKitEmbed),macOS 是 WKWebView(MacWebKitEmbed)。
// WebKitPage 只依赖这个接口,不关心底下用的是哪套原生控件。
using System;

namespace TipCL.App.WebView;

internal interface IWebViewEmbed
{
    /// <summary>原生控件已挂上,可以交互了(重新加载按钮点亮)。</summary>
    event Action? Ready;

    /// <summary>一次导航成功完成。</summary>
    event Action? LoadFinished;

    /// <summary>导航失败(展示错误条)。</summary>
    event Action<string>? LoadFailed;

    /// <summary>承载本身不可用(降级到外置浏览器)。</summary>
    event Action<string>? Fatal;

    string CurrentUrl { get; }

    void Navigate(string url);

    void Reload();

    void FocusWebView();
}
