using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using TipCL.Models;
using TipCL.Services;

namespace TipCL.Pages;

// 启动屏 v2：左对齐大实例标题 + 小标签 +「启动游戏」/配置/联机 + 底部新闻卡；有截图时以最新截图作背景。
// 旧卡片画布（DashHost/DashLayout）不再挂可视树，字段与数据逻辑全部保留。
// WP-U3：背景层与英雄区固定不动；新闻卡及以下的内容区交给 BlockHost（新闻默认可见，任务/时长/便签/日志默认收起）。
public sealed partial class LaunchPage : PageBase
{
	private readonly ComboBox _inst = Ui.Combo();

	private readonly ComboBox _ver = Ui.Combo();

	private readonly ComboBox _acc = Ui.Combo();

	private readonly ComboBox _java = Ui.Combo();

	private readonly TextBox _user = Ui.Input("Player");

	private readonly TextBox _server = Ui.Input(I18n.L("直连服务器 ip:port（可空）"));

	private readonly TextBox _wBox = Ui.Input("854", "", 74.0);

	private readonly TextBox _hBox = Ui.Input("480", "", 74.0);

	private readonly Slider _mem = Ui.Sld(1024.0, 32768.0, 4096.0, 256.0);

	private readonly TextBlock _memLbl = Ui.Txt("4096 MB", 12.0, bold: true);

	private readonly Button _launchBtn = Ui.Btn(I18n.L("启动游戏"), BtnKind.Primary, null, "\ue768");

	private readonly Button _stopBtn = Ui.Btn(I18n.L("停止"), BtnKind.Danger, null, "\ue71a");

	private readonly ProgressBar _prog = Ui.Prog();

	private readonly TextBlock _status = Ui.Small(I18n.L("就绪"));

	private int _progGen;

	private readonly TextBox _log = Ui.LogBox();

	private readonly TextBlock _bTitle = new TextBlock
	{
		FontSize = 17.0,
		FontWeight = FontWeights.SemiBold
	};

	private readonly TextBlock _bSub = new TextBlock
	{
		FontSize = 12.0,
		Opacity = 0.82
	};

	private readonly SPanel _newsHost = Ui.V(6.0);

	private readonly SPanel _taskHost = Ui.V(6.0);

	private readonly TextBlock _playTotal = new TextBlock
	{
		FontSize = 20.0,
		FontWeight = FontWeights.SemiBold
	};

	private readonly TextBox _notes = Ui.Multi(I18n.L("随手记点什么…"));

	private readonly DashHost _dash = new DashHost();

	private readonly List<string> _logLines = new List<string>();

	private List<JavaOption> _javaOpts = new List<JavaOption>();

	private List<InstanceInfo> _instances = new List<InstanceInfo>();

	private string? _taskId;

	// 「启动」正在走预检 / 登录闸门 / 多开询问的那一段(此时按钮还没禁用)。
	// 没有这个标记时,双击「启动」会并发跑两次 LaunchAsync,后端起两个 launch_game 任务,
	// 而 _taskId 只记得后一个 —— 前一个既停不掉也不会回填状态,表现为「点停止没反应 / 起了两个游戏」。
	private bool _launching;

	private string? _loginTask;

	private bool _syncing;

	private bool _crashShown;

	private TextBlock? _loginHint;

	private TextBlock? _loginCode;

	private string _loginUri = "";

	private Dlg.Layer? _loginLayer;

	private string? _preferredInstance;

	private string? _preferredVersion;

	private readonly DispatcherTimer _memSaveTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromMilliseconds(650.0)
	};

	private bool _layoutLoaded;

	// —— 启动屏 UI（v2：左对齐 + 截图背景；配色随有无截图在 ApplyHeroTone 切换） ——
	private readonly TextBlock _kickerText = new TextBlock
	{
		FontSize = 12.5,
		MaxWidth = 560.0,
		TextTrimming = TextTrimming.CharacterEllipsis,
		VerticalAlignment = VerticalAlignment.Center
	};

	private readonly TextBlock _heroTitle = new TextBlock
	{
		FontSize = 34.0,
		FontWeight = FontWeights.ExtraBold,
		MaxWidth = 620.0,
		TextTrimming = TextTrimming.CharacterEllipsis
	};

	// 主操作行外壳：运行中隐藏、显示同尺寸「停止」，保证该行始终只有一个 48 高主按钮
	private Border? _launchShell;

	private readonly TextBlock _newsTicker = new TextBlock
	{
		FontSize = 12.5,
		MaxWidth = 520.0,
		TextTrimming = TextTrimming.CharacterEllipsis,
		VerticalAlignment = VerticalAlignment.Center
	};

	private readonly Border _stopShell = new Border
	{
		CornerRadius = new CornerRadius(12.0),
		Height = 48.0,
		Padding = new Thickness(26.0, 0.0, 26.0, 0.0),
		Visibility = Visibility.Collapsed
	};

	private FrameworkElement? _configBody;

	// 48×48 启动配置图标钮（配置浮层锚点）
	private Border? _configPill;

	private SPanel? _titleRow;

	private SPanel? _hero;

	private Popup? _configPopup;

	private Popup? _switchPopup;

	private Popup? _newsPopup;

	private StackPanel? _switchList;

	private TextBox? _switchSearch;

	private readonly Image _bgImage = new Image
	{
		Stretch = Stretch.UniformToFill,
		IsHitTestVisible = false,
		Visibility = Visibility.Collapsed
	};

	private bool _timedWallpaperVisible;
	private readonly Grid _bgShade = new Grid
	{
		IsHitTestVisible = false,
		Visibility = Visibility.Collapsed
	};

	private readonly SPanel _chipRow = Ui.H(6.0);

	// 主按钮内嵌版本（SyncHero 填充）：细竖线分隔 + 所选版本全名
	private readonly Border _goSep = new Border { Width = 1.0, Height = 20.0, Opacity = 0.45, Margin = new Thickness(2.0, 0.0, 2.0, 0.0) };
	private readonly TextBlock _goVer = Ui.Txt("").VCenter();

	// 主区域自适应(HeroFit):按钮行 / 联机钮 / 最近一次排版给主区域的宽度
	private WrapPanel? _launchRow;

	private Border? _netPill;

	private double _heroFitW = double.NaN;

	// 随背景切换配色的半透明块（配置钮 / 联机钮 / 新闻卡）
	private readonly List<Border> _glass = new List<Border>();

	private Border? _newsCard;
	private TipCL.Presentation.DesktopSlot _newsSlot = null!;
	private int _newsGeneration;

	// R36/AI6 启动页:整页可自定义 —— 主区域(英雄区)也是组件区里的一项;排版 / 编辑态 / 组件库见 LaunchPage.Zone.cs。
	// 这里留给外部订阅者一个统一出口(编辑态切换,例如设置 → 布局的页面卡片)。
	private void OnLayoutEditingChanged(bool editing)
	{
		ZoneEditingChanged?.Invoke(editing);
	}

	public event Action<bool>? ZoneEditingChanged;

	private readonly System.Windows.Media.Effects.DropShadowEffect _launchGlow = new System.Windows.Media.Effects.DropShadowEffect
	{
		BlurRadius = 20.0,
		ShadowDepth = 6.0,
		Direction = 270.0
	};

	private readonly System.Windows.Media.Effects.DropShadowEffect _titleShadow = new System.Windows.Media.Effects.DropShadowEffect
	{
		BlurRadius = 12.0,
		ShadowDepth = 2.0,
		Direction = 270.0,
		Opacity = 0.3
	};

	private bool _onImage;

	private string _bgKey = "";

	private int _bgGen;

	// 嵌入 hero.jpg（启动页默认背景）只解码一次（两版通用）
	private static System.Windows.Media.Imaging.BitmapSource? _heroCache;

#if IMMERSIVE || PREMIUM
	// _immersive = 当前处于标题栏沉浸态（背景已搬进 WallHost）；compact 无沉浸代码
	private bool _immersive;
