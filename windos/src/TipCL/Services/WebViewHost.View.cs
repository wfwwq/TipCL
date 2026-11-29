using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace TipCL.Services;

/// <summary>
/// 一个插件网页视图：WebView2 可用时内嵌，不可用（Win7/8.1、没装运行时）时显示兜底面板，
/// 可以「在浏览器中打开」同一个地址。只允许停留在插件源上，其它链接交给系统浏览器。
/// 视图第一次显示时才创建浏览器；从界面上摘下来不会销毁（HwndHost 会被挂到停车窗口），
/// 所以切页面再回来状态还在。调用 <see cref="Dispose"/> 才真正关掉。
/// </summary>
public sealed class PluginWebView : Grid, IDisposable
{
	private string _url;

	private readonly string _plugin;

	private readonly bool _transparent;

	private readonly IDictionary<string, object?>? _props;

	private WebView2? _web;

	private bool _started;

	private bool _disposed;

	// StartAsync 的代数号:await 回来发现号变了 = 期间又有人发起了新一轮,这一趟要自己收尾退出。
	private int _startGen;

	private bool _covered;

	// 首次导航完成前先不露出浏览器:WebView2 先刷一层底色(浅色主题是白)再出页面,深色插件页会白闪一下。
	private bool _loading;

	private string _origin = "";

	private readonly Border _veil = new Border
	{
		Visibility = Visibility.Collapsed
	};

	/// <summary>页面里点了「浮层」等需要回报的事件时用（目前只用于日志/调试）。</summary>
	public event Action<string>? MessageReceived;

	public string Url => _url;

	public string Plugin => _plugin;

	public bool IsEmbedded => _web != null;

	public PluginWebView(string url, string plugin, IDictionary<string, object?>? props = null, bool transparent = false)
	{
		_url = url ?? "";
		_plugin = plugin ?? "";
		_props = props;
		_transparent = transparent;
		base.Focusable = false;
		base.ClipToBounds = true;
		if (transparent)
		{
			base.Background = Brushes.Transparent;
		}
		base.Loaded += delegate
		{
			if (!_started && !_disposed)
			{
				_started = true;
				PageStart();
			}
		};
		WebViewHost.Register(this);
	}

	private async void PageStart()
	{
		try
		{
			await StartAsync();
		}
		catch (Exception ex)
		{
			ShowFallback(I18n.L("页面没能加载：") + ex.Message);
		}
	}

	private string FullUrl()
	{
		return WebViewHost.WithParams(_url, _props);
	}

	private async Task StartAsync()
	{
		// 代数号:每一次 StartAsync 领一个号,await 回来发现号变了 = 期间又有人调了 Reload/StartAsync,
		// 这一趟必须自己收拾干净退出。没有它时连点两次「重新加载」会各建一个 WebView2,
		// _web 只记得后一个,前一个既没被 DisposeWeb 摘掉也没人 Dispose(漏一个 msedgewebview2.exe + HwndHost)。
		int gen = ++_startGen;
		base.Children.Clear();
		if (string.IsNullOrEmpty(_url))
		{
			ShowFallback(I18n.L("插件没有提供页面地址"));
			return;
		}
		if (!WebViewHost.Available)
		{
			ShowFallback(WebViewHost.UnavailableReason);
			return;
		}
		ProgressBar bar = Ui.Prog();
		bar.IsIndeterminate = true;
		bar.Width = 160.0;
		bar.HorizontalAlignment = HorizontalAlignment.Center;
		bar.VerticalAlignment = VerticalAlignment.Center;
		if (!_transparent)
		{
			base.Children.Add(bar);
		}
		CoreWebView2Environment env = await WebViewHost.EnvironmentAsync();
		if (_disposed || gen != _startGen)
		{
			return;
		}
		WebView2 web = new WebView2();
		_loading = !_transparent;
		if (_loading)
		{
			web.Visibility = Visibility.Hidden;
		}
		try
		{
			web.DefaultBackgroundColor = _transparent ? System.Drawing.Color.Transparent : PaperColor();
		}
		catch
		{
		}
		_web = web;
		base.Children.Add(web);
		await web.EnsureCoreWebView2Async(env);
		if (_disposed || gen != _startGen)
		{
			// 初始化期间视图被 Dispose(切页关插件页 / 插件被卸载)—— 此时 Dispose() 早跑过,
			// 它看到的是 _web == null,不会管这个刚落地的 WebView2;
			// 或者期间又发起了新一轮 StartAsync —— 那时 _web 已经指向新实例,这个旧的没人认领。
			// 两种都必须当场收掉,否则浏览器进程 + HwndHost 就永久泄漏了。
			DiscardWeb(web);
			return;
		}
		CoreWebView2 core = web.CoreWebView2;
		if (_loading)
		{
			// 进度条留在浏览器下面,第一帧页面画好(或最多等 3 秒)再把浏览器亮出来
			EventHandler<CoreWebView2NavigationCompletedEventArgs>? done = null;
			done = delegate
			{
				core.NavigationCompleted -= done;
				RevealAfterLoad(web, bar, gen);
			};
			core.NavigationCompleted += done;
			System.Windows.Threading.DispatcherTimer guard = new System.Windows.Threading.DispatcherTimer
			{
				Interval = TimeSpan.FromSeconds(3.0)
			};
			guard.Tick += delegate
			{
				guard.Stop();
				RevealAfterLoad(web, bar, gen);
			};
			guard.Start();
		}
		else
		{
			base.Children.Remove(bar);
		}
		bool dev = WebViewHost.DevToolsFor(_plugin);
		core.Settings.AreDevToolsEnabled = dev;
		core.Settings.AreDefaultContextMenusEnabled = dev;
		core.Settings.IsStatusBarEnabled = false;
		core.Settings.IsZoomControlEnabled = false;
		try
		{
			core.Settings.AreBrowserAcceleratorKeysEnabled = dev;
			core.Settings.IsGeneralAutofillEnabled = false;
			core.Settings.IsPasswordAutosaveEnabled = false;
		}
		catch
		{
		}
		_origin = WebViewHost.OriginOf(_url);
		core.NavigationStarting += OnNavigationStarting;
		core.NewWindowRequested += OnNewWindow;
		core.ProcessFailed += OnProcessFailed;
		core.WebMessageReceived += delegate(object? _, CoreWebView2WebMessageReceivedEventArgs e)
		{
			try
			{
				MessageReceived?.Invoke(e.TryGetWebMessageAsString() ?? "");
			}
			catch
			{
				try
				{
					MessageReceived?.Invoke(e.WebMessageAsJson ?? "");
				}
				catch
				{
				}
			}
		};
		core.Navigate(FullUrl());
		ApplyCover();
	}

