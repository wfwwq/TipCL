using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using TipCL.Core.Launcher.Layout;
using TipCL.Models;
using TipCL.Pages.Layout;
using TipCL.Services;

namespace TipCL.Pages;

// 启动页 v3(效果图 _r35/ref/launch-v3.html,一比一复刻):
//   左侧固定主区域(实例名 + 标签 + 启动游戏 / 设置 / 联机,左下新闻条)—— 不进布局系统,不能隐藏 / 拖动 / 缩放;
//   右侧组件区:4 列网格(列宽 74 / 行高 96 / 间距 12),尺寸 2×1 / 2×2 / 4×2;窄窗口(&lt; 900)2 列、4×2 按 2×2 摆,放不下的收起并提示;
//   编辑与组件库由 tipcl.layout 的 LaunchZoneEditor 提供。
//   build13:拖到哪停在哪(按格对齐,允许留空),右下角把手拖动改大小(1×1 到整页宽),压到别的组件就把它往下推,不叠放。
// 所有数值照抄效果图 CSS(.zone / .wg / .tools / .ebox / .b / .menu / .drawer / .lc / .toast / .news / .aipill / .editbtn)。
public sealed partial class LaunchPage
{
	internal sealed class ZoneCard
	{
		public Grid Root = new Grid();

		public Border Glass = new Border();

		public string Key = "";

		/// <summary>主区域那张卡:常态不画卡片底(主区域还是「页面本身」的样子),编辑态给极浅底接住拖动。</summary>
		public bool Hero;

	}

	// ————— 效果图里的固定色(编辑条 / 菜单 / 组件库是白底浮层,不随主题) —————
	internal static readonly SolidColorBrush ZInk = ZSc(255, 0x1F, 0x1F, 0x1F);

	internal static readonly SolidColorBrush ZInk2 = ZSc(255, 0x5C, 0x5C, 0x5C);

	internal static readonly SolidColorBrush ZInk3 = ZSc(255, 0x8A, 0x8A, 0x8A);

	internal static readonly SolidColorBrush ZPaper2 = ZSc(255, 0xF3, 0xF3, 0xF3);

	internal static readonly SolidColorBrush ZPaperHover = ZSc(255, 0xE9, 0xE9, 0xE9);

	internal static readonly SolidColorBrush ZLine = ZSc(23, 0, 0, 0);

	internal static readonly SolidColorBrush ZWg = ZSc(122, 14, 18, 27);

	internal static readonly SolidColorBrush ZDim = ZSc(128, 8, 10, 16);

	internal static readonly SolidColorBrush ZToastBg = ZSc(235, 20, 22, 28);

	internal static readonly SolidColorBrush ZOverBg = ZSc(140, 10, 14, 22);

	internal static readonly SolidColorBrush ZOk = ZSc(255, 0x4A, 0xDE, 0x80);

	internal static readonly SolidColorBrush ZHeadLine = ZSc(230, 20, 24, 34);

	internal static readonly FontFamily ZMono = new FontFamily("Consolas, Cascadia Mono, Courier New");

	// ————— 图标(效果图内联 SVG 的路径,16×16 视框,描边 1.6) —————
	private const string IcoPlay = "M5 3.5 L5 12.5 L12 8 Z";

	private const string IcoSliders = "M2.5 4.5 H9.5 M12.5 4.5 H13.5 M2.5 11.5 H4.5 M7.5 11.5 H13.5 M9.5 4.5 A1.5 1.5 0 1 0 12.5 4.5 A1.5 1.5 0 1 0 9.5 4.5 M4.5 11.5 A1.5 1.5 0 1 0 7.5 11.5 A1.5 1.5 0 1 0 4.5 11.5";

	private const string IcoWifi = "M2 6.5 A9 9 0 0 1 14 6.5 M4.2 9 A5.6 5.6 0 0 1 11.8 9 M6.4 11.4 A2.3 2.3 0 0 1 9.6 11.4";

	private const string IcoWifiDot = "M7.4 13.4 A0.6 0.6 0 1 0 8.6 13.4 A0.6 0.6 0 1 0 7.4 13.4";

	private const string IcoChevron = "M4.5 6.5 L8 10 L11.5 6.5";

	internal const string IcoArrow = "M6 4 L10 8 L6 12";

	private const string IcoSpark = "M8 2 V14 M2.8 5 L13.2 11 M2.8 11 L13.2 5";

	internal const string IcoPlus = "M8 3 V13 M3 8 H13";

	internal const string IcoClose = "M4 4 L12 12 M12 4 L4 12";

	internal const string IcoMore = "M2.2 8 A1.3 1.3 0 1 0 4.8 8 A1.3 1.3 0 1 0 2.2 8 M6.7 8 A1.3 1.3 0 1 0 9.3 8 A1.3 1.3 0 1 0 6.7 8 M11.2 8 A1.3 1.3 0 1 0 13.8 8 A1.3 1.3 0 1 0 11.2 8";

	private const string IcoLock = "M5 7 H11 A1.5 1.5 0 0 1 12.5 8.5 V12 A1.5 1.5 0 0 1 11 13.5 H5 A1.5 1.5 0 0 1 3.5 12 V8.5 A1.5 1.5 0 0 1 5 7 Z M5.5 7 V5 A2.5 2.5 0 0 1 10.5 5 V7";

	private const string IcoMods = "M8 1.8 L13.5 4.8 V11.2 L8 14.2 L2.5 11.2 V4.8 Z M2.5 4.8 L8 7.8 L13.5 4.8 M8 7.8 V14.2";

	private const string IcoCam = "M2 5.5 H4.5 L6 3.5 H10 L11.5 5.5 H14 V12.5 H2 Z M5.7 9 A2.3 2.3 0 1 0 10.3 9 A2.3 2.3 0 1 0 5.7 9";

	private const string IcoLog = "M4 1.8 H9.5 L12.5 5 V14.2 H4 Z M9.5 1.8 V5 H12.5 M6 8 H10.5 M6 10.5 H10.5";

	private const string IcoSave = "M1.8 4.2 H6.2 L7.7 5.8 H14.2 V13.2 H1.8 Z";

	// ————— 状态 —————
	private List<ZoneItem> _zItems = new List<ZoneItem>();

	private bool _zLoaded;


	// Optional hooks, not an editor: no input, history, file writes, or controls
	// when the layout pack is absent.
	private ILaunchZoneEditor? _zoneEditor;
	private HomeCardEditor? _homeEditor;
	private int _zMode => _zoneEditor?.Mode ?? 0;
	public bool ZoneEditing => _zMode != 0;
	public void ZoneBeginEdit() => _zoneEditor?.ZoneBeginEdit();
	public void ZoneOpenLibrary() => _zoneEditor?.ZoneOpenLibrary();
	private void ZoneSetMode(int mode) => _zoneEditor?.ZoneSetMode(mode);

	internal int ZoneColumns => _zCols;
	internal int VisibleRows => _zRowsFit;
	internal IReadOnlyDictionary<string, ZoneCard> ZoneCards => _zEls;
	internal bool ZoneReady => _zLoaded;
	internal Canvas ZoneCanvas => _zCanvas;
	internal List<ZoneItem> ZoneItems { get => _zItems; set => _zItems = value; }

	internal FrameworkElement? NewsCard => _newsCard;
	internal FrameworkElement? TitleRow => _titleRow;
	internal ImageSource? ZoneBackground => _bgImage.Source;
	internal static bool InsideZone(DependencyObject node, DependencyObject parent) => IsInside(node, parent);
	internal void NotifyLayoutEditing(bool editing) => OnLayoutEditingChanged(editing);

	internal bool WallpaperDrawerOpen => _zMode == 3;

	private int _zCols = LaunchZone.WideCols;

	/// <summary>网格整体放大倍数(LaunchZone.ScaleFor;默认窗口 1)。</summary>
	private double _zScale = 1.0;