#endif

	private int _modCount = -1;

	private string _modKey = "";
	public override string Title => I18n.L("启动");

	private async void HideProgressSoon(int delayMs)
	{
		int gen = _progGen;
		if (delayMs > 0)
		{
			await Task.Delay(delayMs);
		}
		if (gen == _progGen)
		{
			_prog.Visibility = Visibility.Collapsed;
		}
	}

	public LaunchPage()
	{
		_bTitle.SetResourceReference(TextBlock.ForegroundProperty, "B.Ink");
		_bSub.SetResourceReference(TextBlock.ForegroundProperty, "B.InkMuted");
		_stopBtn.IsEnabled = false;
		_launchBtn.Click += delegate
		{
			PageBase.Run(LaunchAsync, I18n.L("启动失败"));
		};
		_stopBtn.Click += delegate
		{
			PageBase.Run(StopAsync);
		};
		_inst.SelectionChanged += delegate
		{
			if (!_syncing)
			{
				PageBase.Run(OnInstanceChanged);
			}
		};
		_ver.SelectionChanged += delegate
		{
			if (!_syncing)
			{
				SyncBanner();
			}
		};
		_java.SelectionChanged += delegate
		{
			if (!_syncing)
			{
				PageBase.Run(SaveJavaAsync);
			}
		};
		_mem.ValueChanged += delegate(object _, RoutedPropertyChangedEventArgs<double> e)
		{
			_memLbl.Text = $"{(int)e.NewValue} MB";
			SyncHero();
			if (!_syncing)
			{
				_memSaveTimer.Stop();
				_memSaveTimer.Start();
			}
		};
		_memSaveTimer.Tick += delegate
		{
			_memSaveTimer.Stop();
			if (!_syncing)
			{
				PageBase.Run(SaveDisplayPrefsAsync);
			}
		};
		_wBox.LostFocus += delegate
		{
			if (!_syncing)
			{
				PageBase.Run(SaveDisplayPrefsAsync);
			}
		};
		_hBox.LostFocus += delegate
		{
			if (!_syncing)
			{
				PageBase.Run(SaveDisplayPrefsAsync);
			}
		};
		_notes.LostFocus += delegate
		{
			if (PageBase.Win != null)
			{
				PageBase.Win.Prefs.Notes = _notes.Text;
				PageBase.Win.SaveUiPrefs();
			}
		};
		BuildHero();
	}

	// ————— 启动屏布局（v2） —————

	internal static SolidColorBrush White(byte alpha)
	{
		SolidColorBrush b = new SolidColorBrush(Color.FromArgb(alpha, byte.MaxValue, byte.MaxValue, byte.MaxValue));
		b.Freeze();
		return b;
	}

	internal static readonly SolidColorBrush W100 = White(byte.MaxValue);

	internal static readonly SolidColorBrush W80 = White(204);

	internal static readonly SolidColorBrush W14 = White(36);

	private static readonly SolidColorBrush W22 = White(56);

	// 截图遮罩：rgba(10,14,22,a) 线性渐变；stops 依次为 alpha, offset
	private static Rectangle Shade(Point from, Point to, params double[] stops)
	{
		LinearGradientBrush g = new LinearGradientBrush
		{
			StartPoint = from,
			EndPoint = to
		};
		for (int i = 0; i + 1 < stops.Length; i += 2)
		{
			g.GradientStops.Add(new GradientStop(Color.FromArgb((byte)stops[i], 10, 14, 22), stops[i + 1]));
		}
		g.Freeze();
		return new Rectangle
		{
			Fill = g,
			IsHitTestVisible = false
		};
	}

	private void BuildHero()
	{
		// —— 背景层：截图（异步）+ 左→右深色渐变 + 底部渐变（数值同 launch2.html .sh）——
		_bgShade.Children.Add(Shade(new Point(0.0, 0.5), new Point(1.0, 0.5), 199.0, 0.0, 115.0, 0.42, 0.0, 0.75));
		_bgShade.Children.Add(Shade(new Point(0.5, 1.0), new Point(0.5, 0.0), 140.0, 0.0, 0.0, 0.35));
		// —— 状态行：绿点 就绪 · 游戏目录 ——
		_prog.Height = 4.0;
		_prog.Width = 320.0;
		_prog.SetResourceReference(Control.ForegroundProperty, "B.Accent");
		_prog.Opacity = 0.92;
		_prog.Visibility = Visibility.Collapsed;
		Ellipse dot = new Ellipse
		{
			Width = 7.0,
			Height = 7.0,
			VerticalAlignment = VerticalAlignment.Center
		};
		dot.SetResourceReference(Shape.FillProperty, "B.Ok");
		// 效果图 .dot:7px 绿点 + 8px 同色光晕
		dot.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8.0, ShadowDepth = 0.0, Opacity = 1.0, Color = Color.FromRgb(0x4A, 0xDE, 0x80) };
		_kickerText.FontSize = 12.0;
		SPanel kicker = Ui.H(8.0, dot, _kickerText);
		// —— 大标题(.t):34 号 800、上 4 下 2;实例名 + 20px 下拉箭头(70%),点击打开原有实例切换浮层 ——
		FrameworkElement chevron = ZIcon(IcoChevron, 20.0);
		chevron.Opacity = 0.7;
		_titleRow = Ui.H(10.0, _heroTitle.VCenter(), chevron);
		_titleRow.Cursor = Cursors.Hand;
		_titleRow.Background = Brushes.Transparent;
		_titleRow.HorizontalAlignment = HorizontalAlignment.Left;
		_titleRow.Margin = new Thickness(0.0, 4.0, 0.0, 2.0);
		HomeCardHold.LaunchKey(_titleRow, OpenSwitchPopup);
		_titleRow.MouseLeftButtonUp += delegate
		{
			OpenSwitchPopup();
		};
		// —— 小标签行(.chips:上 10 下 24、间距 6;Java / 内存 / 模组数,SyncHero 填充)——
		_chipRow.Margin = new Thickness(0.0, 10.0, 0.0, 24.0);
		_configBody = (FrameworkElement)BuildConfig();
		// MaxHeight 由 MakePopup 统一绑窗口百分比，不再写死
		// —— 按钮行(.row 间距 10):.go 48 高、圆角 12、左右 28、15 号 800、主色柔光;模板圆角固定，故用外壳 Border 提供圆角 ——
		_launchBtn.Style = Ui.S("Btn.Ghost");
		_launchBtn.Padding = new Thickness(0.0);
		_launchBtn.FontSize = 15.0;
		_launchBtn.SetResourceReference(Control.ForegroundProperty, "B.OnAccentStrong");
		TextBlock goText = Ui.Txt(I18n.L("启动游戏"), 15.0).VCenter();
		goText.FontWeight = FontWeights.ExtraBold;
		_goVer.FontSize = 13.0;
		_goVer.Opacity = 0.85;
		_goVer.Visibility = _goSep.Visibility = Visibility.Collapsed;
		_goSep.SetResourceReference(Border.BackgroundProperty, "B.OnAccentStrong");
		FrameworkElement play = ZIcon(null, 18.0, IcoPlay);
		play.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty, new Binding("Foreground") { Source = _launchBtn });
		_launchBtn.Content = Ui.H(10.0, play, goText, _goSep, _goVer);
		_launchShell = new Border
		{
			CornerRadius = new CornerRadius(12.0),
			Height = 48.0,
			Padding = new Thickness(28.0, 0.0, 28.0, 0.0),
			Child = _launchBtn,
			Effect = _launchGlow
		};
		_launchShell.SetResourceReference(Border.BackgroundProperty, "B.AccentStrong");
		Motion.HoverLift(_launchShell, 1.02, 1.0, 8.0);
		_stopBtn.Style = Ui.S("Btn.Ghost");
		_stopBtn.Padding = new Thickness(0.0);
		_stopBtn.Content = Ui.H(8.0, Ui.Glyph("\ue71a", 15.0), Ui.Txt(I18n.L("停止"), 15.0, bold: true));
		_stopShell.Child = _stopBtn;
		_stopShell.SetResourceReference(Border.BackgroundProperty, "B.DangerSoft");
		_stopBtn.SetResourceReference(Control.ForegroundProperty, "B.Danger");
		// .gl.sq:48×48 启动配置(滑杆图标 18);.gl:48 高、左右 16、13 号 700、wifi 图标 17
		_configPill = GlassIconButton(ZIcon(IcoSliders, 18.0), null, OpenConfigPopup);
		_configPill.ToolTip = I18n.L("启动配置");
		// 联机入口（原「更多」抽屉里的联机）：进入现有联机页
		Border net = GlassIconButton(ZIcon(IcoWifi, 17.0, IcoWifiDot), I18n.L("联机"), delegate
		{
			PageBase.Win?.Navigate("multiplayer");
		});
		_netPill = net;
		// PLUGIN-UI-EXT：启动按钮旁挂载点（launch.actions）；没有插件按钮时自身 Collapsed，HeroFit 不计宽
		TipCL.Pages.Plugins.PluginSlotHost launchSlot = new TipCL.Pages.Plugins.PluginSlotHost(TipCL.Pages.Plugins.PluginSlotHost.LaunchActions, () => new Dictionary<string, object?> { ["instance"] = _inst.SelectedItem?.ToString() ?? "", ["version"] = _ver.SelectedItem?.ToString() ?? "" }).VCenter();
		// 按钮行改 WrapPanel:主区域卡片比按钮行窄时先由 HeroFit 逐级收窄(联机只留图标 → 版本名省略 → 隐藏版本名),
		// 还放不下就折到第二行,不再溢出到右侧组件卡片底下(需求 1:启动界面重叠)
		WrapPanel launchRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0.0, 0.0, 0.0, -10.0) };
		foreach (FrameworkElement el in new FrameworkElement[5] { _launchShell, _stopShell, _configPill, net, launchSlot })
		{
			el.Margin = new Thickness(0.0, 0.0, 10.0, 10.0);
			launchRow.Children.Add(el);
		}
		_launchRow = launchRow;
		// 进度行：空闲（无进度且状态为「就绪」）时与顶部状态重复，收起
		SPanel statusRow = Ui.H(10.0, _prog.VCenter(), _status.VCenter());
		statusRow.Margin = new Thickness(0.0, 14.0, 0.0, 0.0);
		EventHandler syncStatus = delegate
		{
			bool idle = _prog.Visibility != Visibility.Visible && (string.IsNullOrEmpty(_status.Text) || _status.Text == I18n.L("就绪"));
			statusRow.Visibility = (idle ? Visibility.Collapsed : Visibility.Visible);
		};
		System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(_status, syncStatus);
		System.ComponentModel.DependencyPropertyDescriptor.FromProperty(UIElement.VisibilityProperty, typeof(UIElement)).AddValueChanged(_prog, syncStatus);
		syncStatus(null, EventArgs.Empty);
		// 主区域(英雄区)也是组件区里的一项(LaunchZone.HeroType):内容 / 事件原样复用,
		// 位置 / 尺寸 / 显示与否由组件区排版决定;进可视树的第一站还是页面根,加载后由 ZoneFill 搬进它的卡片
		_hero = Ui.V(0.0, kicker, _titleRow, _chipRow, launchRow, statusRow);
		TipCL.Presentation.SimpleLayoutHost.Bind(_hero, "home.hero", kicker, _titleRow, _chipRow, launchRow, statusRow);
		_hero.HorizontalAlignment = HorizontalAlignment.Left;
		_hero.VerticalAlignment = VerticalAlignment.Center;
		_hero.Margin = new Thickness(0.0);
		// —— 左下新闻条(.news):左 56 下 20、上下 8 左 8 右 14、圆角 12、12% 白底 18% 描边、12 号、最宽 440 ——
		Border tag = new Border
		{
			CornerRadius = new CornerRadius(8.0),
			Padding = new Thickness(8.0, 1.0, 8.0, 1.0),
			VerticalAlignment = VerticalAlignment.Center,
			Child = Ui.Txt(I18n.L("新闻"), 12.0, bold: true, "B.OnAccent")
		};
		tag.SetResourceReference(Border.BackgroundProperty, "B.Accent");
		FrameworkElement arrow = ZIcon(IcoArrow, 12.0);
		_newsTicker.FontSize = 12.0;
		_newsTicker.MaxWidth = 360.0;
		_newsCard = new Border
		{
			CornerRadius = new CornerRadius(12.0),
			BorderThickness = new Thickness(1.0),
			Padding = new Thickness(8.0, 8.0, 14.0, 8.0),
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(56.0, 0.0, 0.0, 20.0),
			MaxWidth = 440.0,
			Cursor = Cursors.Hand,
			Child = Ui.H(10.0, tag, _newsTicker, arrow)
		};
		ZGlass(_newsCard, 31, 46, 46);
		_newsSlot = TipCL.Presentation.DesktopSlot.News(_newsCard, LoadNewsAsync);
		_newsCard.MouseLeftButtonUp += delegate
		{
			if (_newsSlot.IsOriginal) OpenNewsPopup();
		};
		// —— 根布局:背景层铺满;主区域 / 新闻条 / 组件区 / AI 都是固定层(效果图 .win 里的绝对定位)——
		// 旧版的 BlockHost("launch")(新闻 / 任务 / 时长 / 便签 / 日志一排排大卡片)整个去掉:
		// 这些内容都映射成组件区里的组件(LaunchZone.FromLegacy 读时推导),主区域不再被压扁。
		Grid root = new Grid();
		root.ClipToBounds = true;
		root.Background = Brushes.Transparent; // 没截图时英雄区空白处也要能接到右键
		root.Children.Add(_bgImage);
		root.Children.Add(TimedWallpaper.Background(visible =>
		{
			if (visible == _timedWallpaperVisible) return;
			_timedWallpaperVisible = visible;
			if (IsLoaded) ApplyHeroTone(_bgImage.Source != null);
		}));
		root.Children.Add(_bgShade);
		root.Children.Add(_hero);
		root.Children.Add(_newsCard);
		Panel.SetZIndex(_newsCard, 3);
		BuildZone(root);
		base.Content = root;
		ApplyHeroTone(onImage: false);
		SyncHero();
	}

	// 半透明按钮(.gl:48 高、圆角 12、14% 白底 22% 描边、左右 16、13 号 700);label 为 null 即 48×48(.gl.sq)
	private Border GlassIconButton(FrameworkElement icon, string? label, Action click)
	{
		icon.HorizontalAlignment = HorizontalAlignment.Center;
		Border b = new Border
		{
			Height = 48.0,
			MinWidth = 48.0,
			CornerRadius = new CornerRadius(12.0),
			BorderThickness = new Thickness(1.0),
			Padding = ((label == null) ? new Thickness(0.0) : new Thickness(16.0, 0.0, 16.0, 0.0)),
			Cursor = Cursors.Hand,
			Child = ((label == null) ? icon : (UIElement)Ui.H(8.0, icon, Ui.Txt(label, 13.0, bold: true).VCenter()))
		};
		Glass(b);
		HomeCardHold.LaunchKey(b, click);
		b.MouseLeftButtonUp += delegate
		{
			click();
		};
		return b;
	}

	private static bool IsInside(DependencyObject node, DependencyObject ancestor)
	{
		for (DependencyObject? cur = node; cur != null; cur = (cur is Visual || cur is System.Windows.Media.Media3D.Visual3D) ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
		{
			if (ReferenceEquals(cur, ancestor))
			{
				return true;
			}
		}
		return false;
	}

	private void Glass(Border b)
	{
		_glass.Add(b);
		b.MouseEnter += delegate
		{
			Tone(b, hover: true);
		};
		b.MouseLeave += delegate
		{
			Tone(b, hover: false);
		};
	}

	// 有截图：白字 + 半透明白块；无截图：主题纸色块 + 主题字色（随主题资源自动切换）
	private void Tone(Border b, bool hover)
	{
		if (_onImage)
		{
			b.Background = (hover ? W22 : W14);
			b.BorderBrush = W22;
			b.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, W100);
		}
		else
		{
			b.SetResourceReference(Border.BackgroundProperty, hover ? "B.Hover" : "B.Paper");
			b.SetResourceReference(Border.BorderBrushProperty, "B.Line");
			b.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "B.Ink");
		}
	}

	private System.Windows.Threading.DispatcherTimer? _shadowTimer;

	// 标题的 DropShadowEffect 在切页淡入(整页 Opacity 动画)期间挂上去,WPF 会把它画进一块中间位图,
	// 在亚克力 / 分层窗口上这块位图的透明区第一帧是黑的 → 标题后面闪一个黑框。
	// 改成等淡入结束(~350ms)后再挂阴影;离开页面时先摘掉。
	private void ScheduleTitleShadow()
	{
		_heroTitle.Effect = null;
		if (_shadowTimer == null)
		{
			_shadowTimer = new System.Windows.Threading.DispatcherTimer
			{
				Interval = TimeSpan.FromMilliseconds(350.0)
			};
			_shadowTimer.Tick += delegate
			{
				_shadowTimer.Stop();
				if (_onImage)
				{
					_heroTitle.Effect = _titleShadow;
				}
			};
		}
		_shadowTimer.Stop();
		_shadowTimer.Start();
	}

	private void ApplyHeroTone(bool onImage)
	{
		Visibility v = (onImage && !_timedWallpaperVisible ? Visibility.Visible : Visibility.Collapsed);
		onImage |= _timedWallpaperVisible;
		_onImage = onImage;
		_bgImage.Visibility = v;
		// 壁纸下可读性（需求 1.2 审计）：用户设了壁纸时主区文字原来走深色（B.Ink）直接压在壁纸上，
		// 浅色/花哨壁纸下看不清。现在有壁纸也按「在图上」处理：白字 + 标题阴影 + 左侧/底部渐变遮罩。
		// 只影响文字和遮罩；截图背景 / 沉浸标题栏仍只看 onImage。
		bool lightText = onImage || Wallpaper.Active;
		_bgShade.Visibility = (lightText ? Visibility.Visible : Visibility.Collapsed);
		if (lightText)
		{
			_hero?.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, W100);
			_kickerText.Foreground = W80;
			_status.Foreground = W80;
			ScheduleTitleShadow();
		}
		else
		{
			_hero?.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "B.Ink");
			_kickerText.SetResourceReference(TextBlock.ForegroundProperty, "B.InkMuted");
			_status.SetResourceReference(TextBlock.ForegroundProperty, "B.InkMuted");
			_heroTitle.Effect = null;
		}
		foreach (Border b in _glass)
		{
			Tone(b, hover: false);
		}
		foreach (UIElement c in _chipRow.Children)
		{
			if (c is Border chip)
			{
				Tone(chip, hover: false);
			}
		}
		// 主按钮柔光取当前主题主色（OnShown 时重取，跟随主题切换）
		if (TryFindResource("B.AccentStrong") is SolidColorBrush accent)
		{
			_launchGlow.Color = accent.Color;
		}
		_launchGlow.Opacity = (onImage ? 0.45 : 0.3);
		ZoneToneAll();
