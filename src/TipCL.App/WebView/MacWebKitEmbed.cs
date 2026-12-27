// macOS 版的插件网页承载:用系统 WebKit 的 WKWebView 直接嵌进 Avalonia 的原生控件宿主。
//
// 与 Linux 那套(WebKitEmbed.cs:GTK3 + python3-gi 辅助进程 + X11 XReparentWindow)的区别:
// macOS 上 Avalonia 的 NativeControlHost 给的是 NSView*,WebKit 是系统框架,不需要辅助进程,
// 也不需要跨窗口重挂 —— 建一个 WKWebView、addSubview 到父 NSView、按控件尺寸 setFrame 即可。
//
// 互操作全部走 ObjC runtime(不引入 Xamarin.Mac / .NET for macOS 依赖,保持单一 net8.0 目标):
//   objc_getClass / sel_registerName / objc_msgSend / objc_allocateClassPair / class_addMethod。
// 导航代理是自己注册的一个 ObjC 类(TipCLWKNavigationDelegate),用来把
// webView:didFinishNavigation: / didFailProvisionalNavigation:withError: 回传成事件。
//
// ATS:插件网页走 http://127.0.0.1 回环。打包出的 .app 在 Info.plist 里声明
// NSAppTransportSecurity → NSAllowsLocalNetworking;不带 bundle 直接 dotnet run 时
// WebKit 可能按默认 ATS 拦下 http,页面会走 LoadFailed(错误条 + 外置浏览器),不会假装成功。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using TipCL.App.Common;

namespace TipCL.App.WebView;

/// <summary>macOS 的 WKWebView 承载。</summary>
internal sealed class MacWebKitEmbed : NativeControlHost, IWebViewEmbed
{
    public event Action? Ready;

    public event Action? LoadFinished;

    public event Action<string>? LoadFailed;

    public event Action<string>? Fatal;

    public string CurrentUrl => _url;

    private string _url;
    private IntPtr _view;
    private IntPtr _delegate;
    private IntPtr _navigation;
    // A programmatic request returns a WKNavigation before its delegate start arrives.
    private readonly HashSet<IntPtr> _superseded = new();
    private int _loadGeneration;
    private bool _retryRequestedUrl;
    private bool _signalled;
    private int _hostGeneration;

    /// <summary>导航代理回调时按 webView 指针找回实例(NativeControlHost 可能同时存在多个页面)。</summary>
    private static readonly ConcurrentDictionary<IntPtr, MacWebKitEmbed> Live = new();

