using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using TipCL.Services;

namespace TipCL.Pages.Plugins;

/// <summary>
/// 插件浮层（kind "overlay"）：贴在主窗口上的无边框子窗口（Owner = 主窗口），
/// 跟着主窗口移动 / 缩放 / 最小化。大小、锚点、边距、是否点击穿透来自 spec，运行时可以被 ui.overlayUpdate 改。
/// 透明背景：窗口不用 AllowsTransparency（WebView2 的 HWND 在分层窗口里画不出来），
/// 改为把 DWM 玻璃扩展到整个客户区 + WebView2 DefaultBackgroundColor 透明。Win10/11 上一般是透明的；
/// 个别显卡驱动 / 远程桌面下可能显示成黑底，插件应当允许用户关掉浮层。
/// 点击穿透：WS_EX_LAYERED | WS_EX_TRANSPARENT（整个浮层都不接收鼠标）。
/// Win7/8.1 或没装 WebView2 运行时：不显示浮层（契约 §11）。
/// </summary>
public static class PluginOverlays
{
	private sealed class State
	{
		public UiContribution C = null!;

		public double Width = 240.0;

		public double Height = 320.0;

		public string Anchor = "bottom-right";

		public double MarginX = 24.0;

		public double MarginY = 24.0;

		public bool ClickThrough;

		public bool Visible = true;

		public OverlayWindow? Win;
	}

	private static readonly Dictionary<string, State> _states = new Dictionary<string, State>();

	// 前台窗口是不是我们自己的桌宠浮层(主窗口据此不暂停动态壁纸)
	public static bool IsOverlayHandle(IntPtr h)
	{
		if (h == IntPtr.Zero)
		{
			return false;
		}
		foreach (State st in _states.Values)
		{
			if (st.Win != null && !st.Win.IsClosed && st.Win.Hwnd == h)
			{
				return true;
			}
		}
		return false;
	}

	private static MainWindow? _main;

	public static void Attach(MainWindow main)
	{
		if (_main != null)
		{
			return;
		}
		_main = main;
		PluginUi.Changed += Sync;
		main.LocationChanged += delegate
		{
			RepositionAll();
		};
		main.SizeChanged += delegate
		{
			RepositionAll();
		};
		main.StateChanged += delegate
		{
			RepositionAll();
		};
		main.Closed += delegate
		{
			CloseAll();
		};
		// 启动游戏后「隐藏启动器」只是 Hide 主窗口，被拥有的窗口不会跟着藏：自己处理
		main.IsVisibleChanged += delegate
		{
			if (main.IsVisible)
			{
				RepositionAll();
				return;
			}
			foreach (State st in _states.Values)
			{
				if (st.Win != null && !st.Win.IsClosed)
				{
					st.Win.Hide();
				}
			}
		};
		WebViewHost.AvailabilityChanged += Sync;
	}

	private static void Sync()
	{
		if (_main == null)
		{
			return;
		}
		List<UiContribution> list = PluginUi.OfKind("overlay").ToList();
		HashSet<string> keys = new HashSet<string>(list.Select((UiContribution c) => c.Key));
		foreach (string stale in _states.Keys.Where((string k) => !keys.Contains(k)).ToList())
		{
			_states[stale].Win?.Shutdown();
			_states.Remove(stale);
		}
		if (!WebViewHost.Available)
		{
			return;
		}
		foreach (UiContribution c in list)
		{
			if (!_states.TryGetValue(c.Key, out State st))
			{
				st = new State
				{
					C = c
				};
				ApplySpec(st, c.Spec);
				_states[c.Key] = st;
			}
			else
			{
				bool urlChanged = st.C.Url != c.Url;
				st.C = c;
				if (urlChanged)
				{
					st.Win?.View.SetUrl(c.Url);
				}
			}
			Apply(st);
		}
	}