#if IMMERSIVE || PREMIUM
		SyncImmersive(onImage && !_timedWallpaperVisible);
#endif
	}

#if IMMERSIVE || PREMIUM
	// —— 标题栏沉浸（IMMERSIVE 与 PREMIUM 构建都启用；compact 无此代码） ——
	// 有全幅背景（截图或 hero，且用户没设壁纸）时：把 _bgImage/_bgShade 从页面根搬到 MainWindow.WallHost
	//（RowSpan=2，位于 TopBar 之后的非命中层；排在 Wallpaper 自带元素之后，天然压在其上），PageWash 置透明，
	// TopBar 换玻璃底 + 白字（元素级资源覆盖，模拟效果图 .tb.glass）。
	// 还原路径：背景消失（截图没了 / 设了壁纸）或离开启动页（OnHidden）→ 搬回页面根、PageWash 恢复、
	// TopBar 资源字典清空即回落主题画刷。回到启动页时 OnShown→ApplyHeroTone 会自动重新进入沉浸态。
	private void SyncImmersive(bool onImage)
	{
		try
		{
			MainWindow? win = PageBase.Win;
			bool want = onImage && win != null && !Wallpaper.Active && _bgImage.Source != null;
			if (want == _immersive)
			{
				return;
			}
			_immersive = want;
			Grid root = (Grid)base.Content;
			if (want)
			{
				// 先从两个可能的父容器都摘一遍（Remove 对非子元素是无害空操作），避免“已有逻辑父级”异常
				root.Children.Remove(_bgImage);
				root.Children.Remove(_bgShade);
				win.WallHost.Children.Remove(_bgImage);
				win.WallHost.Children.Remove(_bgShade);
				win.WallHost.Children.Add(_bgImage);
				win.WallHost.Children.Add(_bgShade);
				win.PageWash.Opacity = 0.0;
				GlassTopBar(win.TopBar, on: true);
			}
			else
			{
				win.WallHost.Children.Remove(_bgImage);
				win.WallHost.Children.Remove(_bgShade);
				root.Children.Remove(_bgImage);
				root.Children.Remove(_bgShade);
				root.Children.Insert(0, _bgImage);
				root.Children.Insert(2, _bgShade); // Timed wallpaper is between the screenshot and shade.
				win.PageWash.Opacity = 1.0;
				GlassTopBar(win.TopBar, on: false);
			}
		}
		catch
		{
			// 沉浸只是观感增强：任何异常都放弃沉浸（元素加回页面根由下次调用兜底，Remove 对非子元素是无害空操作）
			_immersive = false;
		}
	}

	// 效果图 .tb.glass：低透明度深色底 + 白系文字（scrim 与 _bgShade 同色系 rgba(10,14,22,·)）。
	// 用元素级 ResourceDictionary 覆盖，不碰样式与 Palette；还原 = 清空字典，DynamicResource 全部回落主题值。
	// 页签下划线 B.Accent 保持主题色（刻意偏离效果图的白色，跟随用户主题）。
	// 另对 TopBar 设 TextElement.Foreground 附加属性（Inherits）：资源字典覆盖管不住「属性继承值」——
	// 「TipCL」标题继承的是 Window 解析好的 B.Ink 画刷（浅色主题下是深色），只有让最近祖先（TopBar）
	// 自己带 Foreground 值才能盖过它；ClearValue 后回落 Window 的继承链。
	private static void GlassTopBar(Border bar, bool on)
	{
		if (!on)
		{
			bar.Resources = new ResourceDictionary();
			bar.ClearValue(System.Windows.Documents.TextElement.ForegroundProperty);
			return;
		}
		ResourceDictionary rd = new ResourceDictionary();
		rd["B.TitleBar"] = Sc(46, 10, 14, 22);
		rd["B.TitleBarLine"] = Sc(46, 255, 255, 255);
		// 标题栏 AI 玻璃药丸（MainWindow AiBtn）：沉浸下跟随 .tb.glass 深色 scrim，白字才可读
		rd["B.GlassStrong"] = Sc(56, 10, 14, 22);
		rd["B.GlassBorder"] = Sc(46, 255, 255, 255);
		rd["B.Ink"] = Brushes.White;
		rd["B.InkMuted"] = Sc(191, 255, 255, 255);
		rd["B.InkSoft"] = Sc(217, 255, 255, 255);
		rd["B.CaptionInk"] = Sc(230, 255, 255, 255);
		rd["B.TitleSep"] = Sc(64, 255, 255, 255);
		bar.Resources = rd;
		bar.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, Brushes.White);
	}

	private static SolidColorBrush Sc(byte a, byte r, byte g, byte b)
	{
		SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
		brush.Freeze();
		return brush;
	}