    public MacWebKitEmbed(string url)
    {
        _url = url ?? "";
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        => CreateForHost(parent, base.CreateNativeControlCore);

    internal IPlatformHandle CreateForHost(IPlatformHandle parent, Func<IPlatformHandle, IPlatformHandle> createPlaceholder)
    {
        int generation = ++_hostGeneration;
        if (!MacWebKit.Available)
        {
            PostFatal(MacWebKit.UnavailableReason);
            return createPlaceholder(parent);
        }
        try
        {
            _view = MacWebKit.CreateWebView(parent.Handle);
            if (_view == IntPtr.Zero)
            {
                PostFatal("WKWebView 创建失败");
                return createPlaceholder(parent);
            }
            _delegate = MacWebKit.CreateNavigationDelegate(_view);
            if (_delegate == IntPtr.Zero)
            {
                MacWebKit.DisposeWebView(_view, IntPtr.Zero);
                _view = IntPtr.Zero;
                PostFatal("WKWebView 导航代理创建失败");
                return createPlaceholder(parent);
            }
            Live[_view] = this;
            _navigation = IntPtr.Zero;
            _superseded.Clear();
            // 控件已挂上,标题栏的「重新加载」可以点了
            Dispatcher.UIThread.Post(delegate
            {
                if (generation != _hostGeneration) return;
                try
                {
                    Ready?.Invoke();
                }
                catch (Exception)
                {
                }
            });
            Navigate(_url); // Queue Ready before an immediately rejected load.
            return new PlatformHandle(_view, "NSView");
        }
        catch (Exception ex)
        {
            AppLog.Warn("macOS 内嵌网页创建失败: " + ex.Message);
            PostFatal(ex.Message);
            return createPlaceholder(parent);
        }
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        ++_hostGeneration;
        IntPtr view = _view;
        _view = IntPtr.Zero;
        if (view != IntPtr.Zero)
        {
            Live.TryRemove(view, out _);
            MacWebKit.DisposeWebView(view, _delegate);
        }
        _delegate = IntPtr.Zero;
        base.DestroyNativeControlCore(control);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Size size = base.ArrangeOverride(finalSize);
        if (_view != IntPtr.Zero)
        {
            // OSX 的坐标就是点(Avalonia 与 AppKit 一致),不用乘缩放
            MacWebKit.SetFrame(_view, 0, 0, finalSize.Width, finalSize.Height);
        }
        return size;
    }

    public void Navigate(string url)
    {
        _url = url ?? "";
        if (_view != IntPtr.Zero)
        {
            OnLoadRequested(MacWebKit.Load(_view, _url));
        }
    }

    public void Reload()
    {
        if (_view != IntPtr.Zero)
        {
            OnLoadRequested(_retryRequestedUrl ? MacWebKit.Load(_view, _url) : MacWebKit.Reload(_view));
        }
    }

    public void FocusWebView()
    {
        if (_view != IntPtr.Zero)
        {
            MacWebKit.Focus(_view);
        }
    }

    private void PostFatal(string message)
    {
        int generation = _hostGeneration;
        Dispatcher.UIThread.Post(delegate
        {
            // A previous native attachment must not send the current page to an external browser.
            if (generation != _hostGeneration) return;
            try
            {
                Fatal?.Invoke(message ?? "未知错误");
            }
            catch (Exception)
            {
            }
        });
    }

    // ───────────────────────── 导航代理回调(由 ObjC 调回来) ─────────────────────────

    internal static MacWebKitEmbed? ForView(IntPtr webView)
        => Live.TryGetValue(webView, out var embed) ? embed : null;

    internal void OnLoadRequested(IntPtr navigation)
    {
        if (_navigation != IntPtr.Zero && _navigation != navigation && !_signalled)
            _superseded.Add(_navigation);
        _superseded.Remove(navigation);
        _navigation = navigation;
        ++_loadGeneration;
        _signalled = false;
        _retryRequestedUrl = navigation == IntPtr.Zero;
        if (_retryRequestedUrl)
            OnLoadEnded(navigation, "WKWebView 未能开始加载网页");
    }

    internal void OnLoadStarted(IntPtr navigation)
    {
        if (navigation == IntPtr.Zero || _superseded.Contains(navigation)) return;
        if (navigation == _navigation && !_signalled) return; // Already recorded by Navigate or Reload.
        _navigation = navigation; // An in-page link can start its own navigation.
        ++_loadGeneration;
        _signalled = false;
        _retryRequestedUrl = false;
    }

    internal void OnLoadEnded(IntPtr navigation, string? error)
    {
        if (_superseded.Remove(navigation) || _navigation != navigation || _signalled)
            return;
        _signalled = true;
        IntPtr view = _view;
        int generation = _loadGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (_view != view || _loadGeneration != generation)
                return;
            try
            {
                if (error == null) LoadFinished?.Invoke();
                else LoadFailed?.Invoke(error);
            }
            catch (Exception)
            {
            }
        });
    }
}

/// <summary>
/// 直接调 ObjC runtime + WebKit/AppKit 的最小封装。只在 macOS 上被调用;
/// Linux/Windows 上这些 P/Invoke 永远不会解析(方法体不执行就不会触发动态库加载)。
/// </summary>
internal static class MacWebKit
{
    private const string ObjCLib = "libobjc.dylib";
    private const int RtldNow = 2;

    [DllImport(ObjCLib)]
    private static extern IntPtr objc_getClass(string name);

    [DllImport(ObjCLib)]
    private static extern IntPtr sel_registerName(string name);

    [DllImport(ObjCLib)]
    private static extern IntPtr objc_allocateClassPair(IntPtr superclass, string name, IntPtr extraBytes);

    [DllImport(ObjCLib)]
    private static extern bool class_addMethod(IntPtr cls, IntPtr name, IntPtr imp, string types);

    [DllImport(ObjCLib)]
    private static extern void objc_registerClassPair(IntPtr cls);

    [DllImport("libc", EntryPoint = "dlopen")]
    private static extern IntPtr dlopen_unix(string path, int mode);

    [DllImport("libc", EntryPoint = "dlerror")]
    private static extern IntPtr dlerror_unix();

    [DllImport("libc", EntryPoint = "dlsym")]
    private static extern IntPtr dlsym_unix(IntPtr handle, string symbol);

    private static readonly object Gate = new();
    private static bool _probed;
    private static string _why = "";
    private static IntPtr _webkit;
    private static IntPtr _msgSend;
    private static IntPtr _delegateClass;

    /// <summary>WebKit 框架在不在(系统框架;取不到就当不可用,页面走降级)。</summary>
    public static bool Available
    {
        get
        {
            Probe();
            return _webkit != IntPtr.Zero && _msgSend != IntPtr.Zero;
        }
    }

    public static string UnavailableReason
    {
        get
        {
            Probe();
            return _why;
        }
    }

