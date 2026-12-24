using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.App.Ui;
using U = TipCL.App.Ui.Ui;

namespace TipCL.App.WebView;

/// <summary>
/// 插件网页页:标题栏(标题 / 地址 / 重新加载 / 关闭)+ 可见错误条 + 网页区域。
///
/// 网页区域优先用 <see cref="WebKitEmbed"/> 真嵌进主窗口;系统缺 WebKitGTK /
/// python3-gi,或不是 X11(如原生 Wayland)时,退回系统浏览器并在页面上说明。
/// 降级决策在 <see cref="WebViewPolicy"/>,便于单测。
/// </summary>
public sealed class WebKitPage : PageBase
{
    private string _url;
    private readonly Action? _onClose;
    private readonly WebKitCheck? _availability;
    private readonly Action<string>? _externalOpen;
    private readonly Func<bool>? _x11Probe;

    private readonly Border _contentHost;
    private readonly Border _errorBar;
    private readonly TextBlock _errorText;
    private readonly TextBlock _urlText;
    private readonly Button _reloadBtn;
    private TaskCompletionSource<bool>? _pendingLoad =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IWebViewEmbed? _embed;
    private bool _started;
    private bool _allowAutoOpen;
    private string _fallbackNotice = "";
    private bool _loaded;

    public WebKitPage(string title, string url, Action? onClose = null)
        : this(title, url, onClose, null, null, null)
    {
    }

    /// <summary>测试注入口:假探测结果 / 收集外置打开 / 强制 X11 判定。</summary>
    internal WebKitPage(string title, string url, Action? onClose,
        WebKitCheck? availability, Action<string>? externalOpen, Func<bool>? x11Probe)
        : base("webview", title)
    {
        _url = url ?? "";
        _onClose = onClose;
        _availability = availability;
        _externalOpen = externalOpen;
        _x11Probe = x11Probe;

        _urlText = new TextBlock
        {
            Text = _url,
            FontSize = Tok.FsCaption,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 10, 0),
        };
        _urlText.Dyn(TextBlock.ForegroundProperty, "B.InkMuted");