	private static void ApplySpec(State st, JsonElement s)
	{
		if (s.ValueKind != JsonValueKind.Object)
		{
			return;
		}
		if (J.TryGet(s, "width", out JsonElement w) && w.ValueKind == JsonValueKind.Number)
		{
			st.Width = Clamp.Of(w.GetDouble(), 24.0, 2000.0);
		}
		if (J.TryGet(s, "height", out JsonElement h) && h.ValueKind == JsonValueKind.Number)
		{
			st.Height = Clamp.Of(h.GetDouble(), 24.0, 2000.0);
		}
		string anchor = J.Str(s, "anchor");
		if (anchor.Length > 0)
		{
			st.Anchor = anchor;
		}
		if (J.TryGet(s, "margin", out JsonElement m))
		{
			if (m.ValueKind == JsonValueKind.Number)
			{
				st.MarginX = (st.MarginY = m.GetDouble());
			}
			else if (m.ValueKind == JsonValueKind.Object)
			{
				st.MarginX = J.Num(m, "x", st.MarginX);
				st.MarginY = J.Num(m, "y", st.MarginY);
			}
			else if (m.ValueKind == JsonValueKind.Array && m.GetArrayLength() >= 2)
			{
				st.MarginX = m[0].GetDouble();
				st.MarginY = m[1].GetDouble();
			}
		}
		if (J.TryGet(s, "clickThrough", out JsonElement ct) && (ct.ValueKind == JsonValueKind.True || ct.ValueKind == JsonValueKind.False))
		{
			st.ClickThrough = ct.ValueKind == JsonValueKind.True;
		}
		if (J.TryGet(s, "visible", out JsonElement v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False))
		{
			st.Visible = v.ValueKind == JsonValueKind.True;
		}
	}

	/// <summary>ui.overlayUpdate（plugins.ui_request kind "overlay"）。</summary>
	public static void Update(string plugin, JsonElement payload)
	{
		string id = PluginEvents.FStr(payload, "id");
		State? st = _states.Values.FirstOrDefault((State s) => s.C.Plugin == plugin && (id.Length == 0 || s.C.Id == id));
		if (st == null)
		{
			return;
		}
		ApplySpec(st, payload);
		JsonElement inner = J.Obj(payload, "params");
		if (inner.ValueKind != JsonValueKind.Object)
		{
			inner = J.Obj(payload, "data");
		}
		if (inner.ValueKind == JsonValueKind.Object)
		{
			ApplySpec(st, inner);
		}
		Apply(st);
	}

	private static void Apply(State st)
	{
		if (_main == null)
		{
			return;
		}
		if (!st.Visible || !WebViewHost.Available)
		{
			if (st.Win != null && !st.Win.IsClosed)
			{
				st.Win.Hide();
			}
			return;
		}
		if (st.Win != null && st.Win.IsClosed)
		{
			st.Win.Shutdown();
			st.Win = null;
		}
		if (st.Win == null)
		{
			st.Win = new OverlayWindow(st.C);
			try
			{
				if (_main.IsLoaded)
				{
					st.Win.Owner = _main;
				}
			}
			catch
			{
			}
		}
		st.Win.Width = st.Width;
		st.Win.Height = st.Height;
		st.Win.SetClickThrough(st.ClickThrough);
		Position(st);
		if (_main.WindowState != WindowState.Minimized && _main.IsVisible)
		{
			if (!st.Win.IsVisible)
			{
				st.Win.Show();
			}
		}
	}

	private static void RepositionAll()
	{
		foreach (State st in _states.Values)
		{
			if (st.Win != null && st.Visible)
			{
				if (_main != null && _main.WindowState == WindowState.Minimized)
				{
					continue;
				}
				if (st.Win.IsClosed)
				{
					continue;
				}
				Position(st);
				if (!st.Win.IsVisible && _main != null && _main.IsVisible)
				{
					st.Win.Show();
				}
			}
		}
	}

