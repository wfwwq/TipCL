using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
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
	// 做法:每 250ms 在浮层页面里量一次「看得见的东西」占的矩形(见 HitScript),外扩几像素拼成窗口区域
	// (SetWindowRgn),区域外的点击直接落到下面的主窗口。脚本失败时退回整窗(保持旧行为)。

	private readonly System.Windows.Threading.DispatcherTimer _maskTimer = new System.Windows.Threading.DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(250.0)
	};

	private bool _maskBusy;

	private string _maskKey = "";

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
			_maskTimer.Start();
		};
		_maskTimer.Tick += delegate
		{
			UpdateHitMask();
		};
		base.Closed += delegate
		{
			_closing = true;
			_maskTimer.Stop();
		};
	}

	// 在浮层页面里找出「看得见的东西」占的矩形(CSS 像素):图片 / 视频 / svg / 表单控件 / 有背景或边框的元素 / 文字。
	// canvas 先尝试按像素 alpha 收紧到实际画了东西的范围;读不出来(WebGL 等)就按整个 canvas 算。
	// html / body 只有自己有不透明背景时才算整页。返回 {w,h,r:[[l,t,r,b],...]}。
	private const string HitScript = @"(function(){
var W=innerWidth,H=innerHeight,out=[];
function tr(c){return !c||c==='transparent'||/rgba\([^)]*,\s*0\)$/.test(c);}
function add(l,t,r,b){l=Math.max(0,l);t=Math.max(0,t);r=Math.min(W,r);b=Math.min(H,b);if(r-l>=1&&b-t>=1)out.push([l,t,r,b]);}
function vis(e,cs){if(cs.visibility==='hidden'||cs.display==='none')return false;if(e.checkVisibility){try{return e.checkVisibility({opacityProperty:true,visibilityProperty:true});}catch(x){}}return parseFloat(cs.opacity)!==0;}
function canvasBox(c,q){try{var s=4,w=Math.max(1,Math.ceil(q.width/s)),h=Math.max(1,Math.ceil(q.height/s));var o=document.createElement('canvas');o.width=w;o.height=h;var x=o.getContext('2d');x.drawImage(c,0,0,w,h);var d=x.getImageData(0,0,w,h).data;var l=w,t=h,r=-1,b=-1;for(var y=0;y<h;y++)for(var i=0;i<w;i++){if(d[(y*w+i)*4+3]>8){if(i<l)l=i;if(i>r)r=i;if(y<t)t=y;if(y>b)b=y;}}if(r<0)return null;var kx=q.width/w,ky=q.height/h;return [q.left+l*kx,q.top+t*ky,q.left+(r+1)*kx,q.top+(b+1)*ky];}catch(e){return null;}}
var de=document.documentElement,bd=document.body;
for(var k=0;k<2;k++){var e=k?bd:de;if(!e)continue;var cs=getComputedStyle(e);if(!tr(cs.backgroundColor)||cs.backgroundImage!=='none'){return {w:W,h:H,r:[[0,0,W,H]]};}}
var all=document.querySelectorAll('body *');
for(var n=0;n<all.length;n++){var e=all[n];var q=e.getBoundingClientRect();if(q.width<1||q.height<1)continue;if(q.right<=0||q.bottom<=0||q.left>=W||q.top>=H)continue;var cs=getComputedStyle(e);if(!vis(e,cs))continue;var t=e.tagName.toUpperCase();
if(t==='CANVAS'){var bx=canvasBox(e,q);if(bx)add(bx[0],bx[1],bx[2],bx[3]);else add(q.left,q.top,q.right,q.bottom);continue;}
if(/^(IMG|VIDEO|SVG|IFRAME|BUTTON|INPUT|TEXTAREA|SELECT|OBJECT|EMBED|PICTURE)$/.test(t)){add(q.left,q.top,q.right,q.bottom);continue;}
if(e.ownerSVGElement)continue;
if(!tr(cs.backgroundColor)||cs.backgroundImage!=='none'||(parseFloat(cs.borderTopWidth)>0&&!tr(cs.borderTopColor))||(parseFloat(cs.borderLeftWidth)>0&&!tr(cs.borderLeftColor))){add(q.left,q.top,q.right,q.bottom);}
for(var c=e.firstChild;c;c=c.nextSibling){if(c.nodeType===3&&c.textContent.trim()){var rg=document.createRange();rg.selectNodeContents(c);var rs=rg.getClientRects();for(var j=0;j<rs.length;j++)add(rs[j].left,rs[j].top,rs[j].right,rs[j].bottom);}}}
return {w:W,h:H,r:out};})()";

	private const double HitPad = 6.0;

	private async void UpdateHitMask()
	{
		if (_maskBusy || _closing || !base.IsVisible)
		{
			return;
		}
		IntPtr hwnd = new WindowInteropHelper(this).Handle;
		if (hwnd == IntPtr.Zero)
		{
			return;
		}
		if (_clickThrough)
		{
			// 整窗穿透模式下不需要区域
			SetMask(hwnd, null, "");
			return;
		}
		// 拖动桌宠时(左键按着)不改区域,免得拖到一半鼠标掉到主窗口上
		if ((GetAsyncKeyState(0x01) & 0x8000) != 0)
		{
			return;
		}
		_maskBusy = true;
		try
		{
			string? json = await View.EvalAsync(HitScript);
			if (_closing || string.IsNullOrEmpty(json) || json == "null")
			{
				SetMask(hwnd, null, "");
				return;
			}
			PresentationSource? ps = PresentationSource.FromVisual(this);
			double sx = ps?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
			double sy = ps?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
			int ww = (int)Math.Round(base.ActualWidth * sx);
			int wh = (int)Math.Round(base.ActualHeight * sy);
			List<int[]> rects = new List<int[]>();
			System.Text.StringBuilder key = new System.Text.StringBuilder();
			using (JsonDocument doc = JsonDocument.Parse(json))
			{
				JsonElement root = doc.RootElement;
				if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("r", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
				{
					SetMask(hwnd, null, "");
					return;
				}
				double cw = root.TryGetProperty("w", out JsonElement we) && we.ValueKind == JsonValueKind.Number ? we.GetDouble() : 0.0;
				double chh = root.TryGetProperty("h", out JsonElement he) && he.ValueKind == JsonValueKind.Number ? he.GetDouble() : 0.0;
				if (cw <= 0.0 || chh <= 0.0 || ww <= 0 || wh <= 0)
				{
					SetMask(hwnd, null, "");
					return;
				}
				double kx = ww / cw;
				double ky = wh / chh;
				foreach (JsonElement r in arr.EnumerateArray())
				{
					if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() < 4)
					{
						continue;
					}
					int l = Math.Max(0, (int)Math.Floor((r[0].GetDouble() - HitPad) * kx));
					int t = Math.Max(0, (int)Math.Floor((r[1].GetDouble() - HitPad) * ky));
					int rr = Math.Min(ww, (int)Math.Ceiling((r[2].GetDouble() + HitPad) * kx));
					int b = Math.Min(wh, (int)Math.Ceiling((r[3].GetDouble() + HitPad) * ky));
					if (rr > l && b > t)
					{
						rects.Add(new int[4] { l, t, rr, b });
						key.Append(l).Append(',').Append(t).Append(',').Append(rr).Append(',').Append(b).Append(' ');
					}
				}
			}
			if (rects.Count == 0)
			{
				// 页面里什么都没画(还没加载完 / 浮层暂时空着):整窗都放行
				rects.Add(new int[4] { 0, 0, 0, 0 });
				key.Append("empty");
			}
			SetMask(hwnd, rects, ww + "x" + wh + ";" + key);
		}
		catch
		{
			SetMask(hwnd, null, "");
		}
		finally
		{
			_maskBusy = false;
		}
	}

	private void SetMask(IntPtr hwnd, List<int[]>? rects, string key)
	{
		if (key == _maskKey)
		{
			return;
		}
		_maskKey = key;
		try
		{
			if (rects == null || rects.Count == 0)
			{
				SetWindowRgn(hwnd, IntPtr.Zero, true);
				return;
			}
			IntPtr rgn = CreateRectRgn(0, 0, 0, 0);
			foreach (int[] r in rects)
			{
				IntPtr part = CreateRectRgn(r[0], r[1], r[2], r[3]);
				CombineRgn(rgn, rgn, part, RGN_OR);
				DeleteObject(part);
			}
			// 成功后区域归系统所有,不能再 DeleteObject
			if (SetWindowRgn(hwnd, rgn, true) == 0)
			{
				DeleteObject(rgn);
			}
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
			ex = (_clickThrough ? (ex | WS_EX_TRANSPARENT | WS_EX_LAYERED) : (ex & ~WS_EX_TRANSPARENT & ~WS_EX_LAYERED));
			SetWindowLong32(hwnd, GWL_EXSTYLE, ex);
			if (_clickThrough)
			{
				SetLayeredWindowAttributes(hwnd, 0u, byte.MaxValue, LWA_ALPHA);
			}
		}
		catch
		{
		}
	}

	public bool IsClosed => _closing;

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