    private static void Probe()
    {
        lock (Gate)
        {
            if (_probed)
            {
                return;
            }
            _probed = true;
            try
            {
                if (!OperatingSystem.IsMacOS())
                {
                    _why = "不是 macOS";
                    return;
                }
                _webkit = dlopen_unix("/System/Library/Frameworks/WebKit.framework/WebKit", RtldNow);
                if (_webkit == IntPtr.Zero)
                {
                    _why = "dlopen WebKit.framework 失败：" + Dlerror();
                    return;
                }
                IntPtr libobjc = dlopen_unix("/usr/lib/libobjc.A.dylib", RtldNow);
                if (libobjc == IntPtr.Zero)
                {
                    _why = "dlopen libobjc 失败：" + Dlerror();
                    return;
                }
                _msgSend = dlsym_unix(libobjc, "objc_msgSend");
                if (_msgSend == IntPtr.Zero)
                {
                    _why = "取不到 objc_msgSend";
                }
            }
            catch (Exception ex)
            {
                _why = ex.Message;
            }
        }
    }

    private static string Dlerror()
    {
        try
        {
            IntPtr err = dlerror_unix();
            return err == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(err) ?? "");
        }
        catch (Exception)
        {
            return "";
        }
    }

    // ───────────────────────── objc_msgSend 的几种签名 ─────────────────────────

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Send0(IntPtr receiver, IntPtr selector);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Send1(IntPtr receiver, IntPtr selector, IntPtr arg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Send2(IntPtr receiver, IntPtr selector, IntPtr a1, IntPtr a2);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr SendRect1(IntPtr receiver, IntPtr selector, CGRect rect, IntPtr arg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SendVoid0(IntPtr receiver, IntPtr selector);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SendVoid1(IntPtr receiver, IntPtr selector, IntPtr arg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SendVoidRect(IntPtr receiver, IntPtr selector, CGRect rect);

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;
    }

    private static T Fn<T>() where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(_msgSend);

    private static IntPtr Cls(string name) => objc_getClass(name);

    private static IntPtr Sel(string name) => sel_registerName(name);

    private static IntPtr Send(IntPtr receiver, string selector) => Fn<Send0>()(receiver, Sel(selector));

    private static IntPtr Send(IntPtr receiver, string selector, IntPtr arg) => Fn<Send1>()(receiver, Sel(selector), arg);

    private static IntPtr Send(IntPtr receiver, string selector, IntPtr a1, IntPtr a2) => Fn<Send2>()(receiver, Sel(selector), a1, a2);

    private static void SendVoid(IntPtr receiver, string selector, IntPtr arg) => Fn<SendVoid1>()(receiver, Sel(selector), arg);

    private static IntPtr NsString(string text)
    {
        IntPtr utf8 = Marshal.StringToCoTaskMemUTF8(text ?? "");
        try
        {
            return Send(Cls("NSString"), "stringWithUTF8String:", utf8);
        }
        finally
        {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    /// <summary>建 WKWebView 并挂到父 NSView；由宿主装好导航代理后发起首次导航。</summary>
    public static IntPtr CreateWebView(IntPtr parentView)
    {
        Probe();
        if (_webkit == IntPtr.Zero || _msgSend == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }
        IntPtr cls = Cls("WKWebView");
        if (cls == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }
        IntPtr config = Send(Cls("WKWebViewConfiguration"), "new");
        IntPtr view;
        try
        {
            IntPtr alloc = Send(cls, "alloc");
            view = Fn<SendRect1>()(alloc, Sel("initWithFrame:configuration:"), default, config);
        }
        finally
        {
            Release(config); // WKWebView copies the configuration passed to its initializer.
        }
        if (view == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }
        if (parentView != IntPtr.Zero)
        {
            SendVoid(parentView, "addSubview:", view);
        }
        // 让 AppKit 跟着父视图放大缩小(宽高可伸缩)
        Fn<SendVoid1>()(view, Sel("setAutoresizingMask:"), new IntPtr(18));
        return view;
    }

    /// <summary>[webView loadRequest:[NSURLRequest requestWithURL:[NSURL URLWithString:url]]]</summary>
    public static IntPtr Load(IntPtr view, string url)
    {
        try
        {
            IntPtr nsUrl = Send(Cls("NSURL"), "URLWithString:", NsString(url));
            if (nsUrl == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            IntPtr request = Send(Cls("NSURLRequest"), "requestWithURL:", nsUrl);
            return request == IntPtr.Zero ? IntPtr.Zero : Send(view, "loadRequest:", request);
        }
        catch (Exception ex)
        {
            AppLog.Warn("macOS 内嵌网页导航失败: " + ex.Message);
            return IntPtr.Zero;
        }
    }

    public static IntPtr Reload(IntPtr view) => Send(view, "reload");

    public static void Focus(IntPtr view)
    {
        try
        {
            IntPtr window = Send(view, "window");
            if (window != IntPtr.Zero)
            {
                SendVoid(window, "makeFirstResponder:", view);
            }
        }
        catch (Exception)
        {
        }
    }

    public static void SetFrame(IntPtr view, double x, double y, double width, double height)
    {
        try
        {
            Fn<SendVoidRect>()(view, Sel("setFrame:"), new CGRect { X = x, Y = y, Width = width, Height = height });
        }
        catch (Exception)
        {
        }
    }

    public static void DisposeWebView(IntPtr view, IntPtr navigationDelegate)
    {
        try
        {
            if (navigationDelegate != IntPtr.Zero)
            {
                SendVoid(view, "setNavigationDelegate:", IntPtr.Zero);
            }
            SendVoid0 stop = Fn<SendVoid0>();
            stop(view, Sel("stopLoading"));
            SendVoid0 remove = Fn<SendVoid0>();
            remove(view, Sel("removeFromSuperview"));
        }
        catch (Exception)
        {
        }
        finally
        {
            Release(navigationDelegate);
            Release(view);
        }
    }

    private static void Release(IntPtr owned)
    {
        if (owned != IntPtr.Zero)
            Fn<SendVoid0>()(owned, Sel("release"));
    }

    // ───────────────────────── 导航代理(自建 ObjC 类) ─────────────────────────

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DidFinishFn(IntPtr self, IntPtr cmd, IntPtr webView, IntPtr navigation);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DidFailFn(IntPtr self, IntPtr cmd, IntPtr webView, IntPtr navigation, IntPtr error);

    private static DidFinishFn? _didStart;
    private static DidFinishFn? _didFinish;
    private static DidFailFn? _didFail;

    private static void DidFinish(IntPtr self, IntPtr cmd, IntPtr webView, IntPtr navigation)
    {
        try
        {
            MacWebKitEmbed.ForView(webView)?.OnLoadEnded(navigation, null);
        }
        catch (Exception)
        {
        }
    }

    private static void DidFail(IntPtr self, IntPtr cmd, IntPtr webView, IntPtr navigation, IntPtr error)
    {
        string message = "";
        try
        {
            if (error != IntPtr.Zero)
            {
                IntPtr desc = Send(error, "localizedDescription");
                if (desc != IntPtr.Zero)
                {
                    IntPtr utf8 = Send(desc, "UTF8String");
                    message = utf8 == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(utf8) ?? "");
                }
            }
        }
        catch (Exception)
        {
        }
        try
        {
            MacWebKitEmbed.ForView(webView)?.OnLoadEnded(navigation, message.Length > 0 ? message : "加载失败");
        }
        catch (Exception)
        {
        }
    }

    /// <summary>建一次代理类并挂到 webView 上;返回由宿主持有并在拆卸时释放的代理。</summary>
    public static IntPtr CreateNavigationDelegate(IntPtr webView)
    {
        Probe();
        if (_msgSend == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }
        IntPtr cls = EnsureDelegateClass();
        if (cls == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }
        IntPtr alloc = Send(cls, "alloc");
        IntPtr obj = Send(alloc, "init");
        if (obj != IntPtr.Zero)
        {
            SendVoid(webView, "setNavigationDelegate:", obj);
        }
        return obj;
    }

    private static IntPtr EnsureDelegateClass()
    {
        lock (Gate)
        {
            if (_delegateClass != IntPtr.Zero)
            {
                return _delegateClass;
            }
            try
            {
                _didStart ??= (_, _, view, navigation) => MacWebKitEmbed.ForView(view)?.OnLoadStarted(navigation);
                _didFinish ??= DidFinish;
                _didFail ??= DidFail;
                IntPtr cls = objc_allocateClassPair(Cls("NSObject"), "TipCLWKNavigationDelegate", IntPtr.Zero);
                if (cls == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }
                class_addMethod(cls, Sel("webView:didStartProvisionalNavigation:"), Marshal.GetFunctionPointerForDelegate(_didStart), "v@:@@");
                class_addMethod(cls, Sel("webView:didFinishNavigation:"), Marshal.GetFunctionPointerForDelegate(_didFinish), "v@:@@");
                class_addMethod(cls, Sel("webView:didFailProvisionalNavigation:withError:"), Marshal.GetFunctionPointerForDelegate(_didFail), "v@:@@@");
                class_addMethod(cls, Sel("webView:didFailNavigation:withError:"), Marshal.GetFunctionPointerForDelegate(_didFail), "v@:@@@");
                objc_registerClassPair(cls);
                _delegateClass = cls;
                return cls;
            }
            catch (Exception ex)
            {
                AppLog.Warn("macOS 内嵌网页代理注册失败: " + ex.Message);
                return IntPtr.Zero;
            }
        }
    }
}