	/// <summary>页面高度里能看到的行数(排版要的行更多时高度照涨,由 _zScroll 出滚动条)。</summary>
	private int _zRowsFit = LaunchZone.MaxRows;

	/// <summary>整页网格宿主(组件区 + 主区域都在里面)。左 / 上留白见 LaunchZone.Margin*,宽高由 ZoneMeasure / ZoneLayout 算。</summary>
	private readonly Grid _zHost = new Grid
	{
		HorizontalAlignment = HorizontalAlignment.Left,
		VerticalAlignment = VerticalAlignment.Top
	};

	/// <summary>网格超过一屏时滚动(行数按需增,不做「最多 4 行」的硬容量)。</summary>
	private readonly ScrollViewer _zScroll = new ScrollViewer
	{
		VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
		HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
		VerticalAlignment = VerticalAlignment.Stretch,
		HorizontalAlignment = HorizontalAlignment.Stretch,
		Margin = new Thickness(LaunchZone.MarginLeft, LaunchZone.MarginTop, LaunchZone.MarginRight, LaunchZone.MarginBottom),
		Background = Brushes.Transparent
	};

	private readonly Canvas _zCanvas = new Canvas();

	private readonly Dictionary<string, ZoneCard> _zEls = new Dictionary<string, ZoneCard>(StringComparer.Ordinal);

	private readonly StackPanel _zFoot = new StackPanel
	{
		Orientation = Orientation.Horizontal,
		HorizontalAlignment = HorizontalAlignment.Right,
		VerticalAlignment = VerticalAlignment.Bottom,
		Margin = new Thickness(0.0, 0.0, 24.0, 68.0)
	};

	private readonly TextBlock _zOverText = new TextBlock { FontSize = 12.0 };

	private Border? _zOver;

	private Border? _zToast;

	private readonly TextBlock _zToastText = new TextBlock { FontSize = 13.0 };

	private readonly TranslateTransform _zToastT = new TranslateTransform(0.0, 8.0);

	private DispatcherTimer? _zToastTimer;

	private readonly List<Tuple<Border, byte, byte, byte>> _zGlass = new List<Tuple<Border, byte, byte, byte>>();