	private static void Position(State st)
	{
		MainWindow? main = _main;
		OverlayWindow? win = st.Win;
		if (main == null || win == null)
		{
			return;
		}
		PresentationSource? src = PresentationSource.FromVisual(main);
		if (src?.CompositionTarget == null)
		{
			return;
		}
		Point tl;
		try
		{
			tl = src.CompositionTarget.TransformFromDevice.Transform(main.PointToScreen(new Point(0.0, 0.0)));
		}
		catch
		{
			return;
		}
		double w = main.ActualWidth;
		double h = main.ActualHeight;
		string a = st.Anchor.ToLowerInvariant();
		double x = a.Contains("left") ? (tl.X + st.MarginX) : (a.Contains("right") ? (tl.X + w - st.Width - st.MarginX) : (tl.X + (w - st.Width) / 2.0));
		double y = a.Contains("top") ? (tl.Y + st.MarginY) : (a.Contains("bottom") ? (tl.Y + h - st.Height - st.MarginY) : (tl.Y + (h - st.Height) / 2.0));
		win.Left = Math.Round(x);
		win.Top = Math.Round(y);
	}

	private static void CloseAll()
	{
		foreach (State st in _states.Values)
		{
			st.Win?.Shutdown();
			st.Win = null;
		}
		_states.Clear();
	}
}

/// <summary>浮层窗口本身。</summary>
internal sealed class OverlayWindow : Window
{
	private struct MARGINS
	{
		public int Left;

		public int Right;

		public int Top;

		public int Bottom;
	}

	private const int GWL_EXSTYLE = -20;

	private const int WS_EX_TRANSPARENT = 32;

	private const int WS_EX_TOOLWINDOW = 128;

	private const int WS_EX_LAYERED = 524288;

	private const int WS_EX_NOACTIVATE = 134217728;

	private const int LWA_ALPHA = 2;

	private bool _clickThrough;

	private bool _closing;

	public PluginWebView View { get; }

	public UiContribution C { get; }

	[DllImport("user32.dll", EntryPoint = "GetWindowLong")]
	private static extern int GetWindowLong32(IntPtr hwnd, int index);

	[DllImport("user32.dll", EntryPoint = "SetWindowLong")]
	private static extern int SetWindowLong32(IntPtr hwnd, int index, int value);

	[DllImport("user32.dll")]
	private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

	[DllImport("user32.dll")]
	private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

	[DllImport("user32.dll")]
	private static extern short GetAsyncKeyState(int vKey);

	[DllImport("gdi32.dll")]
	private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

	[DllImport("gdi32.dll")]
	private static extern int CombineRgn(IntPtr dest, IntPtr src1, IntPtr src2, int mode);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(IntPtr obj);

	private const int RGN_OR = 2;

	// ── 透明区域点击穿透 ──
	// 浮层是一整块矩形窗口:桌宠只占其中一小块,其余透明的部分照样吃掉鼠标,
	// 盖在主窗口右下角时「编辑组件」等按钮就点不动了。
	// 做法:鼠标在浮层范围内时每 60ms 问一次页面「光标下面有没有看得见的东西」(见 PointScript),
	// 没有就给浮层加 WS_EX_TRANSPARENT|WS_EX_LAYERED(和 clickThrough 同一套),点击落到下面的主窗口;
	// 回到桌宠身上再去掉。