	private static System.Drawing.Color PaperColor()
	{
		if (Application.Current?.TryFindResource("B.Paper") is SolidColorBrush b)
		{
			return System.Drawing.Color.FromArgb(255, b.Color.R, b.Color.G, b.Color.B);
		}
		return System.Drawing.Color.White;
	}

	private bool SameOrigin(string uri)
	{
		if (string.IsNullOrEmpty(uri) || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string o = WebViewHost.OriginOf(uri);
		return o.Length > 0 && string.Equals(o, _origin, StringComparison.OrdinalIgnoreCase);
	}

	private static void OpenExternal(string uri)
	{
		if (uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
		{
			Ui.OpenUrl(uri);
		}
	}

	private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
	{
		if (!SameOrigin(e.Uri))
		{
			e.Cancel = true;
			OpenExternal(e.Uri);
		}
	}

	private void OnNewWindow(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
	{
		e.Handled = true;
		string uri = e.Uri ?? "";
		if (!SameOrigin(uri))
		{
			OpenExternal(uri);
		}
		else if (uri.Length > 0)
		{
			// 同源新窗口：仍然交给系统浏览器（插件页面应当用 tipcl.nav.open 跳转）
			OpenExternal(uri);
		}
	}

	private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
	{
		base.Dispatcher.BeginInvoke((Action)delegate
		{
			if (_disposed)
			{
				return;
			}
			Button reload = Ui.Btn(I18n.L("重新加载"), BtnKind.Primary, delegate
			{
				Reload();
			}, "\ue72c");
			SPanel panel = Ui.Empty("\ue7ba", I18n.L("插件页面崩溃了"), e.ProcessFailedKind.ToString());
			panel.Children.Add(reload.Center());
			Border cover = new Border
			{
				Child = panel
			};
			cover.SetResourceReference(Border.BackgroundProperty, "B.Paper");
			DisposeWeb();
			base.Children.Clear();
			base.Children.Add(cover);
		});
	}

	/// <summary>换地址（插件重载后 pageToken 会变）。</summary>
	public void SetUrl(string url)
	{
		if (url == _url)
		{
			return;
		}
		_url = url ?? "";
		_origin = WebViewHost.OriginOf(_url);
		if (_web?.CoreWebView2 != null)
		{
			_web.CoreWebView2.Navigate(FullUrl());
		}
		else if (_started)
		{
			Reload();
		}
	}

	public void Reload()
	{
		if (_disposed)
		{
			// 已销毁的视图不能再拉起浏览器:PageStart 是 async void,在没有可视树的情况下
			// 只会在后台把 WebView2 建起来又没人管(白起一个浏览器进程)。
			return;
		}
		DisposeWeb();
		_started = true;
		PageStart();
	}

	/// <summary>主题切换时通知页面（契约 §7：window 上的 <c>tipcl:theme</c> 事件）。</summary>
	public void PushTheme()
	{
		try
		{
			if (_web?.CoreWebView2 == null)
			{
				return;
			}
			try
			{
				_web.DefaultBackgroundColor = _transparent ? System.Drawing.Color.Transparent : PaperColor();
			}
			catch
			{
			}
			string json = WebViewHost.ThemeJson();
			_ = _web.CoreWebView2.ExecuteScriptAsync("try{window.dispatchEvent(new CustomEvent('tipcl:theme',{detail:" + json + "}));}catch(e){}");
			_web.CoreWebView2.PostWebMessageAsJson("{\"type\":\"theme.changed\",\"theme\":" + json + "}");
		}
		catch
		{
		}
	}

	/// <summary>往页面发一条 JSON 消息（window.chrome.webview 的 message 事件）。</summary>
	public void Post(string json)
	{
		try
		{
			_web?.CoreWebView2?.PostWebMessageAsJson(json);
		}
		catch
		{
		}
	}

	/// <summary>把当前画面截成 PNG(带透明通道);浏览器还没就绪或截图失败时返回 null。浮层用它算可点击区域。</summary>
	internal async Task<System.IO.MemoryStream?> CapturePngAsync()
	{
		CoreWebView2? core = _web?.CoreWebView2;
		if (core == null || _disposed)
		{
			return null;
		}
		System.IO.MemoryStream ms = new System.IO.MemoryStream();
		try
		{
			await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
			ms.Position = 0L;
			return ms;
		}
		catch
		{
			ms.Dispose();
			return null;
		}
	}

	/// <summary>在页面里执行一段脚本,返回结果 JSON;浏览器没就绪 / 出错时返回 null。</summary>
	internal async Task<string?> EvalAsync(string script)
	{
		CoreWebView2? core = _web?.CoreWebView2;
		if (core == null || _disposed)
		{
			return null;
		}
		try
		{
			return await core.ExecuteScriptAsync(script);
		}
		catch
		{
			return null;
		}
	}

	internal void SetCovered(bool covered)
	{
		_covered = covered;
		ApplyCover();
	}

	private bool _suppressed;

	/// <summary>
	/// 临时藏起浏览器（独立 HWND 会盖住 WPF 内容）：比如首页「编辑布局」时要露出卡片的拖拽手柄。
	/// 和对话层遮挡分开记，两者任一为真都隐藏。
	/// </summary>
	public bool Suppressed
	{
		get
		{
			return _suppressed;
		}
		set
		{
			_suppressed = value;
			ApplyCover();
		}
	}

	private void ApplyCover()
	{
		if (_web != null)
		{
			_web.Visibility = (_covered || _suppressed || _loading) ? Visibility.Hidden : Visibility.Visible;
		}
	}

	private void RevealAfterLoad(WebView2 web, UIElement bar, int gen)
	{
		if (_disposed || gen != _startGen || !ReferenceEquals(_web, web) || !_loading)
		{
			return;
		}
		_loading = false;
		base.Children.Remove(bar);
		ApplyCover();
	}

	private void ShowFallback(string reason)
	{
		DisposeWeb();
		base.Children.Clear();
		if (_transparent)
		{
			return;
		}
		string full = FullUrl();
		Button open = Ui.Btn(I18n.L("在浏览器中打开"), BtnKind.Primary, delegate
		{
			Ui.OpenUrl(full);
		}, "\ue8a7");
		open.IsEnabled = !string.IsNullOrEmpty(_url);
		Button recheck = Ui.Btn(I18n.L("重新检测"), BtnKind.Normal, delegate
		{
			if (WebViewHost.Recheck())
			{
				Reload();
			}
			else
			{
				AppServices.Toast(I18n.L("仍然不可用"), WebViewHost.UnavailableReason, ToastKind.Warning);
			}
		}, "\ue72c");
		SPanel buttons = Ui.H(8.0, open, recheck);
		if (WebViewHost.IsWin10OrLater && !WebViewHost.Available)
		{
			buttons.Children.Add(Ui.Btn(I18n.L("安装 WebView2 运行时"), BtnKind.Soft, delegate
			{
				Ui.OpenUrl(WebViewHost.RuntimeDownloadUrl);
			}, "\ue896"));
		}
		buttons.HorizontalAlignment = HorizontalAlignment.Center;
		SPanel panel = Ui.Empty("\ue946", I18n.L("这里没法内嵌插件页面"), reason + "\n" + I18n.L("功能不受影响：可以在系统浏览器里打开同一个页面。"));
		panel.Children.Add(buttons);
		base.Children.Add(Ui.Scroll(panel));
	}

	private void DisposeWeb()
	{
		WebView2 web = _web;
		_web = null;
		if (web == null)
		{
			return;
		}
		try
		{
			base.Children.Remove(web);
		}
		catch
		{
		}
		try
		{
			web.Dispose();
		}
		catch
		{
		}
	}

	/// <summary>收掉一个"不属于 _web 的"WebView2(被新一轮 StartAsync 顶掉的旧实例)。</summary>
	private void DiscardWeb(WebView2 web)
	{
		if (web == null)
		{
			return;
		}
		if (ReferenceEquals(_web, web))
		{
			DisposeWeb();
			return;
		}
		try
		{
			base.Children.Remove(web);
		}
		catch
		{
		}
		try
		{
			web.Dispose();
		}
		catch
		{
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		DisposeWeb();
		WebViewHost.Unregister(this);
	}
}