	private readonly DispatcherTimer _zClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20.0) };

	// 数据
	private WeekPlay _zWeek = new WeekPlay();

	private ServerRow? _zServer;

	private ServerPingResult? _zPing;

	private int _zPingState; // 0 未开始 / 1 连接中 / 2 完成

	private List<string> _zShotFiles = new List<string>();

	private readonly Dictionary<string, BitmapSource> _zThumbs = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

	private int _zDataGen;

	// ————— 构建 —————

	private void BuildZone(Grid root)
	{
		_zHost.Children.Add(_zCanvas);
		_zOver = new Border
		{
			CornerRadius = new CornerRadius(8.0),
			Padding = new Thickness(10.0, 4.0, 10.0, 4.0),
			Background = ZOverBg,
			BorderBrush = White(36),
			BorderThickness = new Thickness(1.0),
			Margin = new Thickness(0.0, 0.0, 8.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center,
			Visibility = Visibility.Collapsed,
			Child = _zOverText
		};
		_zOverText.Foreground = W80;
		_zFoot.Children.Add(_zOver);
		if (Wallpaper.Dynamic is { } dynamicWallpaper) _zFoot.Children.Add(dynamicWallpaper.Button(this));
		_zoneEditor = LayoutExtension.Open()?.LaunchEditor(this, root, _zHost, _zFoot);
		if (_zoneEditor != null)
		{
			HomeCardHold.Watch(root, () => ZoneEditing, ZoneBeginEdit);
		}
		else
		{
			HomeCardOptions Draft(bool compact) => new(LaunchZone.Defaults().Skip(1).Select(i =>
				(i.Type, i.Type == "play" ? I18n.L("本周游戏时长") : ZName(i), true)),
				AppServices.Window?.Prefs.GetHomeCards(compact), compact);
			_homeEditor = new HomeCardEditor(root, Draft, options =>
			{
				if (!_zLoaded) return;
				_zItems = LaunchZone.HomeCards(options.Preference(), options.Compact);
				ZoneLayout(_zItems, null);
			}, options =>
			{
				if (AppServices.Window is not { } window) return;
				window.Prefs.SetHomeCards(options.Preference(), options.Compact);
				window.SaveUiPrefs();
			}, editing =>
			{
				if (_newsCard != null) _newsCard.IsEnabled = _newsCard.IsHitTestVisible = !editing;
				_zFoot.IsEnabled = _zFoot.IsHitTestVisible = !editing;
				_zScroll.Margin = new Thickness(LaunchZone.MarginLeft,
					editing ? HomeCardOptions.HeaderHeight : LaunchZone.MarginTop,
					LaunchZone.MarginRight, LaunchZone.MarginBottom);
				if (_zLoaded) ZoneMeasure(root.ActualWidth, root.ActualHeight, force: true);
			});
		}
		// Static wallpaper is part of Settings even without either optional pack.
		var menu = root.ContextMenu ??= new ContextMenu();
		var wallpaper = new MenuItem { Name = "HomeWallpaper", Header = I18n.L("更改壁纸") + "…" };
		wallpaper.Click += delegate
		{
			if (ZoneEditing || _homeEditor?.Editing == true ||
				Window.GetWindow(root) is not MainWindow { CurrentPageId: "launch" } win) return;
			win.OpenOriginal("settings");
			(win.GetOriginalPage("settings") as SettingsPage)?.OpenWallpaperSettings();
		};
		menu.Items.Insert(0, wallpaper);
		ZoneEditingChanged += editing => wallpaper.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
		root.ContextMenuOpening += (_, e) =>
		{
			if (_homeEditor?.Editing == true) e.Handled = true;
		};
		// 需求 7(2026-12-04,D-26):右下角「✳ AI」玻璃药丸与标题栏 AI 钮重复,删除;只保留标题栏 AI 钮(可拖拽,见 MainWindow.AiDock.cs)
		_zToast = new Border
		{
			CornerRadius = new CornerRadius(12.0),
			Padding = new Thickness(14.0, 8.0, 14.0, 8.0),
			Background = ZToastBg,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(0.0, 0.0, 0.0, 72.0),
			IsHitTestVisible = false,
			Opacity = 0.0,
			RenderTransform = _zToastT,
			Child = _zToastText
		};
		_zToastText.Foreground = W100;
		// 主区域也是网格里的一项(hero),它在 ZoneLayout 里被搬进自己的卡片;这里只是它进可视树的第一站
		Panel.SetZIndex(_hero, 2);
		_zScroll.Content = _zHost;
		root.Children.Add(_zScroll);
		// 2 = 在编辑态压暗层(_zDim,1)之上、固定层(新闻条 / AI 条,3)之下:
		// 网格铺满整页且带透明底(为了整页都能滚轮滚动),但不能挡住新闻条和 AI 条的点击
		Panel.SetZIndex(_zScroll, 2);
		root.Children.Add(_zFoot);
		Panel.SetZIndex(_zFoot, 4);
		root.Children.Add(_zToast);
		Panel.SetZIndex(_zToast, 40);
		root.SizeChanged += delegate
		{
			ZoneMeasure(root.ActualWidth, root.ActualHeight, force: false);
		};
		_zClock.Tick += delegate
		{
			ZoneRefreshContent("clock");
		};
		base.Loaded += delegate
		{
			ZoneEnsureLoaded();
			TipCL.Core.Plugins.CompositionHost.Current.Changed += LaunchPolicyChanged;
			_zClock.Start();
		};
		base.Unloaded += delegate
		{
			TipCL.Core.Plugins.CompositionHost.Current.Changed -= LaunchPolicyChanged;
			++_playtimeGeneration;
			++_weekGeneration;
			_zClock.Stop();
			if (_zMode != 0)
			{
				try
				{
					ZoneSetMode(0); // 切走时在编辑态:等同「完成」(落盘 + 收起编辑条)
				}
				catch
				{
				}
			}
		};
	}

	/// <summary>存档被别处改了(设置 → 布局「恢复默认」):丢掉当前组件重新读。</summary>
	public void ZoneReload()
	{
		if (_zMode != 0 || _homeEditor?.Editing == true)
		{
			return;
		}
		foreach (ZoneCard c in _zEls.Values)
		{
			_zCanvas.Children.Remove(c.Root);
		}
		_zEls.Clear();
		_zLoaded = false;
		ZoneEnsureLoaded();
	}

	internal void ZoneEnsureLoaded()
	{
		if (_zLoaded)
		{
			return;
		}
		_zLoaded = true;
		bool compact = _homeEditor?.Compact == true;
		_zItems = _zoneEditor?.LoadZoneItems() ?? LaunchZone.HomeCards(AppServices.Window?.Prefs.GetHomeCards(compact), compact);
		if (base.Content is FrameworkElement root)
		{
			ZoneMeasure(root.ActualWidth, root.ActualHeight, force: true);
		}
		ZoneLayout(_zItems, null);
	}

	internal string ZName(ZoneItem it)
	{
		if (it.Type == LaunchZone.TypeRef)
		{
			return _zoneEditor?.WidgetTitle(it.Ref) ?? it.Type;
		}
		return I18n.L(LaunchZone.TypeOf(it.Type)?.Name ?? it.Type);
	}

	// 窗口变窄 / 变高时重算网格:列数按整页可用宽度(宽了就多列,不缩字),行数按页面高度(不再夹到 4 行)
	private void ZoneMeasure(double width, double height, bool force)
	{
		if (width <= 0.0)
		{
			return;
		}
		// 全屏自适配:先整体放大网格(格子 + 卡片内容),放大后还有余量才加列。拖动 / 改尺寸用的是
		// e.GetPosition(_zCanvas),坐标已经在缩放前的格子空间里,不用另算。
		height -= _zScroll.Margin.Top - LaunchZone.MarginTop;
		double scale = LaunchZone.ScaleFor(width, height);
		int cols = LaunchZone.ColsFor(width, scale);
		int rowsFit = LaunchZone.RowsFor(height, scale);
		bool changed = cols != _zCols || rowsFit != _zRowsFit || Math.Abs(scale - _zScale) > 0.001;
		_zCols = cols;
		_zRowsFit = rowsFit;
		if (Math.Abs(scale - _zScale) > 0.001)
		{
			_zScale = scale;
			_zHost.LayoutTransform = (scale > 1.0) ? new ScaleTransform(scale, scale) : Transform.Identity;
		}
		_zHost.Width = LaunchZone.SpanW(cols);
		if (_newsCard != null)
		{
			_newsCard.MaxWidth = Math.Min(440.0, Math.Max(160.0, width - LaunchZone.MarginLeft - LaunchZone.MarginRight - 160.0));
		}
		if ((changed || force) && _zLoaded)
		{
			ZoneLayout(_zItems, null);
		}
	}

	// ————— 排版(效果图 layout()) —————

	internal ZonePack ZoneLayout(List<ZoneItem> list, string? skip)
	{
		ZonePack p = _zoneEditor == null ? LaunchZone.PackHome(list, _zCols, _zRowsFit)
			: LaunchZone.PackFit(list, _zCols, _zRowsFit);
		int used = LaunchZone.RowsUsed(p);
		// 编辑态在最下面多留一行空格子:组件可以拖到现有内容下面(拖到哪停在哪)
		bool edit = _zMode != 0;
		int rows = Math.Max(_zRowsFit, edit ? (used + 1) : used);
		_zoneEditor?.EnsureCells(rows);
		_zHost.Height = LaunchZone.SpanH(Math.Max(1, edit ? (used + 1) : used));
		foreach (ZoneItem it in list)
		{
			if (!_zEls.TryGetValue(it.Id, out var card))
			{
				card = ZoneMakeCard(it.Id);
				_homeEditor?.Register(it.Type, card.Root, card.Glass);
				_zEls[it.Id] = card;
			}
			if (!p.Out.TryGetValue(it.Id, out var r))
			{
				card.Root.Visibility = Visibility.Collapsed;
				continue;
			}
			card.Root.Visibility = Visibility.Visible;
			string key = it.Type + "|" + it.Size + "|" + r.Eff + "|" + r.W + "|" + r.H + "|" + it.Ref;
			if (card.Key != key)
			{
				ZoneFill(card, it, r);
			}
			else if (it.Type == LaunchZone.HeroType && !ReferenceEquals(card.Glass.Child, _hero))
			{
				ZoneAttachHero(card);
			}
			if (it.Type == LaunchZone.HeroType)
			{
				// 主区域内容不裁剪:按分到的宽度收窄按钮行,别伸到右侧组件底下(需求 1)
				HeroFit(LaunchZone.SpanW(r.W));
			}
			if (it.Id == skip)
			{
				continue;
			}
			card.Root.Width = LaunchZone.SpanW(r.W);
			card.Root.Height = LaunchZone.SpanH(r.H);
			ZMove(card.Root, LaunchZone.Px(r.X), LaunchZone.Py(r.Y), 220);
		}
		foreach (string id in _zEls.Keys.ToList())
		{
			if (!list.Any((ZoneItem i) => i.Id == id))
			{
				ZHeroDetach(_zEls[id]);
				_zCanvas.Children.Remove(_zEls[id].Root);
				_zEls.Remove(id);
			}
		}
		ZoneHeroVisible(list, p);
		int n = p.Over.Count;
		if (_zOver != null)
		{
			_zOver.Visibility = (n > 0) ? Visibility.Visible : Visibility.Collapsed;
			_zOverText.Text = I18n.L("另有 {0} 个组件放不进启动页,把窗口拉宽或先收起来一个", n);
		}
		return p;
	}

	/// <summary>主区域显示与否跟着列表走(收起来时它不能还挂在页面根上当固定层)。</summary>
	private void ZoneHeroVisible(List<ZoneItem> list, ZonePack p)
	{
		if (_hero == null)
		{
			return;
		}
		bool shown = list.Any((ZoneItem i) => i.Type == LaunchZone.HeroType && p.Out.ContainsKey(i.Id));
		_hero.Visibility = (shown ? Visibility.Visible : Visibility.Collapsed);
	}

	/// <summary>卡片要拆掉时把主区域摘下来(它只有一个实例,不能被带走的旧卡片继续占着)。</summary>
	internal void ZHeroDetach(ZoneCard card)
	{
		if (_hero != null && ReferenceEquals(card.Glass.Child, _hero))
		{
			card.Glass.Child = null;
		}
	}

	/// <summary>把主区域搬进这张卡(同一个实例,内容 / 事件 / 主题配色全部复用)。</summary>
	internal void ZoneAttachHero(ZoneCard card)
	{
		if (_hero == null || ReferenceEquals(card.Glass.Child, _hero))
		{
			return;
		}
		object? parent = LogicalTreeHelper.GetParent(_hero);
		if (parent is Panel panel)
		{
			panel.Children.Remove(_hero);
		}
		else if (parent is Decorator dec && ReferenceEquals(dec.Child, _hero))
		{
			dec.Child = null;
		}
		card.Glass.Child = _hero;
	}

	internal void ZMove(UIElement el, double left, double top, int ms)
	{
		if (!Motion.Enabled || ms <= 0 || double.IsNaN(Canvas.GetLeft(el)))
		{
			el.BeginAnimation(Canvas.LeftProperty, null);
			el.BeginAnimation(Canvas.TopProperty, null);
			Canvas.SetLeft(el, left);
			Canvas.SetTop(el, top);
			return;
		}
		Duration d = new Duration(TimeSpan.FromMilliseconds(ms));
		CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
		el.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(left, d) { EasingFunction = ease });
		el.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(top, d) { EasingFunction = ease });
	}

	private ZoneCard ZoneMakeCard(string id)
	{
		ZoneCard c = new ZoneCard();
		c.Glass.CornerRadius = new CornerRadius(12.0);
		c.Glass.BorderThickness = new Thickness(1.0);
		c.Glass.Padding = new Thickness(14.0, 12.0, 14.0, 12.0);
		c.Glass.ClipToBounds = true;
		c.Root.Children.Add(c.Glass);
		_zoneEditor?.Attach(c, id);
		_zCanvas.Children.Add(c.Root);
		Panel.SetZIndex(c.Root, 1);
		ZoneTone(c);
		ZoneEditVisual(c);
		return c;
	}

	internal void ZoneFill(ZoneCard c, ZoneItem it, ZoneRect r)
	{
		string eff = r.Eff;
		c.Key = it.Type + "|" + it.Size + "|" + eff + "|" + r.W + "|" + r.H + "|" + it.Ref;
		c.Hero = (it.Type == LaunchZone.HeroType);
		if (c.Hero)
		{
			ZoneAttachHero(c);
		}
		else
		{
			c.Glass.Child = ZoneContent(it, eff, preview: false);
		}
		// 主区域常态不画卡片底(它还是「页面本身」的样子),内容也不裁:启动中多出来的进度行不能被切掉
		c.Glass.ClipToBounds = !c.Hero;
		_zoneEditor?.RefreshTools(c, it, r);
		ZoneTone(c);
		ZoneEditVisual(c);
	}

	internal void ZoneTone(ZoneCard c)
	{
		if (c.Hero)
		{
			// 主区域:常态透明(和 R35 一样是「页面本身」),编辑态给极浅白底 —— 既能接住拖动,又不抢背景
			c.Glass.Background = ((_zMode != 0) ? White(10) : Brushes.Transparent);
			c.Glass.BorderBrush = Brushes.Transparent;
			return;
		}
		if (_onImage)
		{
			c.Glass.Background = ZWg;
			c.Glass.BorderBrush = W14;
			c.Glass.SetValue(TextElement.ForegroundProperty, W100);
		}
		else
		{
			c.Glass.SetResourceReference(Border.BackgroundProperty, "B.Paper");
			c.Glass.SetResourceReference(Border.BorderBrushProperty, "B.Line");
			c.Glass.SetResourceReference(TextElement.ForegroundProperty, "B.Ink");
		}
	}

	internal void ZoneEditVisual(ZoneCard c)
	{
		if (_zoneEditor != null)
			_zoneEditor.ZoneEditVisual(c);
		else if (c.Hero)
		{
			c.Glass.BorderThickness = new Thickness(0.0);
			c.Glass.Padding = new Thickness(0.0);
		}
	}

	internal static void ZFade(UIElement el, double to, int ms, bool collapseAtZero)
	{
		if (!Motion.Enabled)
		{
			el.BeginAnimation(UIElement.OpacityProperty, null);
			el.Opacity = to;
			if (collapseAtZero && to <= 0.0)
			{
				el.Visibility = Visibility.Collapsed;
			}
			return;
		}
		DoubleAnimation a = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(ms))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
		if (collapseAtZero && to <= 0.0)
		{
			a.Completed += delegate
			{
				if (el.Opacity <= 0.01)
				{
					el.Visibility = Visibility.Collapsed;
				}
			};
		}
		el.BeginAnimation(UIElement.OpacityProperty, a);
	}

	internal void ZToast(string msg)
	{
		if (_zToast == null)
		{
			return;
		}
		_zToastText.Text = msg;
		_zToast.Opacity = 1.0;
		_zToastT.Y = 0.0;
		if (_zToastTimer == null)
		{
			_zToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800.0) };
			_zToastTimer.Tick += delegate
			{
				_zToastTimer.Stop();
				ZFade(_zToast, 0.0, 200, collapseAtZero: false);
				_zToastT.Y = 8.0;
			};
		}
		_zToastTimer.Stop();
		_zToastTimer.Start();
	}

	// .b:30 高、圆角 8、左右 12、13 号;kind 0 普通 / 1 soft(添加)/ 2 pri(完成)/ 3 ic(⋯ 30×30)
	internal Border ZBarBtn(string? text, string? icon, int kind, Action click)
	{
		StackPanel content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
		if (icon != null)
		{
			bool fill = icon == IcoMore;
			content.Children.Add(fill ? ZIcon(null, 14.0, icon) : ZIcon(icon, 13.0));
		}
		if (text != null)
		{
			TextBlock t = ZText(text, 13.0, kind == 1 || kind == 2);
			if (icon != null)
			{
				t.Margin = new Thickness(6.0, 0.0, 0.0, 0.0);
			}
			content.Children.Add(t);
		}
		Border b = new Border
		{
			Height = 30.0,
			CornerRadius = new CornerRadius(8.0),
			BorderThickness = new Thickness(1.0),
			Padding = (kind == 3) ? new Thickness(0.0) : new Thickness(12.0, 0.0, 12.0, 0.0),
			Cursor = Cursors.Hand,
			Child = content
		};
		if (kind == 3)
		{
			b.Width = 30.0;
		}
		Action tone = delegate
		{
			bool hover = b.IsMouseOver;
			switch (kind)
			{
			case 1:
				b.Background = hover ? AccentA(255) : AccentA(31);
				b.BorderBrush = AccentA(82);
				b.SetValue(TextElement.ForegroundProperty, hover ? W100 : AccentA(255));
				break;
			case 2:
				b.Background = AccentA(255);
				b.BorderBrush = AccentA(255);
				b.SetValue(TextElement.ForegroundProperty, W100);
				b.Opacity = hover ? 0.94 : 1.0;
				break;
			default:
				b.Background = hover ? ZPaperHover : ZPaper2;
				b.BorderBrush = ZLine;
				b.SetValue(TextElement.ForegroundProperty, ZInk);
				break;
			}
		};
		tone();
		b.MouseEnter += delegate
		{
			tone();
		};
		b.MouseLeave += delegate
		{
			tone();
		};
		b.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true;
			click();
		};
		return b;
	}

	// ————— 组件内容(效果图 content()) —————

	internal FrameworkElement ZoneContent(ZoneItem it, string es, bool preview)
	{
		try
		{
			switch (it.Type)
			{
			case LaunchZone.HeroType:
				// 真卡片由 ZoneFill 直接把主区域搬进来;这里只给组件库缩略图一个示意
				return ZHeroPreview();
			case "play":
				return ZPlay(es);
			case "server":
				return ZServer(es, preview);
			case "short":
				return ZShort(es, preview);
			case "note":
				return ZNote(it, es, preview);
			case "clock":
				return ZClockContent(es);
			case "shots":
				return ZShots(es);
			case "tasks":
				return ZTasks(es);
			case "log":
				return ZLogContent(es);
			case LaunchZone.TypeRef:
				return _zoneEditor?.BuildWidget(it, es, preview) ?? ZLabel(it.Type);
			}
		}
		catch (Exception ex)
		{
			return ZStack(ZLabel(ZName(it)), ZSub(I18n.L("组件暂时不可用：") + ex.Message));
		}
		return ZStack(ZLabel(it.Type));
	}

	// .lb:12 号、68% 不透明、单行省略
	internal static TextBlock ZLabel(string text)
	{
		TextBlock t = ZText(text, 12.0);
		t.Opacity = 0.68;
		t.TextTrimming = TextTrimming.CharacterEllipsis;
		return t;
	}

	/// <summary>组件库里「主区域」的缩略图内容(真卡片不经过这里,由 ZoneFill 直接搬英雄区)。</summary>
	private static FrameworkElement ZHeroPreview()
	{
		return ZStack(ZLabel(I18n.L("主区域")), ZBig(I18n.L("启动游戏"), null, xl: false));
	}

	// .big:21 号 800、行高 1.3;xl = 34 号、行高 1.2;small:13 号 400、70%
	private static TextBlock ZBig(string num, string? small, bool xl)
	{
		TextBlock t = new TextBlock { FontSize = xl ? 34.0 : 21.0, FontWeight = FontWeights.ExtraBold, LineHeight = xl ? 40.8 : 27.3, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextTrimming = TextTrimming.CharacterEllipsis };
		t.Inlines.Add(new Run(num));
		if (!string.IsNullOrEmpty(small))
		{
			t.Inlines.Add(new Run(small) { FontSize = 13.0, FontWeight = FontWeights.Normal, Foreground = new SolidColorBrush(Color.FromArgb(179, 255, 255, 255)) });
		}
		return t;
	}

	private static TextBlock ZSub(string text)
	{
		TextBlock t = ZText(text, 12.0);
		t.Opacity = 0.62;
		t.TextTrimming = TextTrimming.CharacterEllipsis;
		return t;
	}

	private static TextBlock ZMid(string text)
	{
		TextBlock t = ZText(text, 15.0, bold: true);
		t.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
		t.TextWrapping = TextWrapping.Wrap;
		return t;
	}

	private static StackPanel ZStack(params UIElement[] kids)
	{
		StackPanel s = new StackPanel();
		foreach (UIElement k in kids)
		{
			if (k is FrameworkElement f && s.Children.Count > 0 && f.Margin.Top == 0.0)
			{
				f.Margin = new Thickness(f.Margin.Left, 2.0, f.Margin.Right, f.Margin.Bottom);
			}
			s.Children.Add(k);
		}
		return s;
	}

	private FrameworkElement ZPlay(string es)
	{
		WeekPlay wp = _zWeek;
		KeyValuePair<string, string> big = LaunchZone.HoursText(wp.ThisWeek);
		string unit = " " + I18n.L(big.Value);
		if (!TipCL.Core.Launcher.Playtime.SummaryAvailable) return ZLabel(TipCL.Core.Launcher.Playtime.SummaryLabel);
		string label = TipCL.Core.Launcher.Playtime.FilteredSummary ? I18n.L("本周游戏时长（已筛选）") : I18n.L("本周游戏时长");
		double d = wp.ThisWeek - wp.LastWeek;
		KeyValuePair<string, string> dt = LaunchZone.HoursText(Math.Abs(d));
		string diff = (Math.Abs(d) < 1.0 / 60.0) ? I18n.L("和上周一样") : ((d > 0.0) ? I18n.L("比上周多 {0} {1}", dt.Key, I18n.L(dt.Value)) : I18n.L("比上周少 {0} {1}", dt.Key, I18n.L(dt.Value)));
		if (es == LaunchZone.Small)
		{
			string shortDiff = (Math.Abs(d) < 1.0 / 60.0) ? I18n.L("和上周一样") : ((d > 0.0) ? I18n.L("比上周多 {0}", dt.Key) : I18n.L("比上周少 {0}", dt.Key));
			return ZStack(ZLabel(label), ZBig(big.Key, unit + " · " + shortDiff, xl: false));
		}
		if (es == LaunchZone.Medium)
		{
			Grid g = new Grid();
			g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
			g.Children.Add(ZStack(ZLabel(label), ZBig(big.Key, unit, xl: false), ZSub(diff)));
			FrameworkElement bars = ZBars(62.0);
			Grid.SetRow(bars, 1);
			g.Children.Add(bars);
			return g;
		}
		StackPanel left = ZStack(ZLabel(label), ZBig(big.Key, unit, xl: true), ZSub(diff));
		if (!string.IsNullOrEmpty(wp.Top))
		{
			TextBlock top = ZSub(I18n.L("玩得最多：{0}", wp.Top!));
			top.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
			left.Children.Add(top);
		}
		left.VerticalAlignment = VerticalAlignment.Center;
		Grid hz = new Grid();
		hz.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		hz.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16.0) });
		hz.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		hz.Children.Add(left);
		FrameworkElement b = ZBars(118.0);
		// 4×2:柱状图和左边文字一起垂直居中(原来贴底,上方空一大块)
		b.VerticalAlignment = VerticalAlignment.Center;
		hz.VerticalAlignment = VerticalAlignment.Center;
		Grid.SetColumn(b, 2);
		hz.Children.Add(b);
		return hz;
	}

	// .bars:7 根柱(周一 … 周日),间距 6,柱高 = 当天 / 本周最多(最低 4%);今天主题色,今天之后虚线占位 28%
	private FrameworkElement ZBars(double h)
	{
		WeekPlay wp = _zWeek;
		double max = wp.Hours.Where((double? v) => v.HasValue).Select((double? v) => v!.Value).DefaultIfEmpty(0.0).Max();
		Grid g = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
		string days = I18n.L("一二三四五六日");
		for (int i = 0; i < 7; i++)
		{
			if (i > 0)
			{
				g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6.0) });
			}
			g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			double? v = wp.Hours[i];
			Grid bt = new Grid { Height = h };
			FrameworkElement bar;
			if (!v.HasValue)
			{
				bar = new Rectangle { RadiusX = 4.0, RadiusY = 4.0, Stroke = White(77), StrokeThickness = 1.0, StrokeDashArray = new DoubleCollection { 3.0, 3.0 }, Height = h * 0.28 };
			}
			else
			{
				double pct = (max > 0.0) ? Math.Max(0.04, v.Value / max) : 0.04;
				bar = new Border { CornerRadius = new CornerRadius(4.0), Height = Math.Max(2.0, h * pct), Background = (i == wp.Today) ? AccentA(255) : White(128) };
			}
			bar.VerticalAlignment = VerticalAlignment.Bottom;
			bt.Children.Add(bar);
			TextBlock lab = ZText((days.Length >= 7) ? days.Substring(i, 1) : (i + 1).ToString(), 12.0);
			lab.Opacity = 0.55;
			lab.HorizontalAlignment = HorizontalAlignment.Center;
			lab.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
			lab.LineHeight = 12.0;
			lab.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
			StackPanel bc = new StackPanel();
			bc.Children.Add(bt);
			bc.Children.Add(lab);
			Grid.SetColumn(bc, g.ColumnDefinitions.Count - 1);
			g.Children.Add(bc);
		}
		return g;
	}

	private FrameworkElement ZServer(string es, bool preview)
	{
		ServerRow? s = _zServer;
		ServerPingResult? p = _zPing;
		string name = (s == null) ? I18n.L("服务器状态") : (string.IsNullOrWhiteSpace(s.Name) ? s.Ip : s.Name);
		Ellipse dot = new Ellipse { Width = 7.0, Height = 7.0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0.0, 0.0, 6.0, 0.0) };
		dot.Fill = (p != null) ? ZOk : White(102);
		if (p != null)
		{
			dot.Effect = new DropShadowEffect { BlurRadius = 8.0, ShadowDepth = 0.0, Color = ZOk.Color, Opacity = 1.0 };
		}
		StackPanel lb = new StackPanel { Orientation = Orientation.Horizontal };
		lb.Children.Add(dot);
		TextBlock lt = ZLabel(name);
		lt.Opacity = 1.0;
		lb.Opacity = 0.68;
		lb.Children.Add(lt);
		string status = (s == null) ? I18n.L("还没有服务器") : ((p != null) ? I18n.L("{0} / {1} 在线 · {2} ms", p.Online, p.Max, p.Ms) : ((_zPingState == 1) ? I18n.L("正在连接…") : I18n.L("离线")));
		if (es == LaunchZone.Small || preview && s == null)
		{
			return ZStack(lb, ZMid(status));
		}
		Grid g = new Grid();
		for (int i = 0; i < 5; i++)
		{
			g.RowDefinitions.Add(new RowDefinition { Height = (i == 3) ? new GridLength(1.0, GridUnitType.Star) : GridLength.Auto });
		}
		g.Children.Add(lb);
		FrameworkElement big = (p != null) ? ZBig(p.Online.ToString(), " / " + p.Max + " " + I18n.L("在线"), xl: false) : (FrameworkElement)ZMid(status);
		big.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
		Grid.SetRow(big, 1);
		g.Children.Add(big);
		if (s != null)
		{
			TextBlock mono = ZSub(s.Ip + ":" + s.Port + ((p != null) ? (" · " + p.Ms + " ms") : ""));
			mono.FontFamily = ZMono;
			mono.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
			Grid.SetRow(mono, 2);
			g.Children.Add(mono);
		}
		if (p != null && p.Sample.Count > 0)
		{
			StackPanel heads = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0.0, 8.0, 0.0, 0.0), VerticalAlignment = VerticalAlignment.Top };
			foreach (string n in p.Sample.Take(5))
			{
				heads.Children.Add(new Border
				{
					Width = 24.0,
					Height = 24.0,
					CornerRadius = new CornerRadius(12.0),
					Background = White(51),
					BorderBrush = ZHeadLine,
					BorderThickness = new Thickness(1.5),
					Margin = new Thickness(0.0, 0.0, -6.0, 0.0),
					Child = new TextBlock { Text = n.Substring(0, 1).ToUpperInvariant(), FontSize = 12.0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
				});
			}
			int more = Math.Max(0, p.Online - Math.Min(5, p.Sample.Count));
			if (more > 0)
			{
				TextBlock em = ZText("+" + more, 12.0);
				em.Opacity = 0.6;
				em.Margin = new Thickness(12.0, 0.0, 0.0, 0.0);
				em.VerticalAlignment = VerticalAlignment.Center;
				heads.Children.Add(em);
			}
			Grid.SetRow(heads, 3);
			g.Children.Add(heads);
		}
		Border join = new Border
		{
			Height = 30.0,
			CornerRadius = new CornerRadius(8.0),
			Background = AccentA(255),
			Cursor = Cursors.Hand,
			Child = new TextBlock { Text = (s == null) ? I18n.L("添加服务器") : I18n.L("加入服务器"), FontSize = 13.0, FontWeight = FontWeights.Bold, Foreground = W100, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
		};
		if (!preview)
		{
			join.MouseLeftButtonUp += delegate
			{
				ZJoinServer();
			};
		}
		Grid.SetRow(join, 4);
		g.Children.Add(join);
		return g;
	}

	private void ZJoinServer()
	{
		ServerRow? s = _zServer;
		if (s == null)
		{
			PageBase.Win?.Navigate("servers");
			return;
		}
		_server.Text = s.Ip + ":" + s.Port;
		PageBase.Run(LaunchAsync, I18n.L("启动失败"));
	}

	private FrameworkElement ZShort(string es, bool preview)
	{
		int n = (es == LaunchZone.Small) ? 3 : 4;
		Tuple<string, string, string>[] all = new Tuple<string, string, string>[4]
		{
			Tuple.Create(IcoMods, I18n.L("模组"), "mods"),
			Tuple.Create(IcoCam, I18n.L("截图"), "screenshots"),
			Tuple.Create(IcoLog, I18n.L("日志"), "logs"),
			Tuple.Create(IcoSave, I18n.L("存档"), "saves")
		};
		UniformGrid g = new UniformGrid { Columns = (es == LaunchZone.Small) ? 3 : ((es == LaunchZone.Medium) ? 2 : 4), Margin = new Thickness(-3.0) };
		foreach (Tuple<string, string, string> t in all.Take(n))
		{
			StackPanel sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
			FrameworkElement ic = ZIcon(t.Item1, 18.0);
			ic.HorizontalAlignment = HorizontalAlignment.Center;
			sp.Children.Add(ic);
			TextBlock lab = ZText(t.Item2, 12.0);
			lab.HorizontalAlignment = HorizontalAlignment.Center;
			lab.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
			sp.Children.Add(lab);
			Border tile = new Border { CornerRadius = new CornerRadius(8.0), Margin = new Thickness(3.0), Background = _onImage ? White(20) : (Brush)Brushes.Transparent, Cursor = Cursors.Hand, Child = sp };
			if (!_onImage)
			{
				tile.SetResourceReference(Border.BackgroundProperty, "B.Hover");
			}
			string sub = t.Item3;
			if (!preview)
			{
				tile.MouseEnter += delegate
				{
					if (_onImage)
					{
						tile.Background = White(41);
					}
				};
				tile.MouseLeave += delegate
				{
					if (_onImage)
					{
						tile.Background = White(20);
					}
				};
				tile.MouseLeftButtonUp += delegate
				{
					ZOpenSub(sub);
				};
			}
			g.Children.Add(tile);
		}
		return g;
	}

	// 快捷入口:当前实例(版本隔离时优先 versions/<版本>/ 下)的 mods / screenshots / logs / saves,不存在就建
	private void ZOpenSub(string sub)
	{
		try
		{
			string inst = _inst.Str();
			string root = _instances.FirstOrDefault((InstanceInfo x) => x.Name == inst)?.Path ?? "";
			if (root.Length == 0)
			{
				ZToast(I18n.L("先选一个实例"));
				return;
			}
			string ver = _ver.Str();
			string iso = string.IsNullOrEmpty(ver) ? "" : System.IO.Path.Combine(root, "versions", ver, sub);
			string dir = (iso.Length > 0 && System.IO.Directory.Exists(iso)) ? iso : System.IO.Path.Combine(root, sub);
			System.IO.Directory.CreateDirectory(dir);
			Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
		}
		catch (Exception ex)
		{
			ZToast(I18n.L("打不开文件夹：") + ex.Message);
		}
	}

	private FrameworkElement ZNote(ZoneItem it, string es, bool preview)
	{
		string text = it.Text ?? PageBase.Win?.Prefs.Notes ?? "";
		bool one = es == LaunchZone.Small;
		TextBlock lb = ZLabel(I18n.L("便签"));
		if (preview)
		{
			TextBlock nt = ZText((text.Length > 0) ? text : I18n.L("周六晚上和小林联机，记得先装好光影包"), 13.0);
			nt.TextWrapping = one ? TextWrapping.NoWrap : TextWrapping.Wrap;
			nt.TextTrimming = TextTrimming.CharacterEllipsis;
			nt.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
			return ZStack(lb, nt);
		}
		TextBox box = new TextBox
		{
			Style = null,
			Text = text,
			FontSize = 13.0,
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0.0),
			Padding = new Thickness(0.0),
			Margin = new Thickness(-2.0, 2.0, 0.0, 0.0),
			AcceptsReturn = !one,
			TextWrapping = one ? TextWrapping.NoWrap : TextWrapping.Wrap,
			VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
			FocusVisualStyle = null
		};
		if (_onImage)
		{
			box.Foreground = W100;
			box.CaretBrush = W100;
		}
		else
		{
			box.SetResourceReference(Control.ForegroundProperty, "B.Ink");
			box.SetResourceReference(TextBoxBase.CaretBrushProperty, "B.Ink");
		}
		TextBlock ph = ZText(I18n.L("随手记点什么…"), 13.0);
		ph.Opacity = 0.45;
		ph.IsHitTestVisible = false;
		ph.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
		ph.Visibility = (text.Length == 0) ? Visibility.Visible : Visibility.Collapsed;
		box.TextChanged += delegate
		{
			ph.Visibility = (box.Text.Length == 0) ? Visibility.Visible : Visibility.Collapsed;
		};
		string id = it.Id;
		box.LostFocus += delegate
		{
			ZSaveNote(id, box.Text);
		};
		Grid g = new Grid();
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
		g.Children.Add(lb);
		Grid.SetRow(box, 1);
		Grid.SetRow(ph, 1);
		g.Children.Add(box);
		g.Children.Add(ph);
		return g;
	}

	private void ZSaveNote(string id, string text)
	{
		ZoneItem? it = _zItems.FirstOrDefault((ZoneItem i) => i.Id == id);
		if (it == null || PageBase.Win == null)
		{
			return;
		}
		if (it.Text == null)
		{
			// 旧版启动页那张便签:继续写 UiPrefs.Notes(和以前一样),不碰组件区存档
			if (PageBase.Win.Prefs.Notes != text)
			{
				PageBase.Win.Prefs.Notes = text;
				_notes.Text = text;
				PageBase.Win.SaveUiPrefs();
			}
			return;
		}
		if (it.Text == text)
		{
			return;
		}
		it.Text = text;
		_zoneEditor?.SaveNote();
	}

	private FrameworkElement ZClockContent(string es)
	{
		DateTime now = DateTime.Now;
		string t = now.ToString("HH:mm");
		string d = I18n.L("{0}月{1}日 周{2}", now.Month, now.Day, I18n.L("日一二三四五六").Substring((int)now.DayOfWeek, 1));
		if (es == LaunchZone.Small)
		{
			return ZStack(ZBig(t, null, xl: false), ZSub(d));
		}
		Grid g = new Grid();
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
		g.Children.Add(ZLabel(I18n.L("本地时间")));
		StackPanel mid = ZStack(ZBig(t, null, xl: true), ZSub(d));
		mid.VerticalAlignment = VerticalAlignment.Center;
		Grid.SetRow(mid, 1);
		g.Children.Add(mid);
		return g;
	}

	private FrameworkElement ZShots(string es)
	{
		int n = (es == LaunchZone.Large) ? 6 : 4;
		Grid g = new Grid();
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
		g.Children.Add(ZLabel(I18n.L("最近截图 · 共 {0} 张", _zShotFiles.Count)));
		FrameworkElement body;
		if (_zShotFiles.Count == 0)
		{
			body = ZSub(I18n.L("还没有截图，游戏里按 F2"));
			body.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
		}
		else
		{
			UniformGrid ug = new UniformGrid { Columns = (es == LaunchZone.Large) ? 3 : 2, Margin = new Thickness(-3.0, 3.0, -3.0, -3.0) };
			foreach (string f in _zShotFiles.Take(n))
			{
				Border cell = new Border { CornerRadius = new CornerRadius(8.0), Margin = new Thickness(3.0), Background = White(20) };
				if (_zThumbs.TryGetValue(f, out var bmp))
				{
					cell.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
				}
				string path = f;
				cell.Cursor = Cursors.Hand;
				cell.MouseLeftButtonUp += delegate
				{
					try
					{
						Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
					}
					catch
					{
					}
				};
				ug.Children.Add(cell);
			}
			body = ug;
		}
		Grid.SetRow(body, 1);
		g.Children.Add(body);
		return g;
	}

	private FrameworkElement ZTasks(string es)
	{
		List<TaskRow> list = TaskStore.Rows.Reverse().Take((es == LaunchZone.Small) ? 1 : 4).ToList();
		StackPanel s = ZStack(ZLabel(I18n.L("下载任务")));
		if (list.Count == 0)
		{
			s.Children.Add(ZMid(I18n.L("暂无下载任务")));
			return s;
		}
		foreach (TaskRow t in list)
		{
			Grid row = new Grid { Margin = new Thickness(0.0, (es == LaunchZone.Small) ? 4.0 : 6.0, 0.0, 0.0) };
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			TextBlock title = ZText(t.Title, 13.0, es == LaunchZone.Small);
			title.TextTrimming = TextTrimming.CharacterEllipsis;
			row.Children.Add(title);
			TextBlock st = ZSub(t.Finished ? (t.Success ? I18n.L("完成") : I18n.L("失败")) : $"{t.Progress:0}%");
			st.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
			st.VerticalAlignment = VerticalAlignment.Center;
			Grid.SetColumn(st, 1);
			row.Children.Add(st);
			s.Children.Add(row);
		}
		return s;
	}

	private FrameworkElement ZLogContent(string es)
	{
		int n = (es == LaunchZone.Small) ? 1 : 9;
		List<string> lines = _logLines.Skip(Math.Max(0, _logLines.Count - n)).ToList();
		StackPanel s = ZStack(ZLabel(I18n.L("游戏日志")));
		if (lines.Count == 0)
		{
			TextBlock none = ZSub(I18n.L("还没有日志，启动游戏后这里显示输出"));
			none.Margin = new Thickness(0.0, 4.0, 0.0, 0.0);
			s.Children.Add(none);
			return s;
		}
		foreach (string l in lines)
		{
			TextBlock t = ZSub(l);
			t.FontFamily = ZMono;
			t.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
			s.Children.Add(t);
		}
		return s;
	}

	// 数据变了只重建受影响的组件内容(正在输入的便签不动)
	private void ZoneRefreshContent(params string[] types)
	{
		if (!_zLoaded)
		{
			return;
		}
		ZonePack p = LaunchZone.PackFit(_zItems, _zCols, _zRowsFit);
		foreach (ZoneItem it in _zItems)
		{
			if (types.Length > 0 && !types.Contains(it.Type) && !(it.Type == LaunchZone.TypeRef && (types.Contains("play") || types.Contains("clock"))))
			{
				continue;
			}
			if (_zEls.TryGetValue(it.Id, out var c) && p.Out.TryGetValue(it.Id, out var r))
			{
				if (c.Glass.IsKeyboardFocusWithin)
				{
					continue;
				}
				ZoneFill(c, it, r);
				ZoneEditVisual(c);
			}
		}
	}

	private DispatcherTimer? _zLogTimer;

	// 游戏日志一秒能来几百行:合并成每 0.5 秒刷新一次「游戏日志」组件
	private void ZoneLogDirty()
	{
		if (!_zLoaded || !_zItems.Any((ZoneItem i) => i.Type == "log"))
		{
			return;
		}
		if (_zLogTimer == null)
		{
			_zLogTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500.0) };
			_zLogTimer.Tick += delegate
			{
				_zLogTimer.Stop();
				ZoneRefreshContent("log");
			};
		}
		if (!_zLogTimer.IsEnabled)
		{
			_zLogTimer.Start();
		}
	}

	// ————— 数据:本周游戏时长 / 第一个服务器 + 延迟 / 最近截图 —————

	private int _weekGeneration;

	private void LaunchPolicyChanged(string capability)
	{
		if (capability == "service.launch.account")
		{
			Dispatcher.BeginInvoke(new Action(() => { if (IsLoaded) _acc.SelectedIndex = -1; }));
			return;
		}
		if (capability is not ("service.playtime" or "service.playtime.summary")) return;
		Dispatcher.BeginInvoke(new Action(() =>
		{
			if (!IsLoaded) return;
			_ = LoadPlaytimeAsync();
			if (capability == "service.playtime.summary") _ = LoadWeekAsync();
		}));
	}

	// A statistics switch must not trigger screenshot scans or server pings.
	private async Task LoadWeekAsync()
	{
		int generation = ++_weekGeneration;
		WeekPlay week;
		try { week = await Task.Run(() => ZReadWeek(DateTime.Now)); }
		catch { week = new WeekPlay(); }
		if (generation != _weekGeneration) return;
		_zWeek = week;
		ZoneRefreshContent("play");
	}

	private async Task ZoneLoadDataAsync()
	{
		int gen = ++_zDataGen;
		await LoadWeekAsync();
		if (gen != _zDataGen) return;
		string inst = _inst.Str();
		string root = _instances.FirstOrDefault((InstanceInfo x) => x.Name == inst)?.Path ?? "";
		string ver = _ver.Str();
		try
		{
			List<string> files = await Task.Run(() => ZListShots(root, ver));
			if (gen != _zDataGen)
			{
				return;
			}
			_zShotFiles = files;
			List<string> need = files.Take(6).Where((string f) => !_zThumbs.ContainsKey(f)).ToList();
			Dictionary<string, BitmapSource> got = await Task.Run(() => ZDecodeThumbs(need));
			foreach (KeyValuePair<string, BitmapSource> kv in got)
			{
				_zThumbs[kv.Key] = kv.Value;
			}
			ZoneRefreshContent("shots");
		}
		catch
		{
		}
		if (string.IsNullOrEmpty(inst))
		{
			return;
		}
		List<ServerRow> servers = (await PageBase.Api.TryCallAsync("list_servers", new { instance = inst }, new List<ServerRow>())) ?? new List<ServerRow>();
		if (gen != _zDataGen)
		{
			return;
		}
		_zServer = servers.FirstOrDefault();
		_zPing = null;
		_zPingState = (_zServer != null) ? 1 : 2;
		ZoneRefreshContent("server");
		if (_zServer != null)
		{
			ServerPingResult? r = await ServerPing.QueryAsync(_zServer.Ip, _zServer.Port);
			if (gen != _zDataGen)
			{
				return;
			}
			_zPing = r;
			_zPingState = 2;
			ZoneRefreshContent("server");
		}
	}

	private static WeekPlay ZReadWeek(DateTime now)
	{
		List<KeyValuePair<string, KeyValuePair<long, long>>> sessions = new List<KeyValuePair<string, KeyValuePair<long, long>>>();
		if (TipCL.Core.Launcher.Playtime.GetAllPlaytime() is TipCL.Core.PyDict all)
		{
			foreach (KeyValuePair<string, object> inst in all)
			{
				if (!(inst.Value is TipCL.Core.PyDict d) || !d.ContainsKey("sessions") || !(d["sessions"] is IEnumerable<object> list))
				{
					continue;
				}
				foreach (object o in list)
				{
					if (o is TipCL.Core.PyDict s && s.ContainsKey("start") && s.ContainsKey("duration"))
					{
						sessions.Add(new KeyValuePair<string, KeyValuePair<long, long>>(inst.Key, new KeyValuePair<long, long>(ZLong(s["start"]), ZLong(s["duration"]))));
					}
				}
			}
		}
		return LaunchZone.Week(sessions, now);
	}

	private static long ZLong(object? o)
	{
		try
		{
			return (o == null) ? 0 : Convert.ToInt64(o, System.Globalization.CultureInfo.InvariantCulture);
		}
		catch
		{
			return 0L;
		}
	}

	private static List<string> ZListShots(string root, string ver)
	{
		List<string> files = new List<string>();
		if (root.Length == 0)
		{
			return files;
		}
		foreach (string dir in new string[2]
		{
			System.IO.Path.Combine(root, "screenshots"),
			string.IsNullOrEmpty(ver) ? "" : System.IO.Path.Combine(root, "versions", ver, "screenshots")
		})
		{
			if (dir.Length == 0 || !System.IO.Directory.Exists(dir))
			{
				continue;
			}
			files.AddRange(System.IO.Directory.EnumerateFiles(dir).Where((string f) => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)));
		}
		return files.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending((string f) => System.IO.File.GetLastWriteTimeUtc(f)).ToList();
	}

	private static Dictionary<string, BitmapSource> ZDecodeThumbs(List<string> files)
	{
		Dictionary<string, BitmapSource> d = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
		foreach (string f in files)
		{
			try
			{
				// Win7 没有 WebP 解码器:统一走 WebpFallback(截图一般是 png,这里只是守规矩)
				byte[] data = System.IO.File.ReadAllBytes(f);
				if (WebpFallback.Decode(data, delegate(byte[] bytes)
				{
					BitmapImage b = new BitmapImage();
					b.BeginInit();
					b.CacheOption = BitmapCacheOption.OnLoad;
					b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
					b.DecodePixelWidth = 200;
					b.StreamSource = new System.IO.MemoryStream(bytes);
					b.EndInit();
					b.Freeze();
					return b;
				}) is BitmapSource bmp)
				{
					d[f] = bmp;
				}
			}
			catch
			{
			}
		}
		return d;
	}

	// ————— 小工具 —————

	internal static SolidColorBrush ZSc(byte a, byte r, byte g, byte b)
	{
		SolidColorBrush brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
		brush.Freeze();
		return brush;
	}

	internal SolidColorBrush AccentA(byte a)
	{
		Color c = (TryFindResource("B.Accent") as SolidColorBrush)?.Color ?? Color.FromRgb(0xC9, 0x40, 0x3F);
		SolidColorBrush b = new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
		b.Freeze();
		return b;
	}

	internal static TextBlock ZText(string text, double size, bool bold = false)
	{
		return new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
	}

	internal static StackPanel ZRow(double gap, params FrameworkElement[] kids)
	{
		StackPanel s = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
		foreach (FrameworkElement k in kids)
		{
			if (s.Children.Count > 0)
			{
				k.Margin = new Thickness(gap, k.Margin.Top, k.Margin.Right, k.Margin.Bottom);
			}
			k.VerticalAlignment = VerticalAlignment.Center;
			s.Children.Add(k);
		}
		return s;
	}

	/// <summary>效果图里的线性图标:16×16 视框、描边 1.6、圆头圆角;颜色跟随继承的前景色。</summary>
	internal static FrameworkElement ZIcon(string? stroke, double size, string? fill = null, double sw = 1.6)
	{
		Canvas c = new Canvas { Width = 16.0, Height = 16.0 };
		Binding fg = new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = RelativeSource.Self };
		if (stroke != null)
		{
			System.Windows.Shapes.Path p = new System.Windows.Shapes.Path
			{
				Data = Geometry.Parse(stroke),
				StrokeThickness = sw,
				StrokeLineJoin = PenLineJoin.Round,
				StrokeStartLineCap = PenLineCap.Round,
				StrokeEndLineCap = PenLineCap.Round
			};
			p.SetBinding(Shape.StrokeProperty, fg);
			c.Children.Add(p);
		}
		if (fill != null)
		{
			System.Windows.Shapes.Path f = new System.Windows.Shapes.Path { Data = Geometry.Parse(fill) };
			f.SetBinding(Shape.FillProperty, new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = RelativeSource.Self });
			c.Children.Add(f);
		}
		return new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, Child = c, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
	}

	// 启动页上的半透明块(新闻条 / AI / 编辑组件):有背景图 = 白色 bg% 底 + line% 描边 + 白字;没有 = 主题纸色(同 Tone)
	internal void ZGlass(Border b, byte bg, byte line, byte hover)
	{
		_zGlass.Add(Tuple.Create(b, bg, line, hover));
		b.MouseEnter += delegate
		{
			ZToneGlass(b, bg, line, hover, on: true);
		};
		b.MouseLeave += delegate
		{
			ZToneGlass(b, bg, line, hover, on: false);
		};
		ZToneGlass(b, bg, line, hover, on: false);
	}

	private void ZToneGlass(Border b, byte bg, byte line, byte hover, bool on)
	{
		if (_onImage)
		{
			b.Background = White(on ? hover : bg);
			b.BorderBrush = White(line);
			b.SetValue(TextElement.ForegroundProperty, W100);
		}
		else
		{
			b.SetResourceReference(Border.BackgroundProperty, on ? "B.Hover" : "B.Paper");
			b.SetResourceReference(Border.BorderBrushProperty, "B.Line");
			b.SetResourceReference(TextElement.ForegroundProperty, "B.Ink");
		}
	}

	private void ZoneToneAll()
	{
		foreach (Tuple<Border, byte, byte, byte> t in _zGlass)
		{
			ZToneGlass(t.Item1, t.Item2, t.Item3, t.Item4, t.Item1.IsMouseOver);
		}
		foreach (ZoneCard c in _zEls.Values)
		{
			ZoneTone(c);
			ZoneEditVisual(c);
		}
		ZoneRefreshContent("short", "server", "note");
	}
}