	private readonly System.Windows.Threading.DispatcherTimer _maskTimer = new System.Windows.Threading.DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(60.0)
	};

	private bool _maskBusy;


	[DllImport("dwmapi.dll")]
	private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

	public OverlayWindow(UiContribution c)
	{
		C = c;
		base.WindowStyle = WindowStyle.None;
		base.ResizeMode = ResizeMode.NoResize;
		base.ShowInTaskbar = false;
		base.ShowActivated = false;
		base.Topmost = false;
		base.Background = Brushes.Transparent;
		base.Title = c.Label;
		WindowChrome.SetWindowChrome(this, new WindowChrome
		{
			CaptionHeight = 0.0,
			ResizeBorderThickness = new Thickness(0.0),
			GlassFrameThickness = new Thickness(-1.0),
			CornerRadius = new CornerRadius(0.0),
			UseAeroCaptionButtons = false
		});
		View = new PluginWebView(c.Url, c.Plugin, new Dictionary<string, object?>
		{
			["overlay"] = c.Id
		}, transparent: true);
		base.Content = View;
		base.SourceInitialized += delegate
		{
			IntPtr hwnd = new WindowInteropHelper(this).Handle;
			try
			{
				HwndSource src = HwndSource.FromHwnd(hwnd);
				if (src?.CompositionTarget != null)
				{
					src.CompositionTarget.BackgroundColor = Colors.Transparent;
				}
				MARGINS margins = new MARGINS
				{
					Left = -1,
					Right = -1,
					Top = -1,
					Bottom = -1
				};
				DwmExtendFrameIntoClientArea(hwnd, ref margins);
			}
			catch
			{
			}
			ApplyExStyle();
			// 点浮层不要把它激活:否则主窗口失去激活,启动页动态壁纸会暂停,直到再点一下主窗口
			try
			{
				HwndSource.FromHwnd(hwnd)?.AddHook(NoActivateHook);
			}
			catch
			{
			}
			OverlayLog("overlay " + c.Plugin + "/" + c.Id + " shown, hit-test timer started");
			_maskTimer.Start();
		};
		_maskTimer.Tick += delegate
		{
			_ticks++;
			try
			{
				SetChildrenEnabled(new WindowInteropHelper(this).Handle, !_autoPass);
			}
			catch
			{
			}
			try
			{
				Heartbeat();
			}
			catch (Exception ex)
			{
				OverlayLog("heartbeat error " + ex.Message);
			}
			UpdateHitMask();
		};
		base.Closed += delegate
		{
			_closing = true;
			_maskTimer.Stop();
		};
		// 浮层被点激活后又切到别的程序:主窗口不会再收到失活,这里补上暂停壁纸
		base.Deactivated += delegate
		{
			IntPtr fg = GetForegroundWindow();
			IntPtr main = base.Owner != null ? new WindowInteropHelper(base.Owner).Handle : IntPtr.Zero;
			if (fg != main && !PluginOverlays.IsOverlayHandle(fg))
			{
				TipCL.Services.Wallpaper.SetWindowActive(active: false);
			}
		};
	}

	// 判断浮层页面里 (x,y) 这一点上有没有「看得见的东西」:返回 "1|标签" 表示这里有内容(浮层接住鼠标),"0|标签" 表示透明(放行给主窗口)。
	// img / canvas 按像素 alpha 判断;读不出像素(跨域图片、WebGL 画布)时:铺满大半个浮层的当透明(一般是特效层),小的当有内容。
	private const string PointScript = @"(function(x,y){