        _reloadBtn = U.IconBtn("↻", I18nCore.Tr("重新加载"), (_, _) =>
        {
            if (_embed != null)
            {
                BeginLoad();
                _embed.Reload();
            }
            else
                OpenExternal();
        }, 14);
        _reloadBtn.IsEnabled = false;

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            Height = 44,
            Margin = new Thickness(14, 0, 10, 0),
        };
        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleBlock.Dyn(TextBlock.ForegroundProperty, "B.Ink");
        header.Children.Add(titleBlock);
        Grid.SetColumn(_urlText, 1);
        header.Children.Add(_urlText);
        Grid.SetColumn(_reloadBtn, 2);
        header.Children.Add(_reloadBtn);
        var closeBtn = U.IconBtn("✕", I18nCore.Tr("关闭"), (_, _) =>
        {
            CloseRequested?.Invoke();
            _onClose?.Invoke();
        }, 14);
        Grid.SetColumn(closeBtn, 3);
        header.Children.Add(closeBtn);

        var headerBorder = new Border
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = header,
        };
        headerBorder.Dyn(Border.BackgroundProperty, "B.Paper");
        headerBorder.Dyn(Border.BorderBrushProperty, "B.Line");

        _errorText = new TextBlock
        {
            Text = "",
            FontSize = Tok.FsCaption,
            TextWrapping = TextWrapping.Wrap,
        };
        _errorText.Dyn(TextBlock.ForegroundProperty, "B.Danger");
        _errorBar = new Border
        {
            IsVisible = false,
            Padding = new Thickness(14, 9, 14, 9),
            Background = new SolidColorBrush(Color.Parse("#FDECEC")),
            Child = _errorText,
        };

        _contentHost = new Border
        {
            Background = Brushes.White,
            ClipToBounds = true,
        };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            Background = Brushes.Transparent,
        };
        Grid.SetRow(headerBorder, 0);
        root.Children.Add(headerBorder);
        Grid.SetRow(_errorBar, 1);
        root.Children.Add(_errorBar);
        Grid.SetRow(_contentHost, 2);
        root.Children.Add(_contentHost);
        Body = root;

        AttachedToVisualTree += (_, _) => TryStartEmbedFromTree();
    }

    /// <summary>用户点标题栏关闭按钮。</summary>
    public event Action? CloseRequested;

    /// <summary>当前网页地址。</summary>
    public string Url => _url;

    /// <summary>是否真的把 WebKit 窗口嵌进来了(降级时为 false)。</summary>
    public bool Embedded => _embed != null;

    /// <summary>是否走了外置浏览器降级。</summary>
    public bool ExternalFallback { get; private set; }

    /// <summary>页面上的可见错误 / 降级说明;空串表示没有。</summary>
    public string? ErrorText => _errorBar.IsVisible ? _errorText.Text : null;

    /// <summary>最近一次网页加载是否完成。</summary>
    public bool LoadCompleted => _loaded;

    /// <summary>等待网页加载完成(用于 --webview-smoke 截图前对齐)。</summary>
    public async Task<bool> WaitForLoadAsync(TimeSpan timeout)
    {
        Task<bool>? pending = _pendingLoad?.Task;
        if (pending == null) return _loaded;
        return await Task.WhenAny(pending, Task.Delay(timeout)) == pending && await pending;
    }

    private void BeginLoad()
    {
        _loaded = false;
        _pendingLoad?.TrySetResult(false); // Superseded navigation.
        _pendingLoad = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private void EndLoad(bool success)
    {
        _loaded = success;
        _pendingLoad?.TrySetResult(success);
        _pendingLoad = null;
    }

    /// <summary>导航(嵌入中交给辅助进程;降级状态则重开浏览器)。</summary>
    public void Navigate(string url)
    {
        _url = url ?? "";
        _urlText.Text = _url;
        if (_embed != null)
        {
            BeginLoad();
            _embed.Navigate(_url);
        }
        else if (ExternalFallback && _allowAutoOpen)
            OpenExternal();
    }

    /// <summary>把焦点交给网页(点击标题栏之外的区域后仍能打字)。</summary>
    public void FocusWebView() => _embed?.FocusWebView();

    /// <summary>
    /// 挂上可视树后再判断:此时才拿得到 TopLevel 的 X11 窗口句柄。
    /// 窗口还没 Show(句柄为空)时等 Opened,避免把「还没显示」误判成「不是 X11」。
    /// </summary>
    private void TryStartEmbedFromTree()
    {
        if (_started)
            return;
        if (OperatingSystem.IsMacOS())
        {
            // macOS 的 NativeControlHost 给的是 NSView,不是 X11 窗口;也不用等 XID。
            TryStartEmbed(x11: false, allowExternal: true);
            return;
        }
        TopLevel? top = TopLevel.GetTopLevel(this);
        if (top == null)
            return;
        if (_x11Probe != null)
        {
            TryStartEmbed(_x11Probe());
            return;
        }
        IPlatformHandle? handle = null;
        try { handle = top.TryGetPlatformHandle(); } catch (Exception) { }
        if (handle == null)
        {
            top.Opened += (_, _) => TryStartEmbedFromTree();
            return;
        }
        bool x11 = string.Equals(handle.HandleDescriptor, "XID", StringComparison.Ordinal);
        bool headless = string.Equals(handle.HandleDescriptor, "STUB", StringComparison.Ordinal);
        TryStartEmbed(x11, allowExternal: !headless);
    }

    /// <summary>核心入口;测试直接调用它注入可判定的 X11/探测结果。</summary>
    internal void TryStartEmbed(bool x11, bool allowExternal = true)
    {
        if (_started)
            return;
        _started = true;
        _allowAutoOpen = allowExternal;

        bool mac = OperatingSystem.IsMacOS();
        WebKitCheck check = mac ? new WebKitCheck(true, "") : (_availability ?? WebKitAvailable.Check());
        WebViewPlan plan = mac ? WebViewPolicy.DecideMac(allowExternal) : WebViewPolicy.Decide(check, x11, allowExternal);
        if (plan.Embed)
        {
            IWebViewEmbed embed = mac ? new MacWebKitEmbed(_url) : new WebKitEmbed(_url);
            embed.Ready += () =>
            {
                _reloadBtn.IsEnabled = true;
                _errorBar.IsVisible = false;
                embed.FocusWebView();
            };
            embed.LoadFinished += () =>
            {
                EndLoad(true);
                _errorBar.IsVisible = false;
            };
            embed.LoadFailed += message =>
            {
                ShowError(I18nCore.Tr("网页加载失败：") + message);
                EndLoad(false);
            };
            embed.Fatal += message =>
            {
                if (!ReferenceEquals(_embed, embed)) return; // Ignore a duplicate fatal event after detaching.
                _embed = null;
                _reloadBtn.IsEnabled = false;
                string notice = allowExternal
                    ? Py.Fmt(I18nCore.Tr("内嵌网页失败（{0}），已在浏览器打开"), message)
                    : I18nCore.Tr("无法内嵌网页") + "：" + message;
                ShowFallback(notice);
                if (allowExternal) OpenExternal();
            };
            _embed = embed;
            _contentHost.Child = (Control)embed; // 两个实现都是 NativeControlHost
            return;
        }

        ShowFallback(plan.Notice);
        if (plan.OpenExternal)
            OpenExternal();
    }

    private void ShowFallback(string notice)
    {
        EndLoad(false);
        ExternalFallback = true;
        _fallbackNotice = notice;
        ShowError(notice);

        StackPanel empty = U.Empty("◇", I18nCore.Tr("无法内嵌网页"));
        var url = new TextBlock
        {
            FontSize = Tok.FsCaption,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        url.Bind(TextBlock.TextProperty, _urlText.GetObservable(TextBlock.TextProperty));
        url.Dyn(TextBlock.ForegroundProperty, "B.InkFaint");
        empty.Children.Add(url);

        Button open = U.Btn(I18nCore.Tr("在浏览器打开"), BtnKind.Soft, (_, _) => OpenExternal());
        open.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Children.Add(U.H(0, open));
        foreach (Control child in empty.Children)
            child.HorizontalAlignment = HorizontalAlignment.Center;

        _contentHost.Child = new ScrollViewer
        {
            Content = empty,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    private void ShowError(string text)
    {
        _errorText.Text = text;
        _errorBar.IsVisible = true;
    }

    private void OpenExternal()
    {
        try
        {
            if (_externalOpen != null)
                _externalOpen(_url);
            else
                ShellOpen.Url(_url);
            ShowError(_fallbackNotice);
        }
        catch (Exception ex)
        {
            ShowError(I18nCore.Tr("打开失败") + ": " + ex.Message);
            AppLog.Warn("外置浏览器打开失败: " + ex.Message);
        }
    }
}
