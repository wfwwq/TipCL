// M4-H P6:扩展页面宿主(kind "page")。
// 对齐 Windows Pages/Plugins/PluginHostPage.cs 的骨架:`plugin:<plugin>:<id>` 页面对象被外壳缓存,
// 扩展被禁用/卸载后标成不可用(MarkGone)而不是留一个死页面。
//
// 网页承载:扩展宿主在 127.0.0.1 起 HTTP 服务并把地址放进 contributes.url,这里用
// WebKit.WebKitPage 把系统 WebKitGTK 窗口真嵌进主窗口(见 App/WebView/)。.NET 扩展的
// 原生 WPF 界面仍然不做(参考契约基于 net48 + WPF,Linux 进程加载不了)。
// 系统缺 libwebkit2gtk-4.1-0 / python3-gi 时 WebKitPage 自动降级到外置浏览器并如实说明。
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using TipCL.App.Common;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;

namespace TipCL.App.Pages.Plugins;

/// <summary>扩展注册的页面。</summary>
public sealed class PluginHostPage : PageBase
{
    private UiContribution _c;
    private readonly Border _frame = new() { BorderThickness = new Thickness(1), ClipToBounds = true };
    private bool _gone;

    public PluginHostPage(UiContribution c) : base(c.PageId, c.Label)
    {
        _c = c;
        _frame.Theme = U.Theme("Card");
        Content = _frame;
        Build();
    }

    public UiContribution Contribution => _c;

    /// <summary>扩展已经被禁用/卸载,本页只剩「不可用」提示。</summary>
    public bool IsGone => _gone;

    /// <summary>扩展重载/界面列表刷新后:地址与标题没变就不重建。</summary>
    public void Update(UiContribution c)
    {
        bool wasGone = _gone;
        _gone = false;
        UiContribution old = _c;
        _c = c;
        if (wasGone || old.Url != c.Url || old.Label != c.Label) Build();
    }

    /// <summary>扩展被禁用 / 卸载:显示提示,不假装页面还在。</summary>
    public void MarkGone()
    {
        if (_gone) return;
        _gone = true;
        var manage = U.Btn(I18nCore.Tr("管理扩展"), BtnKind.Soft, delegate
        {
            (TopLevel.GetTopLevel(this) as TipCL.App.Shell.MainWindow)?.Navigate("plugins");
        });
        var empty = U.Empty("◇", I18nCore.Tr("这个扩展页面已经不可用"), I18nCore.Tr("扩展可能被禁用、卸载,或者它的文件已经被删掉。"));
        empty.Children.Add(U.H(0, manage));
        _frame.Child = empty;
    }

    private void Build()
    {
        if (HasUrl())
        {
            // 扩展网页直接铺满本页:标题栏 / 错误条 / 网页区都由 WebKitPage 负责。
            // 关闭按钮回到「扩展」页,扩展页对象仍由 MainWindow 缓存。
            _frame.Child = new TipCL.App.WebView.WebKitPage(
                _c.Label.Length > 0 ? _c.Label : _c.Id,
                _c.Url,
                CloseWebView);
            return;
        }

        var body = U.V(12);
        body.Margin = new Thickness(22, 18, 22, 18);
        body.Children.Add(U.H(8,
            U.Txt(_c.Label.Length > 0 ? _c.Label : _c.Id, 16, bold: true),
            U.Tag(PluginUi.PluginName(_c.Plugin))));
        body.Children.Add(U.Small(string.Format(I18nCore.Tr("扩展页面 · {0} / {1}"), _c.Plugin, _c.Id)));
        body.Children.Add(U.Card(U.V(8,
            U.Section(I18nCore.Tr("这个页面由扩展提供")),
            U.Muted(Explain()).Wrap())));
        _frame.Child = new ScrollViewer
        {
            Content = body,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private void CloseWebView()
    {
        (TopLevel.GetTopLevel(this) as TipCL.App.Shell.MainWindow)?.Navigate("plugins");
    }

    private bool HasUrl()
        => _c.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
           || _c.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static string Explain()
    {
        // 只有「扩展没给 URL」才走到这里:有 URL 的情况由 WebKitPage 直接铺满整页。
        return I18nCore.Tr("扩展没有给出可打开的网页地址，这个页面在应用内没有内容可显示。");
    }

}