#endif

	private Border Chip(string text)
	{
		Border chip = new Border
		{
			CornerRadius = new CornerRadius(8.0),
			BorderThickness = new Thickness(1.0),
			Padding = new Thickness(10.0, 3.0, 10.0, 4.0),
			Child = Ui.Txt(text, 12.0)
		};
		Tone(chip, hover: false);
		return chip;
	}

	// 背景：当前实例目录（含版本隔离目录）screenshots 最新一张；同一张不重复解码；任何失败回退渐变底
	private async void RefreshBackground()
	{
		int gen = ++_bgGen;
		try
		{
			string instance = _inst.Str();
			string version = _ver.Str();
			string root = _instances.FirstOrDefault((InstanceInfo x) => x.Name == instance)?.Path ?? "";
			string skip = _bgKey;
			// 用户在设置里自定义了壁纸时尊重其选择，不叠截图
			Tuple<string, System.Windows.Media.Imaging.BitmapSource>? shot = null;
			if (!Wallpaper.Active && root.Length > 0)
			{
				string[] dirs = new string[2]
				{
					System.IO.Path.Combine(root, "screenshots"),
					string.IsNullOrEmpty(version) ? "" : System.IO.Path.Combine(root, "versions", version, "screenshots")
				};
				shot = await Task.Run(() => LoadShot(dirs, skip));
			}
			if (gen != _bgGen || (shot != null && shot.Item2 == null))
			{
				return;
			}
			// 没有截图（且用户没设自定义壁纸）时用嵌入 hero.jpg（launch2 效果图同款全景）做默认背景，
			// 不再回退纯渐变底；截图存在时仍截图优先。换壁纸后下次刷新会走 ApplyHeroTone(false) 还原。
			// compact 只做页面内背景；premium 额外经 SyncImmersive 把背景铺到标题栏下。
			if (shot == null && !Wallpaper.Active)
			{
				System.Windows.Media.Imaging.BitmapSource? hero = await Task.Run(HeroSource);
				if (gen != _bgGen)
				{
					return;
				}
				if (hero != null)
				{
					_bgKey = "";
					_bgImage.Source = hero;
					ApplyHeroTone(onImage: true);
					return;
				}
			}
			_bgKey = shot?.Item1 ?? "";
			_bgImage.Source = shot?.Item2;
			ApplyHeroTone(shot != null);
		}
		catch
		{
			// 背景只是装饰，任何异常都不影响启动页
		}
	}

	// 线程池执行：找最新 png/jpg 截图并解码为冻结位图（OnLoad 不锁文件，不嵌任何图片进 exe）。
	// 与 skipKey 相同则只返回 key（Item2 = null，表示保持现状）；没有截图或出错返回 null。
	private static Tuple<string, System.Windows.Media.Imaging.BitmapSource>? LoadShot(string[] dirs, string skipKey)
	{
		try
		{
			FileInfo? best = null;
			foreach (string d in dirs)
			{
				if (d.Length == 0 || !Directory.Exists(d))
				{
					continue;
				}
				foreach (FileInfo f in new DirectoryInfo(d).EnumerateFiles())
				{
					string ext = f.Extension.ToLowerInvariant();
					if ((ext == ".png" || ext == ".jpg" || ext == ".jpeg") && (best == null || f.LastWriteTimeUtc > best.LastWriteTimeUtc))
					{
						best = f;
					}
				}
			}
			if (best == null)
			{
				return null;
			}
			string key = best.FullName + "|" + best.LastWriteTimeUtc.Ticks;
			if (key == skipKey)
			{
				return Tuple.Create(key, (System.Windows.Media.Imaging.BitmapSource)null);
			}
			System.Windows.Media.Imaging.BitmapImage bmp = new System.Windows.Media.Imaging.BitmapImage();
			using (FileStream fs = new FileStream(best.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
			{
				bmp.BeginInit();
				bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
				bmp.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
				bmp.DecodePixelWidth = 1600;
				bmp.StreamSource = fs;
				bmp.EndInit();
			}
			bmp.Freeze();
			return Tuple.Create(key, (System.Windows.Media.Imaging.BitmapSource)bmp);
		}
		catch
		{
			return null;
		}
	}

	// 解码嵌入 hero.jpg（pack URI，后台线程可解码，Freeze 后跨线程用），只解码一次。
	// 视觉基准 launch2.png 的背景是清晰全景，不加 BlurEffect（毛玻璃只给标题栏与半透明块）。
	private static System.Windows.Media.Imaging.BitmapSource? HeroSource()
	{
		if (_heroCache == null)
		{
			try
			{
				System.Windows.Media.Imaging.BitmapImage bmp = new System.Windows.Media.Imaging.BitmapImage();
				bmp.BeginInit();
				bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
				bmp.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
				bmp.DecodePixelWidth = 1600;
				bmp.UriSource = new Uri("pack://application:,,,/TipCL;component/PremiumAssets/hero.jpg");
				bmp.EndInit();
				bmp.Freeze();
				_heroCache = bmp;
			}
			catch
			{
				return null;
			}
		}
		return _heroCache;
	}

	// 模组数小标签：沿用实例库同源 API，同一实例/版本只查一次
	private async Task CountModsAsync(string instance, string version)
	{
		string key = instance + "|" + version;
		if (key == _modKey)
		{
			return;
		}
		_modKey = key;
		_modCount = -1;
		List<ModEntry> list = await PageBase.Api.TryCallAsync("get_installed_mod_entries", new
		{
			instance = instance,
			version = version
		}, new List<ModEntry>());
		if (key == _modKey)
		{
			_modCount = list?.Count ?? 0;
			SyncHero();
		}
	}

	// ————— 数据填充 —————

	protected override async Task LoadAsync()
	{
		if (!_layoutLoaded)
		{
			_layoutLoaded = true;
			if (PageBase.Win != null)
			{
				_notes.Text = PageBase.Win.Prefs.Notes;
			}
		}
		await FillCardData();
	}

	private async Task FillCardData()
	{
		_syncing = true;
		try
		{
			_instances = (await PageBase.Api.TryCallAsync("get_instances", null, new List<InstanceInfo>())) ?? new List<InstanceInfo>();
			_inst.Fill(_instances.Select((InstanceInfo i) => i.Name));
			string keepAcc = _acc.Str();
			var roster = await AccountGate.ReadAsync();
			var initial = roster.Initial(keepAcc.Length > 0 ? keepAcc : PageBase.Win?.Prefs.LastUser);
			_acc.Fill(roster.Names, initial ?? "");
			if (initial == null) _acc.SelectedIndex = -1;
			Dictionary<string, JsonElement> dictionary = await PageBase.Api.TryCallAsync<Dictionary<string, JsonElement>>("get_settings");
			if (dictionary != null)
			{
				if (dictionary.TryGetValue("default_memory_mb", out var value) && value.TryGetInt32(out var value2))
				{
					_mem.Value = Clamp.Of(value2, 1024, 32768);
				}
				if (dictionary.TryGetValue("default_resolution", out var value3) && value3.ValueKind == JsonValueKind.Array && value3.GetArrayLength() >= 2)
				{
					_wBox.Text = value3[0].ToString();
					_hBox.Text = value3[1].ToString();
				}
			}
			_memLbl.Text = $"{(int)_mem.Value} MB";
			if (PageBase.Win != null && !string.IsNullOrEmpty(PageBase.Win.Prefs.Notes))
			{
				_notes.Text = PageBase.Win.Prefs.Notes;
			}
			if (string.IsNullOrWhiteSpace(_user.Text))
			{
				_user.Text = PageBase.Win?.Prefs.LastUser ?? "";
			}
		}
		finally
		{
			_syncing = false;
		}
		await ReloadVersionsAsync();
		await ReloadJavaAsync(scan: false);
		_ = ReloadJavaAsync(scan: true);
		SyncBanner();
		await ApplyPreferenceAsync();
		_ = LoadNewsAsync();
		_ = LoadPlaytimeAsync();
		SyncTaskCard();
		_ = ZoneLoadDataAsync();
	}

	private async Task OnInstanceChanged()
	{
		await ReloadVersionsAsync();
		await ReloadJavaAsync(scan: false);
		SyncBanner();
		_ = ZoneLoadDataAsync();
	}

	private int _verGen;

	private async Task ReloadVersionsAsync()
	{
		string text = _inst.Str();
		if (!string.IsNullOrEmpty(text))
		{
			int gen = ++_verGen;
			List<string> list;
			try
			{
				list = await PageBase.Api.CallAsync<List<string>>("get_installed_versions", new
				{
					instance = text
				}) ?? new List<string>();
			}
			catch (BridgeCallException)
			{
				// 后端出错 ≠ 实例没有版本：保留现有列表，不误显「还没有版本」
				_launchBtn.IsEnabled = _ver.Items.Count > 0 && _taskId == null;
				return;
			}
			if (gen != _verGen || _inst.Str() != text)
			{
				return; // 过期结果丢弃：期间实例已切换或有更新的一次重载
			}
			_syncing = true;
			_ver.Fill(list);
			_syncing = false;
			_launchBtn.IsEnabled = list.Count > 0 && _taskId == null;
			if (list.Count == 0)
			{
				_status.Text = I18n.L("这个实例还没有版本，先去「下载」装一个");
			}
		}
	}

	private async Task ReloadJavaAsync(bool scan)
	{
		string inst = _inst.Str();
		if (string.IsNullOrEmpty(inst))
		{
			return;
		}
		List<JavaOption> opts = (await PageBase.Api.TryCallAsync("java_combo_options", new
		{
			instance = inst,
			scan_system = scan
		}, new List<JavaOption>())) ?? new List<JavaOption>();
		if (!(_inst.Str() != inst) && opts.Count != 0)
		{
			string keep = await PageBase.Api.TryCallAsync("java_combo_label_for", new
			{
				instance = inst,
				options = opts
			}, "自动选择");
			_syncing = true;
			_javaOpts = opts;
			_java.Fill(opts.Select((JavaOption o) => o.Label), keep);
			_syncing = false;
			SyncHero();
		}
	}

	private async Task SaveJavaAsync()
	{
		string text = _inst.Str();
		if (!string.IsNullOrEmpty(text))
		{
			// 写操作:失败必须让用户看到(原来静默吞掉 → 选了 Java 下次启动还是旧的)
			await PageBase.Api.MutateAsync("set_instance_java", new
			{
				name = text,
				java = SelectedJava()
			}, I18n.L("保存 Java 选择失败"));
		}
	}

	private async Task SaveDisplayPrefsAsync()
	{
		await PageBase.Api.MutateAsync("update_settings", new
		{
			settings = new
			{
				default_memory_mb = (int)_mem.Value,
				default_resolution = new int[2]
				{
					Int(_wBox.Text, 854),
					Int(_hBox.Text, 480)
				}
			}
		});
	}

	public void PreferInstance(string name, string? version = null)
	{
		_preferredInstance = name;
		_preferredVersion = version;
		// 必须等首次 FillCardData 完成（否则 _ver.Items 未灌入，版本偏好会被丢弃），且与飞行中的填充串行
		PageBase.Run(async delegate
		{
			await EnsureLoadedAsync();
			await ApplyPreferenceAsync();
		});
	}

	/// <summary>选中指定实例/版本后直接启动（AI 页任务卡「启动游戏」用）。</summary>
	public async Task LaunchNowAsync(string name, string? version = null, StartArgs? shortcut = null)
	{
		await EnsureLoadedAsync();
		_preferredInstance = name;
		_preferredVersion = version;
		await FillCardData();
		if (shortcut != null && (_inst.Str() != shortcut.Instance ||
			(shortcut.Version.Length > 0 && _ver.Str() != shortcut.Version)))
		{
			PageBase.Toast(I18n.L("启动失败"), I18n.L("找不到快捷方式指定的实例或版本。"), ToastKind.Warning);
			return;
		}
		await LaunchAsync(shortcut);
	}

	private async Task ApplyPreferenceAsync()
	{
		string name = _preferredInstance;
		if (string.IsNullOrEmpty(name) || _instances.All((InstanceInfo i) => i.Name != name))
		{
			return;
		}
		_preferredInstance = null;
		if (_inst.Str() != name)
		{
			_syncing = true;
			_inst.Fill(_instances.Select((InstanceInfo i) => i.Name), name);
			_syncing = false;
			await ReloadVersionsAsync();
			await ReloadJavaAsync(scan: false);
		}
		else
		{
			// 实例已选中但版本列表可能是旧的（首次填充尾部还会再刷一次），先确保包含目标版本
			await ReloadVersionsAsync();
		}
		string preferredVersion = _preferredVersion;
		if (string.IsNullOrEmpty(preferredVersion))
		{
			SyncBanner();
			return;
		}
		if (_ver.Items.Contains(preferredVersion))
		{
			_preferredVersion = null;
			_syncing = true;
			try
			{
				// 直接选中，不用自身 Items 重填（Fill 迭代活视图 + SelectedIndex=0 回落会丢选中）
				_ver.SelectedItem = preferredVersion;
			}
			finally
			{
				_syncing = false;
			}
		}
		else if (_ver.Items.Count > 0)
		{
			// 版本列表已就绪但没有目标版本（可能已被卸载）——丢弃偏好避免反复重试
			_preferredVersion = null;
		}
		// 版本列表未就绪（0 项）时保留偏好，等下一次 ApplyPreferenceAsync 再试
		SyncBanner();
	}

	/// <summary>chip 首位显示「加载器名 版本」：与后端 LOADER_TAGS 同前缀表；不匹配回落版本全名。</summary>
	private static string LoaderChip(string ver)
	{
		string low = ver.ToLowerInvariant();
		// fabric-loader-0.20.1-26.3 → Fabric 0.20.1；forge-1.20.1-47.x → Forge 1.20.1；neoforge-21.x.x → NeoForge 21.x.x
		(string prefix, string label)[] tags = new[]
		{
			("fabric-loader-", "Fabric"),
			("neoforge-", "NeoForge"),
			("optifine-", "OptiFine"),
			("liteloader-", "LiteLoader"),
			("quilt-loader-", "Quilt"),
			("forge-", "Forge"),
		};
		foreach (var (prefix, label) in tags)
		{
			if (!low.StartsWith(prefix, StringComparison.Ordinal))
			{
				continue;
			}
			string rest = ver.Substring(prefix.Length);
			int dash = rest.IndexOf('-');
			return (dash > 0 ? rest.Substring(0, dash) : rest) is string lv && lv.Length > 0 ? label + " " + lv : ver;
		}
		return ver;
	}

	private string SelectedJava()
	{
		string label = _java.Str();
		object obj = _javaOpts.FirstOrDefault((JavaOption o) => o.Label == label)?.Value;
		if (obj == null)
		{
			if (!string.IsNullOrEmpty(label))
			{
				return label;
			}
			obj = "自动选择";
		}
		return (string)obj;
	}

	private void SyncBanner()
	{
		string version = _ver.Str();
		string instance = _inst.Str();
		InstanceInfo instanceInfo = _instances.FirstOrDefault((InstanceInfo x) => x.Name == instance);
		if (instanceInfo != null && !string.IsNullOrEmpty(instanceInfo.Pack))
		{
			List<string> list = new List<string>();
			if (!string.IsNullOrEmpty(instanceInfo.PackVersion))
			{
				list.Add(instanceInfo.PackVersion);
			}
			if (!string.IsNullOrEmpty(instanceInfo.McVersion))
			{
				list.Add("Minecraft " + instanceInfo.McVersion);
			}
			list.Add(I18n.L("实例 ") + instance);
			_bTitle.Text = instanceInfo.Pack;
			_bSub.Text = string.Join(" · ", list);
		}
		else
		{
			_bTitle.Text = (string.IsNullOrEmpty(version) ? I18n.L("未选择版本") : version);
			_bSub.Text = (string.IsNullOrEmpty(version) ? I18n.L("先到「下载」安装一个版本") : I18n.L("实例 {0} · 点「启动游戏」进入世界", instance));
		}
		if (!string.IsNullOrEmpty(instance))
		{
			PageBase.Run(() => CountModsAsync(instance, version ?? ""));
		}
		SyncHero();
		RefreshBackground();
	}

	// 启动屏大标题 / 状态行 / 小标签；数据全来自现有字段，缺什么省什么
	private void SyncHero()
	{
		string instance = _inst.Str();
		InstanceInfo info = _instances.FirstOrDefault((InstanceInfo x) => x.Name == instance);
		_heroTitle.Text = (string.IsNullOrEmpty(instance) ? I18n.L("选择实例") : instance);
		string dir = info?.Path ?? "";
		_kickerText.Text = I18n.L("就绪") + (string.IsNullOrEmpty(dir) ? "" : (" · " + dir));
		// 小标签：加载器版本 / Java / 内存 / 模组数（「Java 17 (…)」「jdk1.8.0_301」→ Java 17 / Java 8）
		_chipRow.Children.Clear();
		string ver = _ver.Str();
		// 主按钮内嵌版本全名（fabric-loader-0.20.1-26.3 / 1.20.1）；小标签首位显示加载器名+版本
		_goVer.Text = ver;
		bool hasVer = !string.IsNullOrEmpty(ver);
		_goVer.Visibility = _goSep.Visibility = (hasVer ? Visibility.Visible : Visibility.Collapsed);
		if (hasVer)
		{
			// 加载器名+版本：与后端 LOADER_TAGS 同一套前缀（fabric-loader-x.y.z / forge-x / neoforge-x / optifine-x）
			_chipRow.Children.Add(Chip(LoaderChip(ver)));
		}
		string java = _java.Str();
		if (!string.IsNullOrEmpty(java))
		{
			System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(java, "(?:java|jdk|jre)\\D{0,3}(?:1\\.)?(\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
			_chipRow.Children.Add(Chip(java.StartsWith("自动", StringComparison.Ordinal) ? I18n.L("Java 自动") : (m.Success ? ("Java " + m.Groups[1].Value) : java)));
		}
		_chipRow.Children.Add(Chip($"{_mem.Value / 1024.0:0.#} GB"));
		if (_modCount > 0)
		{
			_chipRow.Children.Add(Chip(I18n.L("{0} 个模组", _modCount)));
		}
		// 版本名长度变了,按上次排版宽度重新收窄一次
		HeroFit(_heroFitW);
	}

	/// <summary>
	/// 需求 1(启动界面重叠):主区域在组件网格里只分到 (总列数 - 预留列) 的宽度,而它的内容不裁剪,
	/// 长版本名(fabric-loader-0.20.1-1.20.1)+ 配置 + 联机 会伸到右侧组件卡片底下。
	/// 这里按给定宽度逐级收窄:联机只留图标 → 版本名省略号 → 隐藏版本名;仍放不下由 WrapPanel 折行。
	/// </summary>
	private void HeroFit(double width)
	{
		if (double.IsNaN(width) || width <= 0.0 || _launchRow == null)
		{
			return;
		}
		_heroFitW = width;
		_heroTitle.TextTrimming = TextTrimming.CharacterEllipsis;
		_heroTitle.MaxWidth = Math.Max(60.0, width - 40.0);
		_kickerText.TextTrimming = TextTrimming.CharacterEllipsis;
		_kickerText.MaxWidth = Math.Max(60.0, width - 20.0);
		_goVer.TextTrimming = TextTrimming.CharacterEllipsis;
		_goVer.MaxWidth = double.PositiveInfinity;
		SetNetCompact(on: false);
		if (HeroRowNeed() <= width)
		{
			return;
		}
		SetNetCompact(on: true);
		double need = HeroRowNeed();
		if (need <= width || _goVer.Visibility != Visibility.Visible)
		{
			return;
		}
		_goVer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		double room = _goVer.DesiredSize.Width - (need - width);
		if (room >= 48.0)
		{
			_goVer.MaxWidth = room;
			_goVer.ToolTip = _goVer.Text;
			return;
		}
		// 版本名留不出 48px 就整段收起(SyncHero 每次会按有无版本重新设可见性,再回到这里)
		_goVer.Visibility = _goSep.Visibility = Visibility.Collapsed;
	}

	/// <summary>按钮行不折行时需要的宽度(各按钮自身期望宽 + 间距)。</summary>
	private double HeroRowNeed()
	{
		if (_launchRow == null)
		{
			return 0.0;
		}
		double sum = 0.0;
		int n = 0;
		foreach (UIElement el in _launchRow.Children)
		{
			if (el.Visibility == Visibility.Collapsed)
			{
				continue;
			}
			el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			sum += el.DesiredSize.Width; // 含右边距 10
			n++;
		}
		return (n > 0) ? (sum - 10.0) : 0.0;
	}

	/// <summary>联机钮紧凑态:只留 48×48 图标,文字进 ToolTip。</summary>
	private void SetNetCompact(bool on)
	{
		if (_netPill?.Child is Panel p && p.Children.Count > 1)
		{
			p.Children[1].Visibility = (on ? Visibility.Collapsed : Visibility.Visible);
			p.HorizontalAlignment = (on ? HorizontalAlignment.Center : HorizontalAlignment.Stretch);
			_netPill.Padding = (on ? new Thickness(0.0) : new Thickness(16.0, 0.0, 16.0, 0.0));
			_netPill.ToolTip = (on ? I18n.L("联机") : null);
		}
	}

	private async Task LoadNewsAsync()
	{
		int generation = ++_newsGeneration, revision = _newsSlot.Revision;
		bool Current() => generation == _newsGeneration && _newsSlot.CurrentNews(revision);
		if (!Current()) return;
		_newsHost.Children.Clear();
		_newsHost.Children.Add(Ui.Skeleton(14.0));
		_newsHost.Children.Add(Ui.Skeleton(12.0, 180.0));
		string text = await PageBase.Api.TryCallAsync("get_setting", new
		{
			key = "homepage_mode",
			@default = "news"
		}, "news");
		if (!Current()) return;
		if (text == "blank")
		{
			_newsHost.Children.Clear();
			_newsHost.Children.Add(Ui.Muted(I18n.L("主页已设为空白")));
			_newsTicker.Text = I18n.L("主页已设为空白");
			return;
		}
		if (text == "custom")
		{
			string path = await PageBase.Api.TryCallAsync("get_setting", new
			{
				key = "custom_homepage",
				@default = ""
			}, "");
			if (!Current()) return;
			_newsHost.Children.Clear();
			try
			{
				// F8:本构建没有内嵌网页渲染器：只把本地主页当纯文本读，剥掉标签再显示，
				// 不把 HTML 源码原样贴进新闻条（设置项文案也按「文本」如实描述）。
				string text2 = ((string.IsNullOrWhiteSpace(path) || !File.Exists(path)) ? I18n.L("未设置自定义主页。到设置 → 启动页主页 填本地文本文件路径。") : CustomHomeText.Extract(await Task.Run(() => File.ReadAllText(path))));
				if (!Current()) return;
				string text3 = text2;
				if (text3.Length == 0)
				{
					text3 = I18n.L("自定义主页没有可显示的文本");
				}
				_newsHost.Children.Add(Ui.Muted(CustomHomeText.Clip(text3, 2000)));
				_newsTicker.Text = CustomHomeText.Clip(text3, 60);
				return;
			}
			catch (Exception ex)
			{
				if (!Current()) return;
				_newsHost.Children.Add(Ui.Muted(I18n.L("读不了自定义主页：") + ex.Message));
				_newsTicker.Text = I18n.L("读不了自定义主页");
				return;
			}
		}
		List<NewsRow> rows = (await PageBase.Api.TryCallAsync("cached_news", null, new List<NewsRow>())) ?? new List<NewsRow>();
		if (!Current()) return;
		FillNews(rows);
		List<NewsRow> list = await PageBase.Api.TryCallAsync<List<NewsRow>>("fetch_news");
		if (!Current()) return;
		if (list != null && list.Count > 0)
		{
			FillNews(list);
		}
	}

	private void FillNews(List<NewsRow> rows)
	{
		_newsHost.Children.Clear();
		if (rows.Count == 0)
		{
			_newsHost.Children.Add(Ui.Muted(I18n.L("暂无新闻")));
			_newsTicker.Text = I18n.L("暂无新闻");
			return;
		}
		foreach (NewsRow item in rows.Take(6))
		{
			_newsHost.Children.Add(Ui.Txt(item.Title, 12.5, bold: true).Wrap());
			if (!string.IsNullOrEmpty(item.Body))
			{
				_newsHost.Children.Add(Ui.Small(item.Body).Wrap());
			}
		}
		_newsTicker.Text = rows[0].Title;
		Motion.Stagger(_newsHost, 20.0, 200.0, 8.0);
	}

	private int _playtimeGeneration;

	private async Task LoadPlaytimeAsync()
	{
		int generation = ++_playtimeGeneration;
		long seconds = await PageBase.Api.TryCallAsync("get_total_playtime", null, 0L);
		if (generation == _playtimeGeneration) _playTotal.Text = TipCL.Core.Launcher.Playtime.FormatSummary(seconds);
	}

	private void SyncTaskCard()
	{
		ZoneRefreshContent("tasks");
		_taskHost.Children.Clear();
		List<TaskRow> list = TaskStore.Rows.Reverse().Take(5).ToList();
		if (list.Count == 0)
		{
			TextBlock none = Ui.Txt(I18n.L("暂无下载任务"), 13.0);
			none.Opacity = 0.72; // 字色继承小卡片(玻璃底上白字 / 无背景图时主题字色)
			_taskHost.Children.Add(none);
			return;
		}
		foreach (TaskRow item in list)
		{
			Grid grid = Ui.G(null, "*,Auto");
			grid.Add(Ui.Txt(item.Title, 12.0).Trim(), 0);
			grid.Add(Ui.Small(item.Finished ? (item.Success ? I18n.L("完成") : I18n.L("失败")) : $"{item.Progress:0}%").M(8.0, 0.0, 0.0, 0.0), 0, 1);
			_taskHost.Children.Add(grid);
		}
	}

	private async Task<string?> EnsureLaunchAccountAsync()
	{
		string account = await AccountGate.EnsureAsync(_acc.Str());
		if (account != null && _acc.Str() != account)
		{
			_syncing = true;
			try
			{
				ComboBox acc = _acc;
				ComboBox c = acc;
				c.Fill(await AccountGate.ListAsync(), account);
			}
			finally
			{
				_syncing = false;
			}
		}
		return account;
	}

	private Task LaunchAsync() => LaunchAsync(null);

	private async Task LaunchAsync(StartArgs? shortcut)
	{
		// 重入守卫:见字段 _launching 的注释。真正的启动流程在 LaunchCoreAsync,
		// 这样任何早退(缺版本 / 预检取消 / 未登录)都会经过 finally 把标记清掉。
		if (_launching)
		{
			return;
		}
		_launching = true;
		try
		{
			await LaunchCoreAsync(shortcut);
		}
		finally
		{
			_launching = false;
		}
	}

	private async Task LaunchCoreAsync(StartArgs? shortcut)
	{
		string version = _ver.Str();
		if (string.IsNullOrEmpty(version))
		{
			// 显示为空可能是过期状态（如刚从实例库带版本回来）——重拉一次再判
			await ReloadVersionsAsync();
			version = _ver.Str();
		}
		if (string.IsNullOrEmpty(version))
		{
			PageBase.Toast(I18n.L("没有版本"), I18n.L("请先到「下载」安装"), ToastKind.Warning);
			PageBase.Win?.Navigate("download");
			return;
		}
		string instance = _inst.Str();
		bool named = shortcut != null && (shortcut.Account.Length > 0 || shortcut.Username.Length > 0);
		string account = named ? shortcut!.Account : await EnsureLaunchAccountAsync();
		if (account == null) return;
		// Explicit shortcut names must reach the backend unchanged. A deleted account
		// is an error, not permission to launch with the next item in the picker.
		string username = named ? shortcut!.Username : account;
		if (named && account == "offline") account = "";
		int memory = (int)_mem.Value;
		string java = SelectedJava();
		if (!(await CheckMultiInstanceAsync()))
		{
			return;
		}
		PreflightResult preflightResult = await PageBase.Api.TryCallAsync<PreflightResult>("preflight_launch", new
		{
			instance = instance,
			version = version,
			memory_mb = memory,
			java = java
		});
		bool force = false;
		if (preflightResult == null)
		{
			if (!(await Dlg.Confirm(I18n.L("启动预检不可用"), I18n.L("preflight_launch 调用失败，无法检查 Java / 内存 / 文件完整性。\n跳过预检直接启动？"), I18n.L("继续启动"), I18n.L("取消"))))
			{
				return;
			}
		}
		else
		{
			List<PreflightItem> list = preflightResult.Items.Where((PreflightItem i) => i.Level == "error").ToList();
			List<PreflightItem> list2 = preflightResult.Items.Where((PreflightItem i) => i.Level == "warn").ToList();
			if (list.Count > 0)
			{
				string text = string.Join("\n\n", list.Select((PreflightItem i) => "· " + i.Title + "\n" + i.Detail));
				if (list2.Count > 0)
				{
					text = text + "\n\n" + string.Join("\n\n", list2.Select((PreflightItem i) => "· " + i.Title + "\n" + i.Detail));
				}
				text = text + "\n\n" + I18n.L("这些问题可能导致启动失败。仍要强制启动？");
				if (!(await Dlg.Confirm(I18n.L("启动预检未通过"), text, I18n.L("仍要启动"))))
				{
					return;
				}
				force = true;
			}
			else if (list2.Count > 0)
			{
				string body = string.Join("\n\n", list2.Select((PreflightItem i) => "· " + i.Title + "\n" + i.Detail)) + I18n.L("\n\n仍要继续启动？");
				if (!(await Dlg.Confirm(I18n.L("启动预检有警告"), body, I18n.L("继续启动"))))
				{
					return;
				}
			}
		}
		_logLines.Clear();
		_log.Clear();
		_prog.BeginAnimation(RangeBase.ValueProperty, null);
		_prog.Value = 0.0;
		_prog.Visibility = Visibility.Visible;
		_progGen++;
		_status.Text = I18n.L("准备启动…");
		_launchBtn.IsEnabled = false;
		_stopBtn.IsEnabled = true;
		_launchShell.Visibility = Visibility.Collapsed;
		_stopShell.Visibility = Visibility.Visible;
		_crashShown = false;
		Motion.Pulse(_launchBtn);
		if (!named && PageBase.Win != null)
		{
			PageBase.Win.Prefs.LastUser = account;
			PageBase.Win.SaveUiPrefs();
		}
		try
		{
			_taskId = await PageBase.Api.StartTaskAsync("launch_game", new
			{
				instance = instance,
				version = version,
				account = account,
				username = username,
				memory_mb = memory,
				width = Int(_wBox.Text, 854),
				height = Int(_hBox.Text, 480),
				java = java,
				extra_game_args = ExtraArgs(),
				force = force
			});
		}
		catch (Exception ex)
		{
			_launchBtn.IsEnabled = true;
			_stopBtn.IsEnabled = false;
			_launchShell.Visibility = Visibility.Visible;
			_stopShell.Visibility = Visibility.Collapsed;
			PageBase.Toast(I18n.L("启动失败"), ex.Message, ToastKind.Error);
		}
	}

	private async Task<bool> CheckMultiInstanceAsync()
	{
		if (!(await PageBase.Api.TryCallAsync("is_game_running", null, fallback: false)))
		{
			return true;
		}
		if (await PageBase.Api.TryCallAsync("allow_multi_instance", null, fallback: false))
		{
			return true;
		}
		if (await Dlg.Choose(I18n.L("游戏已经在运行"), Ui.Muted(I18n.L("当前设置不允许多开。可以先关掉正在跑的那个，或者打开多开后再启动一个。")).Wrap().MinW(360.0), new string[2]
		{
			I18n.L("取消"),
			I18n.L("打开多开并启动")
		}, 520.0) != 1)
		{
			return false;
		}
		await PageBase.Api.CallAsync<object>("set_multi_instance", new
		{
			allow = true
		});
		PageBase.Toast(I18n.L("已允许多开"), I18n.L("可以在设置页再关掉"), ToastKind.Success);
		return true;
	}

	private static int Int(string? s, int fallback)
	{
		if (!int.TryParse(s?.Trim(), out var result) || result <= 0)
		{
			return fallback;
		}
		return result;
	}

	private string[]? ExtraArgs()
	{
		string text = _server.Text?.Trim();
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		int num = text.LastIndexOf(':');
		if (num > 0)
		{
			return new string[4]
			{
				"--server",
				text.Substring(0, num),
				"--port",
				text.Substring(num + 1)
			};
		}
		return new string[4] { "--server", text, "--port", "25565" };
	}

	private async Task StopAsync()
	{
		if (_taskId != null)
		{
			// 停止失败要说话(否则"点了停止,游戏还在跑"看起来像按钮坏了)
			bool ok = await PageBase.Api.MutateAsync("cancel_task", new
			{
				task_id = _taskId
			}, I18n.L("停止失败"));
			if (!ok)
			{
				_stopBtn.IsEnabled = true;
			}
		}
	}

	private UIElement BuildConfig()
	{
		SPanel control = Ui.H(6.0, _wBox, Ui.Txt("×").VCenter(), _hBox);
		Grid grid = Ui.G(null, "*,Auto");
		grid.Add(_mem.VCenter(), 0);
		grid.Add(_memLbl.M(10.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
		Button button = Ui.Btn(I18n.L("微软登录"), BtnKind.Soft, delegate
		{
			PageBase.Run(MicrosoftLoginAsync);
		}, "\ue77b");
		Button button2 = Ui.Btn(I18n.L("皮肤站"), BtnKind.Chip, delegate
		{
			PageBase.Run(AuthlibLoginAsync);
		});
		Button button5 = Ui.IconBtn("\ue712", I18n.L("更多操作"), delegate(object s, RoutedEventArgs _)
		{
			ShowMoreMenu((FrameworkElement)s);
		});
		// 常用的只有实例/版本/用户；Java、内存、分辨率、直连收进「更多设置」，默认折叠
		SPanel advanced = Ui.V(9.0, Field("Java", _java), Field(I18n.L("内存"), grid), Field(I18n.L("分辨率"), control), Field(I18n.L("直连"), _server));
		advanced.Visibility = Visibility.Collapsed;
		Button toggle = Ui.Btn(I18n.L("更多设置"), BtnKind.Ghost, null, "\ue70d");
		toggle.HorizontalAlignment = HorizontalAlignment.Left;
		toggle.Click += delegate
		{
			bool open = advanced.Visibility != Visibility.Visible;
			advanced.Visibility = (open ? Visibility.Visible : Visibility.Collapsed);
			toggle.Content = Ui.H(6.0, Ui.Glyph(open ? "\ue70e" : "\ue70d", 12.0), Ui.Txt(open ? I18n.L("收起") : I18n.L("更多设置")));
		};
		return Ui.Scroll(Ui.V(9.0, Field(I18n.L("实例"), _inst), Field(I18n.L("版本"), _ver), Field(I18n.L("用户"), _acc), toggle, advanced, Ui.Sep().M(0.0, 4.0, 0.0, 2.0), Ui.H(7.0, button, button2, button5)));
	}

	private static UIElement Field(string label, UIElement control)
	{
		Grid grid = Ui.G(null, "58,*");
		grid.Add(Ui.Txt(label, 12.0, bold: false, "B.InkMuted").VCenter(), 0);
		control.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
		grid.Add(control, 0, 1);
		return grid;
	}

	private void ShowMoreMenu(FrameworkElement anchor)
	{
		ContextMenu menu = new ContextMenu();
		Item(I18n.L("版本设置"), VersionSettingsAsync);
		Item(I18n.L("刷新新闻"), LoadNewsAsync);
		Item(I18n.L("查看启动命令"), ShowLaunchCommandAsync);
		Item(I18n.L("导出启动脚本 (.bat)"), ExportScriptAsync);
		Item(I18n.L("创建桌面快捷方式"), ShortcutAsync);
		Item(I18n.L("修复当前版本"), RepairAsync);
		Item(I18n.L("打开实例文件夹"), async delegate
		{
			await PageBase.Api.CallAsync("open_instance_folder", new
			{
				name = _inst.Str()
			});
		});
		menu.PlacementTarget = anchor;
		menu.IsOpen = true;
		void Item(string head, Func<Task> act)
		{
			MenuItem menuItem = new MenuItem
			{
				Header = head
			};
			menuItem.Click += delegate
			{
				PageBase.Run(act);
			};
			menu.Items.Add(menuItem);
		}
	}

	private async Task MicrosoftLoginAsync()
	{
		if (_loginLayer != null)
		{
			return;
		}
		_loginHint = Ui.Muted(I18n.L("正在获取登录代码…"));
		_loginCode = new TextBlock
		{
			Text = "------",
			FontSize = 26.0,
			FontWeight = FontWeights.Bold
		};
		_loginCode.SetResourceReference(TextBlock.ForegroundProperty, "B.AccentText");
		Button button = Ui.Btn(I18n.L("复制代码"), BtnKind.Chip, delegate
		{
			try
			{
				Clipboard.SetText(_loginCode.Text);
				PageBase.Toast(I18n.L("已复制"), I18n.L("代码已放进剪贴板"), ToastKind.Success);
			}
			catch
			{
			}
		}, "\ue8c8");
		Button button2 = Ui.Btn(I18n.L("打开浏览器"), BtnKind.Primary, delegate
		{
			if (!string.IsNullOrEmpty(_loginUri))
			{
				Ui.OpenUrl(_loginUri);
			}
		}, "\ue71b");
		SPanel body = Ui.V(10.0, _loginHint, _loginCode, Ui.H(8.0, button, button2));
		_loginLayer = Dlg.Panel(I18n.L("微软账号登录"), body, 460.0, delegate
		{
			_loginLayer = null;
		}, dismissable: false);
		_loginTask = await PageBase.Api.StartTaskAsync("start_microsoft_login");
	}

	private async Task AuthlibLoginAsync()
	{
		List<AuthlibPreset> presets = (await PageBase.Api.TryCallAsync("authlib_presets", null, new List<AuthlibPreset>())) ?? new List<AuthlibPreset>();
		TextBox api = Ui.Input("https://littleskin.cn/api/yggdrasil", presets.FirstOrDefault()?.Api ?? "");
		TextBox user = Ui.Input(I18n.L("邮箱 / 用户名"));
		PasswordBox pw = Ui.Pw();
		ComboBox pick = Ui.Combo(presets.Select((AuthlibPreset p) => p.Name));
		pick.SelectionChanged += delegate
		{
			AuthlibPreset authlibPreset = presets.FirstOrDefault((AuthlibPreset p) => p.Name == pick.Str());
			if (authlibPreset != null)
			{
				api.Text = authlibPreset.Api;
			}
		};
		SPanel body = Ui.V(8.0, Ui.Muted(I18n.L("选择皮肤站，或直接填 Yggdrasil API")), pick, api, user, pw);
		if (await Dlg.Ask(I18n.L("皮肤站登录"), body, I18n.L("登录")))
		{
			await PageBase.Api.StartTaskAsync("start_authlib_login", new
			{
				api = (api.Text?.Trim() ?? ""),
				username = (user.Text?.Trim() ?? ""),
				password = (pw.Password ?? "")
			});
		}
	}

	private async Task VersionSettingsAsync()
	{
		string instance = _inst.Str();
		string text = _ver.Str();
		if (string.IsNullOrEmpty(text))
		{
			PageBase.Toast(I18n.L("未选择版本"), I18n.L("先安装并选中一个版本"), ToastKind.Warning);
		}
		else
		{
			await VersionSetupDialog.ShowAsync(instance, text);
		}
	}

	private async Task ShowLaunchCommandAsync()
	{
		string ver = _ver.Str();
		if (string.IsNullOrEmpty(ver))
		{
			return;
		}
		string account = await EnsureLaunchAccountAsync();
		if (account == null)
		{
			return;
		}
		using (Dlg.Busy(I18n.L("正在生成启动命令…")))
		{
			string cmd;
			try
			{
				BridgeClient api = PageBase.Api;
				string instance = _inst.Str();
				List<string> list = await api.CallAsync<List<string>>("build_launch_command", new
				{
					instance = instance,
					version = ver,
					account = account,
					username = account,
					memory_mb = (int)_mem.Value,
					width = Int(_wBox.Text, 854),
					height = Int(_hBox.Text, 480),
					java = SelectedJava()
				});
				cmd = ((list != null && list.Count > 0) ? string.Join(" ", list) : null);
			}
			catch (BridgeCallException)
			{
				cmd = await PageBase.Api.CallAsync<string>("get_launch_command", new
				{
					instance = _inst.Str(),
					version = ver,
					account = account,
					username = account,
					memory_mb = (int)_mem.Value
				});
			}
			await Dlg.Alert(I18n.L("启动命令"), cmd ?? "");
		}
	}

	private async Task ExportScriptAsync()
	{
		string text = _ver.Str();
		if (!string.IsNullOrEmpty(text))
		{
			string text2 = Dlg.SaveFile(I18n.L("批处理 (*.bat)|*.bat"), "launch-" + _inst.Str() + "-" + text + ".bat", I18n.L("导出启动脚本"));
			if (text2 != null)
			{
				await PageBase.Api.StartTaskAsync("export_launch_script", new
				{
					instance = _inst.Str(),
					version = text,
					dest = text2
				});
			}
		}
	}

	private async Task ShortcutAsync()
	{
		string text = _ver.Str();
		string text2 = (string.IsNullOrEmpty(text) ? null : (await EnsureLaunchAccountAsync()));
		string text3 = text2;
		if (text3 != null)
		{
			string text4 = await PageBase.Api.CallAsync<string>("create_desktop_shortcut", new
			{
				instance = _inst.Str(),
				version = text,
				username = text3,
				account = text3
			});
			PageBase.Toast(I18n.L("已创建快捷方式"), text4 ?? "", ToastKind.Success);
		}
	}

	private async Task RepairAsync()
	{
		string ver = _ver.Str();
		bool flag = !string.IsNullOrEmpty(ver);
		if (flag)
		{
			flag = await Dlg.Confirm(I18n.L("修复版本"), I18n.L("重新校验并补齐「{0}」的依赖库与资源？", ver));
		}
		if (flag)
		{
			await PageBase.Api.StartTaskAsync("repair_version", new
			{
				instance = _inst.Str(),
				version = ver
			});
			PageBase.Win?.FlyToTasks(_launchBtn, I18n.L("修复中"));
		}
	}

	public override void OnEvent(BridgeEvent ev)
	{
		switch (ev.Event)
		{
		case "login_code":
			if (_loginLayer != null)
			{
				_loginUri = ev.Uri;
				if (_loginCode != null)
				{
					_loginCode.Text = ev.Code;
				}
				if (_loginHint != null)
				{
					_loginHint.Text = I18n.L("在浏览器打开下面的地址并输入代码：\n") + ev.Uri;
				}
			}
			break;
		case "login_status":
			if (_loginHint != null)
			{
				_loginHint.Text = ev.Text;
			}
			break;
		case "finished":
			if (!(ev.TaskId != _taskId))
			{
				break;
			}
			goto case "task_added";
		case "progress":
			if (!(ev.TaskId != _taskId))
			{
				break;
			}
			goto case "task_added";
		case "task_added":
			SyncTaskCard();
			break;
		}
		if (ev.Event == "finished" && ev.TaskId == _loginTask)
		{
			if (ev.Success)
			{
				_loginLayer?.Close();
				_loginLayer = null;
				PageBase.Run(FillCardData);
			}
			else if (_loginHint != null)
			{
				_loginHint.Text = ev.Message;
			}
		}
		if (ev.Event == "crash" && (string.IsNullOrEmpty(ev.TaskId) || ev.TaskId == _taskId))
		{
			_crashShown = true;
			CrashReport report = ev.Crash ?? new CrashReport
			{
				Title = ev.Title,
				Detail = ev.Message,
				TaskId = ev.TaskId
			};
			PageBase.Run(() => HandleCrashAsync(report, gameError: true));
		}
		if (_taskId != null)
		{
			string text = ev.Event;
			if (!(text == "game_started"))
			{
				if (text == "game_exited")
				{
					JsonElement value;
					int? num = ((ev.Payload.ValueKind == JsonValueKind.Object && ev.Payload.TryGetProperty("code", out value) && value.ValueKind == JsonValueKind.Number) ? new int?(value.GetInt32()) : ((int?)null));
					_status.Text = ((!num.HasValue) ? I18n.L("游戏已退出") : I18n.L("游戏已退出（退出码 {0}）", num));
					HideProgressSoon(0);
				}
			}
			else
			{
				_status.Text = I18n.L("游戏进程已启动，正在加载世界…");
				Motion.Progress(_prog, Math.Max(_prog.Value, 92.0));
			}
		}
		if (ev.TaskId != _taskId)
		{
			return;
		}
		switch (ev.Event)
		{
		case "progress":
		{
			Motion.Progress(_prog, (ev.Total > 0) ? ((double)ev.Current * 100.0 / (double)ev.Total) : 0.0);
			Fmt.SplitMsg(ev.Message, out string status, out string speed);
			_status.Text = (string.IsNullOrEmpty(status) ? I18n.L("处理中…") : status) + (string.IsNullOrEmpty(speed) ? "" : ("    " + speed));
			break;
		}
		case "log":
			AppendLog(ev.Text);
			break;
		case "finished":
			_launchBtn.IsEnabled = true;
			_stopBtn.IsEnabled = false;
			_launchShell.Visibility = Visibility.Visible;
			_stopShell.Visibility = Visibility.Collapsed;
			_status.Text = ((!string.IsNullOrEmpty(ev.Message)) ? ev.Message : (ev.Success ? I18n.L("已完成") : I18n.L("✘ 失败")));
			if (ev.Success)
			{
				Motion.Progress(_prog, 100.0);
			}
			HideProgressSoon(ev.Success ? 1200 : 0);
			if (!ev.Success && !_crashShown && ev.Message != "已取消")
			{
				_crashShown = true;
				PageBase.Run(() => HandleCrashAsync(new CrashReport
				{
					Title = I18n.L("启动失败"),
					Headline = ev.Message,
					Detail = ev.Message,
					Instance = _inst.Str(),
					Version = _ver.Str()
				}, gameError: true));
			}
			_taskId = null;
			_ = LoadPlaytimeAsync();
			break;
		}
	}

	private async Task HandleCrashAsync(CrashReport report, bool gameError = false)
	{
		if (await CrashUi.ShowAsync(report, gameError))
		{
			await LaunchAsync();
		}
	}

	private void AppendLog(string text)
	{
		if (!string.IsNullOrEmpty(text))
		{
			_logLines.Add(text);
			ZoneLogDirty();
			if (_logLines.Count > 2500)
			{
				_logLines.RemoveRange(0, _logLines.Count - 2500);
			}
			bool num = _log.VerticalOffset >= _log.ExtentHeight - _log.ViewportHeight - 24.0;
			_log.Text = string.Join("\n", _logLines);
			if (num)
			{
				_log.ScrollToEnd();
			}
		}
	}

	public override void OnShown()
	{
		SyncTaskCard();
		SyncHero();
		_dash.RefreshThemeVisuals();
		// 主题可能已切换（主色柔光重取）；刚玩完可能有新截图
		ApplyHeroTone(_onImage);
		RefreshBackground();
		// 页面隐藏期间收不到 ui_changed 刷新（如实例库改了默认实例/版本）——显示时补拉
		if (!string.IsNullOrEmpty(_inst.Str()))
		{
			PageBase.Run(async delegate
			{
				await ReloadVersionsAsync();
				SyncBanner();
			});
		}
	}

#if IMMERSIVE || PREMIUM
	// 离开启动页必须退出沉浸：背景搬回页面根（随页面一起离屏）、TopBar 回主题底色、PageWash 恢复。
	// 再次回到启动页时 OnShown → ApplyHeroTone → SyncImmersive 会自动重新进入。
	public override void OnHidden()
	{
		_shadowTimer?.Stop();
		_heroTitle.Effect = null;
		SyncImmersive(false);
	}
#else
	public override void OnHidden()
	{
		_shadowTimer?.Stop();
		_heroTitle.Effect = null;
	}
#endif
}