var W=innerWidth,H=innerHeight;
function tr(c){return !c||c==='transparent'||/rgba\([^)]*,\s*0\)$/.test(c);}
function big(q){return q.width*q.height>W*H*0.6;}
function px(src,q,sw,sh){try{var o=document.createElement('canvas');o.width=1;o.height=1;var c=o.getContext('2d');var fx=(x-q.left)/q.width*sw,fy=(y-q.top)/q.height*sh;c.drawImage(src,Math.floor(fx),Math.floor(fy),1,1,0,0,1,1);return c.getImageData(0,0,1,1).data[3];}catch(e){return -1;}}
var st=document.elementsFromPoint(x,y);
for(var n=0;n<st.length;n++){var e=st[n];var t=e.tagName.toUpperCase();if(t==='HTML'||t==='BODY'){var cb=getComputedStyle(e);if(!tr(cb.backgroundColor)||cb.backgroundImage!=='none')return '1|'+t;continue;}
var cs=getComputedStyle(e);if(cs.visibility==='hidden'||cs.pointerEvents==='none')continue;if(e.checkVisibility){try{if(!e.checkVisibility({opacityProperty:true,visibilityProperty:true}))continue;}catch(z){}}
var q=e.getBoundingClientRect();
if(t==='VIDEO'){var av=px(e,q,e.videoWidth||q.width,e.videoHeight||q.height);if(av>8)return '1|VIDEO';if(av<0&&!big(q))return '1|VIDEO?';continue;}if(t==='CANVAS'){var a=px(e,q,e.width,e.height);if(a>8)return '1|CANVAS';if(a<0&&!big(q))return '1|CANVAS?';continue;}
if(t==='IMG'){var a2=px(e,q,e.naturalWidth||q.width,e.naturalHeight||q.height);if(a2>8)return '1|IMG';if(a2<0&&!big(q))return '1|IMG?';continue;}
if(/^(SVG|IFRAME|BUTTON|INPUT|TEXTAREA|SELECT|OBJECT|EMBED|A)$/.test(t)){if(big(q)&&(t==='SVG'||t==='IFRAME'||t==='OBJECT'||t==='EMBED'))continue;return '1|'+t;}
if(e.ownerSVGElement){return '1|'+t;}
if(!tr(cs.backgroundColor))return '1|'+t+'.bg';if(cs.backgroundImage!=='none'&&!big(q))return '1|'+t+'.bgimg';
for(var c=e.firstChild;c;c=c.nextSibling){if(c.nodeType===3&&c.textContent.trim()){var rg=document.createRange();rg.selectNodeContents(c);var rs=rg.getClientRects();for(var k=0;k<rs.length;k++){var r=rs[k];if(x>=r.left&&x<=r.right&&y>=r.top&&y<=r.bottom)return '1|text';}}}}
return '0|'+(st.length?st[0].tagName:'');})";

	// 插件的 clickThrough 只当提示:无论如何都逐点判断。透明处放行给启动器,桌宠身上照样能拖、能滚轮缩放。
	// 默认放行,直到光标确实落在桌宠上。
	private bool _autoPass = true;

	private string _lastHit = "";

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out POINT pt);

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

	private struct POINT
	{
		public int X;

		public int Y;
	}

	private struct RECT
	{
		public int Left;

		public int Top;

		public int Right;

		public int Bottom;
	}

	private const int WM_MOUSEACTIVATE = 0x0021;

	private const int MA_NOACTIVATE = 3;

	private const int WM_STYLECHANGING = 0x007C;

	private const int WM_NCHITTEST = 0x0084;

	private const int HTTRANSPARENT = -1;

	[DllImport("user32.dll")]
	private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);

	[DllImport("user32.dll")]
	private static extern bool EnableWindow(IntPtr hwnd, bool enable);

	[DllImport("user32.dll")]
	private static extern bool IsWindowEnabled(IntPtr hwnd);

	private bool? _childrenEnabled;

	// 日志显示:系统把 WS_EX_LAYERED 去掉了(ex=0x80000A0),单有 WS_EX_TRANSPARENT 时点击照样被浮层里的 WebView2 子窗口接走。
	// 改用「禁用子窗口」:命中测试会跳过被禁用的子窗口,落到浮层本体,本体再回 HTTRANSPARENT 交给下面的主窗口。
	private void SetChildrenEnabled(IntPtr hwnd, bool enable)
	{
		// 不缓存:WebView2 的子窗口在浮层显示后才创建、也可能重建,每次都逐个核对
		if (hwnd == IntPtr.Zero)
		{
			return;
		}
		int changed = 0;
		int total = 0;
		for (IntPtr ch = GetWindow(hwnd, 5u); ch != IntPtr.Zero; ch = GetWindow(ch, 2u))
		{
			total++;
			if (IsWindowEnabled(ch) != enable)
			{
				EnableWindow(ch, enable);
				changed++;
			}
		}
		if (changed > 0 || _childrenEnabled != enable)
		{
			_childrenEnabled = enable;
			OverlayLog("children " + (enable ? "enabled" : "disabled (pass-through)") + " changed " + changed + "/" + total);
		}
	}

	private struct STYLESTRUCT
	{
		public int styleOld;

		public int styleNew;
	}

	private IntPtr NoActivateHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
	{
		// 穿透时:窗口本身对命中测试回 HTTRANSPARENT,系统会把点击交给同线程下面的主窗口
		if (msg == WM_NCHITTEST && _autoPass)
		{
			handled = true;
			return new IntPtr(HTTRANSPARENT);
		}
		if (msg == WM_MOUSEACTIVATE)
		{
			OverlayLog("WM_MOUSEACTIVATE -> MA_NOACTIVATE");
			handled = true;
			return new IntPtr(MA_NOACTIVATE);
		}
		// WPF 自己刷新窗口样式时会用它缓存的旧值覆盖掉我们后加的扩展样式(不激活 / 点击穿透),这里拦下来补回去
		if (msg == WM_STYLECHANGING && wParam.ToInt64() == GWL_EXSTYLE && lParam != IntPtr.Zero)
		{
			try
			{
				STYLESTRUCT ss = Marshal.PtrToStructure<STYLESTRUCT>(lParam);
				int want = ss.styleNew | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
				want = _autoPass ? (want | WS_EX_TRANSPARENT | WS_EX_LAYERED) : (want & ~WS_EX_TRANSPARENT & ~WS_EX_LAYERED);
				if (want != ss.styleNew)
				{
					ss.styleNew = want;
					Marshal.StructureToPtr(ss, lParam, false);
				}
			}
			catch
			{
			}
		}
		return IntPtr.Zero;
	}

	private bool _loggedNoResult;

	private long _ticks;

	private DateTime _lastBeat = DateTime.MinValue;

	private string _lastReason = "";

	[DllImport("user32.dll")]
	private static extern IntPtr WindowFromPoint(POINT pt);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder sb, int max);

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

	[DllImport("user32.dll")]
	private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

	[DllImport("user32.dll")]
	private static extern IntPtr GetForegroundWindow();

	private static string Describe(IntPtr h)
	{
		if (h == IntPtr.Zero)
		{
			return "0";
		}
		System.Text.StringBuilder sb = new System.Text.StringBuilder(128);
		GetClassName(h, sb, 128);
		GetWindowThreadProcessId(h, out uint pid);
		string pn = "?";
		try
		{
			pn = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
		}
		catch
		{
		}
		return "0x" + h.ToInt64().ToString("X") + "[" + sb + "/" + pn + "]";
	}

	// 心跳日志默认关闭;设环境变量 TIPCL_OVERLAY_DIAG=1 才打开
	private static readonly bool DiagEnabled = Environment.GetEnvironmentVariable("TIPCL_OVERLAY_DIAG") == "1";

	// 诊断:每 1.5 秒记一次窗口和光标状态
	private void Heartbeat()
	{
		if (!DiagEnabled || (DateTime.Now - _lastBeat).TotalMilliseconds < 1500)
		{
			return;
		}
		_lastBeat = DateTime.Now;
		IntPtr hwnd = new WindowInteropHelper(this).Handle;
		GetCursorPos(out POINT pt);
		GetWindowRect(hwnd, out RECT wr);
		IntPtr under = WindowFromPoint(pt);
		IntPtr top = GetAncestor(under, 2u);
		int ex = hwnd == IntPtr.Zero ? 0 : GetWindowLong32(hwnd, GWL_EXSTYLE);
		OverlayLog("beat t=" + _ticks + " vis=" + base.IsVisible + " ct=" + _clickThrough + " auto=" + _autoPass + " busy=" + _maskBusy
			+ " me=" + Describe(hwnd) + " rect=" + wr.Left + "," + wr.Top + "," + wr.Right + "," + wr.Bottom
			+ " wpf=" + Math.Round(base.Left) + "," + Math.Round(base.Top) + "," + Math.Round(base.ActualWidth) + "x" + Math.Round(base.ActualHeight)
			+ " ex=0x" + ex.ToString("X") + " cur=" + pt.X + "," + pt.Y + " under=" + Describe(under) + " top=" + Describe(top)
			+ " fg=" + Describe(GetForegroundWindow()) + " why=" + _lastReason);
	}

	private async void UpdateHitMask()
	{
		if (_maskBusy || _closing || !base.IsVisible)
		{
			_lastReason = "busy/closing/hidden";
			return;
		}
		IntPtr hwnd = new WindowInteropHelper(this).Handle;
		if (hwnd == IntPtr.Zero)
		{
			_lastReason = "nohwnd/clickThrough";
			return;
		}
		// 按着左键(正在拖桌宠 / 正在点按钮)时不切换
		if ((GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0)
		{
			_lastReason = "mouse down";
			return;
		}
		if (!GetCursorPos(out POINT pt) || !GetWindowRect(hwnd, out RECT wr))
		{
			_lastReason = "no cursor/rect";
			return;
		}
		if (pt.X < wr.Left || pt.X >= wr.Right || pt.Y < wr.Top || pt.Y >= wr.Bottom)
		{
			_lastReason = "cursor outside";
			return;
		}
		_lastReason = "checking";
		_maskBusy = true;
		try
		{
			double kx = (wr.Right - wr.Left) / Math.Max(1.0, base.ActualWidth);
			double ky = (wr.Bottom - wr.Top) / Math.Max(1.0, base.ActualHeight);
			double x = (pt.X - wr.Left) / kx;
			double y = (pt.Y - wr.Top) / ky;
			string script = PointScript + "(" + x.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "," + y.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + ")";
			Task<string?> eval = View.EvalAsync(script);
			// 页面卡住时别让判断永远挂着:超过 400ms 就按透明处理
			string? res = (await Task.WhenAny(eval, Task.Delay(400)) == eval) ? eval.Result : null;
			if (res == null && !_loggedNoResult)
			{
				_loggedNoResult = true;
				OverlayLog("hit script returned nothing (webview not ready / timeout) -> pass");
			}
			if (_closing)
			{
				return;
			}
			// 脚本没结果(页面没就绪)时放行:宁可点不到桌宠,也不要挡住启动器
			string hit = (res ?? "").Trim('"');
			bool solid = hit.StartsWith("1", StringComparison.Ordinal);
			if (hit != _lastHit)
			{
				_lastHit = hit;
				OverlayLog("hit " + hit + " @" + Math.Round(x) + "," + Math.Round(y) + " pass=" + !solid);
			}
			SetAutoPass(!solid);
		}
		catch (Exception ex)
		{
			OverlayLog("hit error " + ex.Message);
			SetAutoPass(true);
		}
		finally
		{
			_maskBusy = false;
		}
	}

	private void SetAutoPass(bool on)
	{
		if (_autoPass != on)
		{
			_autoPass = on;
			ApplyExStyle();
		}
	}

	// 诊断:%TEMP%\TipCL-overlay.log,只记状态变化
	private static void OverlayLog(string line)
	{
		try
		{
			string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TipCL-overlay.log");
			System.IO.FileInfo fi = new System.IO.FileInfo(path);
			if (fi.Exists && fi.Length > 262144)
			{
				fi.Delete();
			}
			System.IO.File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + Environment.NewLine);
		}
		catch
		{
		}
	}

	public void SetClickThrough(bool on)
	{
		if (_clickThrough != on)
		{
			_clickThrough = on;
			ApplyExStyle();
		}
	}

	private void ApplyExStyle()
	{
		IntPtr hwnd = new WindowInteropHelper(this).Handle;
		if (hwnd == IntPtr.Zero)
		{
			return;
		}
		try
		{
			int ex = GetWindowLong32(hwnd, GWL_EXSTYLE);
			ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
			bool pass = _autoPass;
			ex = (pass ? (ex | WS_EX_TRANSPARENT | WS_EX_LAYERED) : (ex & ~WS_EX_TRANSPARENT & ~WS_EX_LAYERED));
			SetWindowLong32(hwnd, GWL_EXSTYLE, ex);
			SetChildrenEnabled(hwnd, !pass);
			if (pass)
			{
				SetLayeredWindowAttributes(hwnd, 0u, byte.MaxValue, LWA_ALPHA);
			}
		}
		catch
		{
		}
	}

	public bool IsClosed => _closing;

	public IntPtr Hwnd => new WindowInteropHelper(this).Handle;

	public void Shutdown()
	{
		_maskTimer.Stop();
		try
		{
			View.Dispose();
		}
		catch
		{
		}
		if (_closing)
		{
			return;
		}
		_closing = true;
		try
		{
			Close();
		}
		catch
		{
		}
	}
}
