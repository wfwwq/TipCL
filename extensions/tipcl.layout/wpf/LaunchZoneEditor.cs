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
using System.Runtime.CompilerServices;
using static TipCL.Pages.LaunchPage;

namespace TipCL.Pages;

/// <summary>Optional WPF launch-grid editor. The launcher owns the factory grid
/// and live game controls; the pack owns all input, history and editing chrome.</summary>
internal sealed class LaunchZoneEditor : ILaunchZoneEditor
{
	private readonly LaunchPage _page;
	private FrameworkElement? _zLibDock;
	private FrameworkElement? _zWpDock;
	private sealed class Adornments
	{
		public Rectangle Dash = new Rectangle();

		public StackPanel Tools = new StackPanel();

		public Border? SizeBtn;

		/// <summary>右下角改大小的把手(编辑态才显示)。</summary>
		public Border Grip = new Border();

		public ScaleTransform Scale = new ScaleTransform(1.0, 1.0);
	}

	private readonly ConditionalWeakTable<ZoneCard, Adornments> _adornments = new();
	private Adornments Tools(ZoneCard card) => _adornments.GetValue(card, _ => new Adornments());

	private const string IcoPencil = "M10.5 2.5 L13.5 5.5 L5.5 13.5 H2.5 V10.5 Z";

	private string _zSavedJson = "";

	// 0 常态 / 1 编辑 / 2 组件库(编辑态 + 左侧抽屉)
	private int _zMode;

	private readonly List<string> _zHist = new List<string>();

	private readonly List<string> _zFut = new List<string>();

	private readonly Canvas _zCells = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };

	private readonly Rectangle _zPh = new Rectangle
	{
		RadiusX = 12.0,
		RadiusY = 12.0,
		StrokeThickness = 1.5,
		StrokeDashArray = new DoubleCollection { 3.0, 2.0 },
		Visibility = Visibility.Collapsed,
		IsHitTestVisible = false
	};

	private Border? _zEditBtn;

	private FrameworkElement? _zBar;

	private Border? _zMenu;

	private Border? _zMoreBtn;

	private Border? _zDrawer;

	private readonly TranslateTransform _zDrawerT = new TranslateTransform(-351.0, 0.0);

	private readonly StackPanel _zLibList = new StackPanel();

	private Border? _zDim;

	private Window? _zKeyWin;

	// 拖动
	private ZoneCard? _zDragCard;

	private string? _zDragId;

	private Point _zDragStart;

	private Vector _zDragOff;

	private bool _zDragStarted;

	private List<ZoneItem>? _zDragOrder;

	/// <summary>拖动开始时被拖组件的显示矩形(格)。</summary>
	private ZoneRect _zDragFrom;

	private int _zDragLastX = -1;

	private int _zDragLastY = -1;

	/// <summary>拖动时落点最多到第几行(看得见的行 / 现有内容下面多一行)。</summary>
	private int _zDragRows = LaunchZone.MaxRows;

	// 右下角改大小
	private ZoneCard? _zRsCard;

	private string? _zRsId;

	private ZoneRect _zRsFrom;

	private bool _zRsStarted;

	private Point _zRsStart;

	private List<ZoneItem>? _zRsList;

	private int _zRsLastW = -1;

	private int _zRsLastH = -1;


	public int Mode => _zMode;

	public LaunchZoneEditor(LaunchPage page, Grid root, Grid host, StackPanel foot)
	{
		_page = page;
		_zPh.Fill = _page.AccentA(61);
		_zPh.Stroke = _page.AccentA(255);
		host.Children.Insert(0, _zCells);
		_page.ZoneCanvas.Children.Add(_zPh);
		Panel.SetZIndex(_zPh, 0);
		_zEditBtn = new Border
		{
			Height = 28.0,
			CornerRadius = new CornerRadius(8.0),
			Padding = new Thickness(10.0, 0.0, 10.0, 0.0),
			BorderThickness = new Thickness(1.0),
			Opacity = 0.7,
			Cursor = Cursors.Hand,
			Child = ZRow(6.0, ZIcon(IcoPencil, 13.0), ZText(I18n.L("编辑组件"), 12.0))
		};
		_page.ZGlass(_zEditBtn, 31, 51, 56);
		_zEditBtn.MouseEnter += delegate
		{
			_zEditBtn.Opacity = 1.0;
		};
		_zEditBtn.MouseLeave += delegate
		{
			_zEditBtn.Opacity = 0.7;
		};
		_zEditBtn.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true;
			ZoneBeginEdit();
		};
		foot.Children.Add(_zEditBtn);
		_zDim = new Border { Background = ZDim, IsHitTestVisible = false, Opacity = 0.0, Visibility = Visibility.Collapsed };
		_zBar = BuildZoneBar();
		_zBar.HorizontalAlignment = HorizontalAlignment.Left;
		_zBar.VerticalAlignment = VerticalAlignment.Top;
		_zBar.Margin = new Thickness(24.0, 14.0, 0.0, 0.0);
		_zBar.Visibility = Visibility.Collapsed;
		_zDrawer = BuildZoneDrawer();
		root.Children.Add(_zDim);
		Panel.SetZIndex(_zDim, 1);
		root.Children.Add(_zBar);
		Panel.SetZIndex(_zBar, 25);
		root.Children.Add(_zDrawer);
		Panel.SetZIndex(_zDrawer, 30);
		root.PreviewMouseDown += delegate(object _, MouseButtonEventArgs e)
		{
			if (_zMenu != null && _zMenu.Visibility == Visibility.Visible && e.OriginalSource is DependencyObject d && !InsideZone(d, _zMenu) && (_zMoreBtn == null || !InsideZone(d, _zMoreBtn)))
			{
				_zMenu.Visibility = Visibility.Collapsed;
			}
		};
		// 右键:常态「编辑组件」,编辑态「完成」(右下角按钮之外的第二个入口)
		ContextMenu cm = new ContextMenu();
		root.ContextMenu = cm;
		root.ContextMenuOpening += delegate(object _, ContextMenuEventArgs e)
		{
			if (e.OriginalSource is DependencyObject d && (InsideZone(d, _page.TitleRow!) || (_zDrawer != null && InsideZone(d, _zDrawer))))
			{
				e.Handled = true;
				return;
			}
			cm.Items.Clear();
			MenuItem mi = new MenuItem { Header = (_zMode == 0) ? I18n.L("编辑组件") : I18n.L("完成") };
			mi.Click += delegate
			{
				if (_zMode == 0)
				{
					ZoneBeginEdit();
				}
				else
				{
					ZoneSetMode(0);
				}
			};
			cm.Items.Add(mi);
		};
	}

	/// <summary>
	/// 存档里有新格式(UiPrefs.LaunchZone)就用;没有 → 从旧版启动页区块读时推导(旧存档一个字节不动,
	/// 编辑器「完成」时有改动才写新格式;和 R34 l3 的 canvas 读时推导同一原则)。
	/// </summary>
	public List<ZoneItem> LoadZoneItems()
	{
		List<ZoneItem>? saved = LaunchZoneEditing.FromJson(AppServices.Window?.Prefs.LaunchZone);
		if (saved != null)
		{
			return saved;
		}
		List<KeyValuePair<string, bool>>? legacy = null;
		try
		{
			LayoutV2 doc = LayoutStoreV2.Load();
			if (doc.Layout?.Pages != null && doc.Layout.Pages.TryGetValue("launch", out var page) && page?.Blocks != null)
			{
				legacy = page.Blocks.Where((BlockLayout b) => b != null).Select((BlockLayout b) => new KeyValuePair<string, bool>(b.Id ?? "", b.Hidden)).ToList();
			}
		}
		catch
		{
			legacy = null;
		}
		return LaunchZoneEditing.FromLegacy(legacy, RefTypeOf);
	}

	public void SaveNote()
	{
		// 第二张起的便签是编辑器里加的,组件区已经是新格式:文字随存档一起写
		if (_zMode == 0 && AppServices.Window != null && LaunchZoneEditing.FromJson(AppServices.Window.Prefs.LaunchZone) != null)
		{
			string json = LaunchZoneEditing.ToJson(_page.ZoneItems);
			AppServices.Window.Prefs.LaunchZone = json;
			AppServices.Window.SaveUiPrefs();
		}
	}

	private static string? RefTypeOf(string refId)
	{
		try
		{
			return WidgetRegistry.FindWidget(refId)?.Type;
		}
		catch
		{
			return null;
		}
	}

	public string WidgetTitle(string? refId)
	{
		try
		{
			WidgetDef? w = (refId != null) ? WidgetRegistry.FindWidget(refId) : null;
			if (w != null && !string.IsNullOrWhiteSpace(w.Title))
			{
				return w.Title;
			}
		}
		catch
		{
		}
		return I18n.L("自建组件");
	}

	public FrameworkElement BuildWidget(ZoneItem it, string es, bool preview)
	{
		string refId = it.Ref ?? "";
		string? wt = RefTypeOf(refId);
		if (wt == "playtime" || wt == "clock")
			return _page.ZoneContent(new ZoneItem { Type = wt == "playtime" ? "play" : "clock" }, es, preview);
		object? built = null;
		if (refId.StartsWith("plugin:", StringComparison.Ordinal))
		{
			built = PluginBlocks.Build(refId, "launch");
		}
		else
		{
			WidgetDef? w = WidgetRegistry.FindWidget(refId);
			built = (w != null) ? WidgetUI.Build(w, "launch") : WidgetUI.MissingWidget(refId);
		}
		Grid g = new Grid();
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
		g.Children.Add(ZLabel(WidgetTitle(refId)));
		if (built is UIElement el && !preview)
		{
			Border host = new Border { ClipToBounds = true, Margin = new Thickness(0.0, 4.0, 0.0, 0.0), Child = el };
			Grid.SetRow(host, 1);
			g.Children.Add(host);
		}
		return g;
	}

	public void EnsureCells(int rows)
	{
		if (_zMode != 0 && _zCells.Children.Count != rows * Math.Max(1, _page.ZoneColumns))
			ZoneDrawCells(rows);
	}

	/// <summary>编辑态底纹:每格一个虚线圆角框(看得见的行都画上)。</summary>
	private void ZoneDrawCells(int rows)
	{
		_zCells.Children.Clear();
		for (int y = 0; y < rows; y++)
		{
			for (int x = 0; x < _page.ZoneColumns; x++)
			{
				Rectangle cell = new Rectangle
				{
					Width = LaunchZone.Col,
					Height = LaunchZone.Row,
					RadiusX = 8.0,
					RadiusY = 8.0,
					Stroke = White(46),
					StrokeThickness = 1.0,
					StrokeDashArray = new DoubleCollection { 3.0, 3.0 }
				};
				Canvas.SetLeft(cell, LaunchZone.Px(x));
				Canvas.SetTop(cell, LaunchZone.Py(y));
				_zCells.Children.Add(cell);
			}
		}
	}


	public void Attach(ZoneCard c, string id)
	{
		var controls = Tools(c);
		controls.Dash.RadiusX = 12.0;
		controls.Dash.RadiusY = 12.0;
		controls.Dash.StrokeThickness = 1.5;
		controls.Dash.StrokeDashArray = new DoubleCollection { 3.0, 2.0 };
		controls.Dash.Stroke = White(128);
		controls.Dash.IsHitTestVisible = false;
		controls.Dash.Visibility = Visibility.Collapsed;
		controls.Tools.Orientation = Orientation.Horizontal;
		controls.Tools.HorizontalAlignment = HorizontalAlignment.Right;
		controls.Tools.VerticalAlignment = VerticalAlignment.Top;
		controls.Tools.Margin = new Thickness(0.0, 6.0, 6.0, 0.0);
		controls.Tools.Visibility = Visibility.Collapsed;
		c.Root.Children.Add(controls.Dash);
		c.Root.Children.Add(controls.Tools);
		// 右下角把手:拖动改大小(按格对齐);两道斜线 + 透明底接住鼠标
		Path gripMark = new Path
		{
			Data = Geometry.Parse("M13 5 L5 13 M13 9 L9 13"),
			Stroke = W100,
			StrokeThickness = 1.6,
			StrokeStartLineCap = PenLineCap.Round,
			StrokeEndLineCap = PenLineCap.Round,
			IsHitTestVisible = false,
			HorizontalAlignment = HorizontalAlignment.Right,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(0.0, 0.0, 3.0, 3.0)
		};
		controls.Grip.Width = 22.0;
		controls.Grip.Height = 22.0;
		controls.Grip.Background = Brushes.Transparent;
		controls.Grip.HorizontalAlignment = HorizontalAlignment.Right;
		controls.Grip.VerticalAlignment = VerticalAlignment.Bottom;
		controls.Grip.Cursor = Cursors.SizeNWSE;
		controls.Grip.ToolTip = I18n.L("拖动改大小");
		controls.Grip.Child = gripMark;
		controls.Grip.Visibility = Visibility.Collapsed;
		controls.Grip.MouseLeftButtonDown += delegate(object _, MouseButtonEventArgs e)
		{
			ZRsDown(c, id, e);
		};
		controls.Grip.MouseMove += delegate(object _, MouseEventArgs e)
		{
			ZRsMove(e);
		};
		controls.Grip.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			if (_zRsCard == c)
			{
				e.Handled = true;
				ZRsEnd(commit: true);
			}
		};
		controls.Grip.LostMouseCapture += delegate
		{
			if (_zRsCard == c)
			{
				ZRsEnd(commit: true);
			}
		};
		c.Root.Children.Add(controls.Grip);
		c.Root.RenderTransformOrigin = new Point(0.5, 0.5);
		c.Root.RenderTransform = controls.Scale;
		c.Root.Tag = id;
		c.Root.MouseLeftButtonDown += ZOnDown;
		c.Root.MouseMove += ZOnMove;
		c.Root.MouseLeftButtonUp += ZOnUp;
		c.Root.LostMouseCapture += delegate
		{
			if (_zDragCard == c)
			{
				ZEndDrag(commit: _zDragStarted);
			}
		};
		c.Root.MouseEnter += delegate
		{
			if (_zMode != 0 && _zDragCard == null)
			{
				controls.Dash.Stroke = W100;
			}
		};
		c.Root.MouseLeave += delegate
		{
			if (_zDragCard == null)
			{
				controls.Dash.Stroke = White(128);
			}
		};
	}

	public void RefreshTools(ZoneCard c, ZoneItem it, ZoneRect r)
	{
		var controls = Tools(c);
		controls.Tools.Children.Clear();
		string[] sizes = LaunchZone.SizesOf(it, RefTypeOf);
		controls.SizeBtn = null;
		if (sizes.Length > 1)
		{
			string id = it.Id;
			controls.SizeBtn = ZToolBtn(ZText(r.W + "×" + r.H, 12.0, bold: true), I18n.L("切换尺寸"), del: false, delegate
			{
				ZoneCycleSize(id);
			});
			controls.Tools.Children.Add(controls.SizeBtn);
		}
		string rid = it.Id;
		Border del = ZToolBtn(ZIcon(IcoClose, 11.0, null, 2.0), I18n.L("移除"), del: true, delegate
		{
			ZoneRemove(rid);
		});
		del.Margin = new Thickness(4.0, 0.0, 0.0, 0.0);
		controls.Tools.Children.Add(del);
	}

	// .tools button:22 高、最小 22 宽、左右 6、圆角 8、92% 白底、墨色 12 号粗体;移除钮悬停变主题色
	private Border ZToolBtn(FrameworkElement child, string tip, bool del, Action click)
	{
		Border b = new Border
		{
			Height = 22.0,
			MinWidth = 22.0,
			Padding = new Thickness(6.0, 0.0, 6.0, 0.0),
			CornerRadius = new CornerRadius(8.0),
			Background = White(235),
			Cursor = Cursors.Hand,
			ToolTip = tip,
			Child = child
		};
		child.HorizontalAlignment = HorizontalAlignment.Center;
		child.VerticalAlignment = VerticalAlignment.Center;
		b.SetValue(TextElement.ForegroundProperty, ZInk);
		b.MouseEnter += delegate
		{
			if (del)
			{
				b.Background = _page.AccentA(255);
				b.SetValue(TextElement.ForegroundProperty, W100);
			}
			else
			{
				b.Background = W100;
			}
		};
		b.MouseLeave += delegate
		{
			b.Background = White(235);
			b.SetValue(TextElement.ForegroundProperty, ZInk);
		};
		b.MouseLeftButtonDown += delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true; // 不触发拖动
		};
		b.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true;
			if (_zMode != 0)
			{
				click();
			}
		};
		return b;
	}

	// 编辑态:1.5 白色 50% 虚线框(悬停纯白)、右上尺寸标签 + 移除;内容不接收鼠标(.win.edit .wg .ct{pointer-events:none})
	public void ZoneEditVisual(ZoneCard c)
	{
		var controls = Tools(c);
		bool edit = _zMode != 0;
		bool drag = _zDragCard == c && _zDragStarted;
		controls.Dash.Visibility = (edit && !drag) ? Visibility.Visible : Visibility.Collapsed;
		controls.Tools.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
		controls.Grip.Visibility = (edit && !drag) ? Visibility.Visible : Visibility.Collapsed;
		c.Root.Cursor = edit ? (drag ? Cursors.SizeAll : Cursors.Hand) : null;
		if (c.Glass.Child is UIElement content)
		{
			// 编辑态内容不接点击(与其它块一致):拖动主区域时不会误触「启动游戏」
			content.IsHitTestVisible = !edit;
		}
		if (c.Hero)
		{
			// 主区域:不压暗、不换边框(它本来就没有卡片底),只留虚线框 + 尺寸标签
			c.Glass.BorderThickness = new Thickness(0.0);
			c.Glass.Padding = new Thickness(0.0);
			_page.ZoneTone(c);
			return;
		}
		if (drag)
		{
			c.Glass.BorderThickness = new Thickness(1.5);
			c.Glass.BorderBrush = _page.AccentA(255);
		}
		else
		{
			c.Glass.BorderThickness = edit ? new Thickness(0.0) : new Thickness(1.0);
			if (!edit)
			{
				_page.ZoneTone(c);
			}
		}
		c.Glass.Padding = edit ? new Thickness(15.0, 13.0, 15.0, 13.0) : new Thickness(14.0, 12.0, 14.0, 12.0);
		if (drag)
		{
			c.Glass.Padding = new Thickness(13.5, 11.5, 13.5, 11.5);
		}
	}

	// ————— 拖动(效果图 onDown / onMove / onUp):跟手、其它组件实时让位、红色虚线框预告落点 —————

	private void ZOnDown(object sender, MouseButtonEventArgs e)
	{
		if (_zMode == 0 || !(sender is Grid root) || !(root.Tag is string id) || !_page.ZoneCards.TryGetValue(id, out var card))
		{
			return;
		}
		_zDragCard = card;
		_zDragId = id;
		_zDragStarted = false;
		_zDragOrder = null;
		_zDragLastX = -1;
		_zDragLastY = -1;
		ZonePack now = LaunchZone.PackFit(_page.ZoneItems, _page.ZoneColumns, _page.VisibleRows);
		if (!now.Out.TryGetValue(id, out _zDragFrom))
		{
			_zDragCard = null;
			_zDragId = null;
			return;
		}
		_zDragRows = Math.Max(_page.VisibleRows, LaunchZone.RowsUsed(now) + 1);
		_zDragStart = e.GetPosition(_page.ZoneCanvas);
		_zDragOff = _zDragStart - new Point(Canvas.GetLeft(root), Canvas.GetTop(root));
		root.CaptureMouse();
		e.Handled = true;
	}

	private void ZOnMove(object sender, MouseEventArgs e)
	{
		if (_zDragCard == null || _zDragId == null || e.LeftButton != MouseButtonState.Pressed)
		{
			return;
		}
		Point pos = e.GetPosition(_page.ZoneCanvas);
		if (!_zDragStarted)
		{
			if ((pos - _zDragStart).Length < 4.0)
			{
				return;
			}
			_zDragStarted = true;
			Panel.SetZIndex(_zDragCard.Root, 20);
			Tools(_zDragCard).Scale.ScaleX = (Tools(_zDragCard).Scale.ScaleY = 1.03);
			_zDragCard.Root.Effect = new DropShadowEffect { BlurRadius = 40.0, ShadowDepth = 18.0, Direction = 270.0, Opacity = 0.45, Color = Colors.Black };
			_zPh.Visibility = Visibility.Visible;
			ZoneEditVisual(_zDragCard);
		}
		double left = pos.X - _zDragOff.X;
		double top = pos.Y - _zDragOff.Y;
		_page.ZMove(_zDragCard.Root, left, top, 0);
		// 落点 = 卡片左上角最近的格子(拖到哪停在哪);被压到的组件往下让,其它组件原地不动
		int tx = (int)Math.Round(left / (LaunchZone.Col + LaunchZone.Gap));
		int ty = (int)Math.Round(top / (LaunchZone.Row + LaunchZone.Gap));
		tx = Math.Max(0, Math.Min(tx, _page.ZoneColumns - _zDragFrom.W));
		ty = Math.Max(0, Math.Min(ty, Math.Min(_zDragRows - 1, LaunchZone.MaxFitRows - _zDragFrom.H)));
		if (tx == _zDragLastX && ty == _zDragLastY)
		{
			return;
		}
		_zDragLastX = tx;
		_zDragLastY = ty;
		if (tx == _zDragFrom.X && ty == _zDragFrom.Y)
		{
			_zDragOrder = null; // 回到原位:不算改动
			_page.ZoneLayout(_page.ZoneItems, _zDragId);
			ZPlaceholder(_zDragFrom);
			return;
		}
		List<ZoneItem>? best = LaunchZoneEditing.Place(_page.ZoneItems, _zDragId, tx, ty, _zDragFrom.W, _zDragFrom.H, _page.ZoneColumns, _page.VisibleRows);
		if (best != null)
		{
			_zDragOrder = best;
			ZonePack p = _page.ZoneLayout(best, _zDragId);
			if (p.Out.TryGetValue(_zDragId, out var r))
			{
				ZPlaceholder(r);
			}
		}
	}

	private void ZPlaceholder(ZoneRect r)
	{
		_zPh.Width = LaunchZone.SpanW(r.W);
		_zPh.Height = LaunchZone.SpanH(r.H);
		_page.ZMove(_zPh, LaunchZone.Px(r.X), LaunchZone.Py(r.Y), double.IsNaN(Canvas.GetLeft(_zPh)) ? 0 : 150);
	}

	// ————— 右下角改大小:按格对齐,实时预览(卡片直接变成对齐后的尺寸,压到的组件往下让) —————

	private void ZRsDown(ZoneCard card, string id, MouseButtonEventArgs e)
	{
		e.Handled = true; // 不触发拖动
		if (_zMode == 0 || _zDragCard != null || _zRsCard != null)
		{
			return;
		}
		ZonePack now = LaunchZone.PackFit(_page.ZoneItems, _page.ZoneColumns, _page.VisibleRows);
		if (!now.Out.TryGetValue(id, out _zRsFrom))
		{
			return;
		}
		_zRsCard = card;
		_zRsId = id;
		_zRsStarted = false;
		_zRsList = null;
		_zRsLastW = _zRsFrom.W;
		_zRsLastH = _zRsFrom.H;
		_zRsStart = e.GetPosition(_page.ZoneCanvas);
		Tools(card).Grip.CaptureMouse();
	}

	private void ZRsMove(MouseEventArgs e)
	{
		if (_zRsCard == null || _zRsId == null || e.LeftButton != MouseButtonState.Pressed)
		{
			return;
		}
		Point pos = e.GetPosition(_page.ZoneCanvas);
		if (!_zRsStarted)
		{
			if ((pos - _zRsStart).Length < 3.0)
			{
				return;
			}
			_zRsStarted = true;
			Panel.SetZIndex(_zRsCard.Root, 20);
		}
		ZoneItem? me = _page.ZoneItems.FirstOrDefault((ZoneItem i) => i.Id == _zRsId);
		if (me == null)
		{
			return;
		}
		double left = LaunchZone.Px(_zRsFrom.X);
		double top = LaunchZone.Py(_zRsFrom.Y);
		int w = (int)Math.Round((pos.X - left + LaunchZone.Gap) / (LaunchZone.Col + LaunchZone.Gap));
		int h = (int)Math.Round((pos.Y - top + LaunchZone.Gap) / (LaunchZone.Row + LaunchZone.Gap));
		int maxW = Math.Max(1, _page.ZoneColumns - _zRsFrom.X);
		w = Math.Max(Math.Min(LaunchZone.MinW(me), maxW), Math.Min(w, maxW));
		h = Math.Max(LaunchZone.MinH(me), Math.Min(h, LaunchZone.MaxFitRows - _zRsFrom.Y));
		if (w == _zRsLastW && h == _zRsLastH)
		{
			return;
		}
		_zRsLastW = w;
		_zRsLastH = h;
		if (w == _zRsFrom.W && h == _zRsFrom.H)
		{
			_zRsList = null;
			_page.ZoneLayout(_page.ZoneItems, null);
			return;
		}
		List<ZoneItem>? next = LaunchZoneEditing.Place(_page.ZoneItems, _zRsId, _zRsFrom.X, _zRsFrom.Y, w, h, _page.ZoneColumns, _page.VisibleRows);
		if (next != null)
		{
			_zRsList = next;
			_page.ZoneLayout(next, null);
		}
	}

	private void ZRsEnd(bool commit)
	{
		ZoneCard? card = _zRsCard;
		List<ZoneItem>? next = _zRsList;
		_zRsCard = null;
		_zRsId = null;
		_zRsList = null;
		_zRsStarted = false;
		_zRsLastW = -1;
		_zRsLastH = -1;
		if (card == null)
		{
			return;
		}
		if (Tools(card).Grip.IsMouseCaptured)
		{
			Tools(card).Grip.ReleaseMouseCapture();
		}
		Panel.SetZIndex(card.Root, 1);
		if (commit && next != null)
		{
			ZPushHist();
			_page.ZoneItems = next;
		}
		_page.ZoneLayout(_page.ZoneItems, null);
	}

	private void ZOnUp(object sender, MouseButtonEventArgs e)
	{
		if (_zDragCard == null)
		{
			return;
		}
		e.Handled = true;
		ZEndDrag(commit: _zDragStarted);
	}

	private void ZEndDrag(bool commit)
	{
		ZoneCard? card = _zDragCard;
		List<ZoneItem>? order = _zDragOrder;
		_zDragCard = null;
		_zDragId = null;
		_zDragOrder = null;
		bool started = _zDragStarted;
		_zDragStarted = false;
		if (card == null)
		{
			return;
		}
		if (card.Root.IsMouseCaptured)
		{
			card.Root.ReleaseMouseCapture();
		}
		Tools(card).Scale.ScaleX = (Tools(card).Scale.ScaleY = 1.0);
		card.Root.Effect = null;
		Panel.SetZIndex(card.Root, 1);
		_zPh.Visibility = Visibility.Collapsed;
		ZoneEditVisual(card);
		if (commit && started && order != null && LaunchZoneEditing.ToJson(order) != LaunchZoneEditing.ToJson(_page.ZoneItems))
		{
			ZPushHist();
			_page.ZoneItems = order;
		}
		_page.ZoneLayout(_page.ZoneItems, null);
	}

	// ————— 撤销 / 重做 / 尺寸 / 移除 / 添加 / 重置 —————

	private void ZPushHist()
	{
		_zHist.Add(LaunchZoneEditing.ToJson(_page.ZoneItems));
		if (_zHist.Count > 50)
		{
			_zHist.RemoveAt(0);
		}
		_zFut.Clear();
	}

	private void ZoneUndo()
	{
		if (_zHist.Count == 0)
		{
			_page.ZToast(I18n.L("没有可撤销的操作"));
			return;
		}
		_zFut.Add(LaunchZoneEditing.ToJson(_page.ZoneItems));
		_page.ZoneItems = LaunchZoneEditing.FromJson(_zHist[_zHist.Count - 1]) ?? _page.ZoneItems;
		_zHist.RemoveAt(_zHist.Count - 1);
		_page.ZoneLayout(_page.ZoneItems, null);
		ZoneRenderLib();
		_page.ZToast(I18n.L("已撤销"));
	}

	private void ZoneRedo()
	{
		if (_zFut.Count == 0)
		{
			_page.ZToast(I18n.L("没有可重做的操作"));
			return;
		}
		_zHist.Add(LaunchZoneEditing.ToJson(_page.ZoneItems));
		_page.ZoneItems = LaunchZoneEditing.FromJson(_zFut[_zFut.Count - 1]) ?? _page.ZoneItems;
		_zFut.RemoveAt(_zFut.Count - 1);
		_page.ZoneLayout(_page.ZoneItems, null);
		ZoneRenderLib();
		_page.ZToast(I18n.L("已重做"));
	}

	private void ZoneCycleSize(string id)
	{
		// 尺寸标签 = 常用预设快捷切换(原地改,压到的组件往下推);任意尺寸用右下角把手拖
		List<ZoneItem>? next = LaunchZoneEditing.CycleSize(_page.ZoneItems, id, _page.ZoneColumns, _page.VisibleRows, RefTypeOf, out var msg);
		if (next == null)
		{
			if (msg == "one")
			{
				_page.ZToast(I18n.L("这个组件只有一种预设尺寸,拖右下角可以自由改大小"));
			}
			return;
		}
		ZPushHist();
		_page.ZoneItems = next;
		_page.ZoneLayout(_page.ZoneItems, null);
	}

	private void ZoneRemove(string id)
	{
		ZoneItem? it = _page.ZoneItems.FirstOrDefault((ZoneItem i) => i.Id == id);
		if (it == null)
		{
			return;
		}
		ZPushHist();
		if (it.Type == LaunchZone.HeroType)
		{
			// 主区域不删项:标记「收起来」(还能从组件库「添加」放回来),位置和尺寸一起留着
			_page.ZoneItems = _page.ZoneItems.Select((ZoneItem i) => (i.Id == id) ? WithHidden(i, hidden: true) : i).ToList();
			_page.ZoneLayout(_page.ZoneItems, null);
			ZoneRenderLib();
			_page.ZToast(I18n.L("已收起「{0}」 · Ctrl+Z 撤销", _page.ZName(it)));
			return;
		}
		_page.ZoneItems = _page.ZoneItems.Where((ZoneItem i) => i.Id != id).ToList();
		_page.ZoneLayout(_page.ZoneItems, null);
		ZoneRenderLib();
		_page.ZToast(I18n.L("已移除「{0}」 · Ctrl+Z 撤销", _page.ZName(it)));
	}

	/// <summary>复制一份并改「收起来」标记(列表按整份替换,撤销栈才干净)。</summary>
	private static ZoneItem WithHidden(ZoneItem it, bool hidden)
	{
		ZoneItem c = it.Clone();
		c.Hidden = hidden;
		return c;
	}

	private void ZoneAdd(string type, string? refId)
	{
		// 主区域收起来过:从组件库点「添加」就是把它放回来(不新建第二项)
		ZoneItem? back = ((type == LaunchZone.HeroType) ? _page.ZoneItems.FirstOrDefault((ZoneItem i) => i.Type == LaunchZone.HeroType && i.Hidden) : null);
		if (back != null)
		{
			ZPushHist();
			_page.ZoneItems = _page.ZoneItems.Select((ZoneItem i) => (i.Id == back.Id) ? WithHidden(i, hidden: false) : i).ToList();
			if (LaunchZoneEditing.IsBaked(_page.ZoneItems))
			{
				// 定格过的布局:放回原来的位置,压到的组件往下推;没有坐标就找首个空位再定格
				ZoneItem? hb = _page.ZoneItems.FirstOrDefault((ZoneItem i) => i.Id == back.Id);
				_page.ZoneItems = (hb != null && hb.HasPos) ? (LaunchZoneEditing.Place(_page.ZoneItems, hb.Id, hb.X!.Value, hb.Y!.Value, hb.W!.Value, hb.H!.Value, _page.ZoneColumns, _page.VisibleRows) ?? _page.ZoneItems) : LaunchZoneEditing.Bake(_page.ZoneItems, _page.ZoneColumns, _page.VisibleRows);
			}
			_page.ZoneLayout(_page.ZoneItems, null);
			ZoneRenderLib();
			if (_page.ZoneCards.TryGetValue(back.Id, out var backCard))
			{
				ZFlash(backCard);
			}
			_page.ZToast(I18n.L("已添加「{0}」", _page.ZName(back)));
			return;
		}
		ZoneItem it;
		if (type == LaunchZone.TypeRef)
		{
			if (refId == null || _page.ZoneItems.Any((ZoneItem i) => i.Ref == refId))
			{
				return;
			}
			it = new ZoneItem { Type = type, Ref = refId, Size = LaunchZoneEditing.SmallestSize(LaunchZone.RefSizes(RefTypeOf(refId))) };
		}
		else
		{
			ZoneType? t = LaunchZone.TypeOf(type);
			if (t == null || (!t.Multi && _page.ZoneItems.Any((ZoneItem i) => i.Type == type && !i.Hidden)))
			{
				return;
			}
			// 主区域加回来用「宽」:它是页面主体,默认不该是半宽
			it = new ZoneItem { Type = type, Size = ((type == LaunchZone.HeroType) ? LaunchZone.HeroWideFill : LaunchZoneEditing.SmallestSize(t.Sizes)) };
			if (type == "note" && _page.ZoneItems.Any((ZoneItem i) => i.Type == "note" && i.Text == null))
			{
				it.Text = ""; // 第二张起自带文字;第一张(旧版启动页那张)继续用 UiPrefs.Notes
			}
		}
		it.Id = LaunchZoneEditing.NewId(_page.ZoneItems);
		// 添加不再有硬失败:行数按需增(只有超过 MaxFitRows 才落到 Over),超出一屏靠滚动条兜住
		ZPushHist();
		_page.ZoneItems = new List<ZoneItem>(_page.ZoneItems) { it };
		if (LaunchZoneEditing.IsBaked(_page.ZoneItems))
		{
			_page.ZoneItems = LaunchZoneEditing.Bake(_page.ZoneItems, _page.ZoneColumns, _page.VisibleRows); // 新组件落在首个空位后马上定格
		}
		_page.ZoneLayout(_page.ZoneItems, null);
		ZoneRenderLib();
		if (_page.ZoneCards.TryGetValue(it.Id, out var card))
		{
			ZFlash(card);
		}
		_page.ZToast(I18n.L("已添加「{0}」", _page.ZName(it)));
	}

	private async void ZFlash(ZoneCard card)
	{
		Color a = _page.AccentA(255).Color;
		card.Root.Effect = new DropShadowEffect { BlurRadius = 30.0, ShadowDepth = 0.0, Color = a, Opacity = 0.9 };
		card.Glass.BorderThickness = new Thickness(2.0);
		card.Glass.BorderBrush = _page.AccentA(255);
		await Task.Delay(900);
		if (_zDragCard != card)
		{
			card.Root.Effect = null;
			ZoneEditVisual(card);
		}
	}

	private void ZoneReset()
	{
		ZPushHist();
		_page.ZoneItems = LaunchZone.Defaults();
		_page.ZoneLayout(_page.ZoneItems, null);
		ZoneRenderLib();
		_page.ZToast(I18n.L("已恢复默认布局 · Ctrl+Z 撤销"));
	}

	// ————— 状态切换(效果图 setMode) —————

	/// <summary>右下「编辑组件」/ 右键 / 设置 → 布局「编辑」/ DevShot --edit 共用的入口。</summary>
	public void ZoneBeginEdit()
	{
		_page.ZoneEnsureLoaded();
		if (_zMode == 0)
		{
			_zSavedJson = LaunchZoneEditing.ToJson(_page.ZoneItems);
			_zHist.Clear();
			_zFut.Clear();
		}
		ZoneSetMode(1);
	}

	/// <summary>打开组件库(DevShot --pop layout-drawer 也走这里)。</summary>
	public void ZoneOpenLibrary()
	{
		ZoneBeginEdit();
		ZoneSetMode(2);
	}

	public void ZoneSetMode(int m)
	{
		if (m == 0 && _zMode != 0)
		{
			if (_zDragCard != null)
			{
				ZEndDrag(commit: false);
			}
			if (_zRsCard != null)
			{
				ZRsEnd(commit: false);
			}
			string json = LaunchZoneEditing.ToJson(_page.ZoneItems);
			if (json != _zSavedJson)
			{
				// 编辑器提交:这时才写新格式(旧版 launch 页区块原样留在布局文档里,不改不删)
				if (AppServices.Window != null)
				{
					AppServices.Window.Prefs.LaunchZone = json;
					AppServices.Window.SaveUiPrefs();
				}
				_zSavedJson = json;
				if (_zHist.Count > 0)
				{
					_page.ZToast(I18n.L("布局已保存"));
				}
			}
		}
		_zMode = m;
		bool edit = m != 0;
		if (_zMenu != null)
		{
			_zMenu.Visibility = Visibility.Collapsed;
		}
		if (_zDim != null)
		{
			_zDim.Visibility = Visibility.Visible;
			ZFade(_zDim, edit ? 1.0 : 0.0, 250, collapseAtZero: true);
		}
		// 主区域不再是固定层:它跟组件一起进编辑态(压暗 / 禁点 / 锁标记都去掉了,由卡片自己的 ZoneEditVisual 管)。
		// 新闻条仍然是固定层,编辑态淡出(底部 AI 条已删除,D-26)。
		foreach (FrameworkElement? f in new FrameworkElement?[1] { _page.NewsCard })
		{
			if (f != null)
			{
				ZFade(f, edit ? 0.0 : 1.0, 200, collapseAtZero: false);
				f.IsHitTestVisible = !edit;
			}
		}
		_zCells.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;
		if (_zEditBtn != null)
		{
			_zEditBtn.Visibility = edit ? Visibility.Collapsed : Visibility.Visible;
		}
		if (_zBar != null)
		{
			_zBar.Visibility = (m == 1) ? Visibility.Visible : Visibility.Collapsed;
		}
		if (_zDrawer != null)
		{
			if (m == 2)
			{
				_zDrawer.Child = _zLibDock;
				ZoneRenderLib();
				_zDrawer.Visibility = Visibility.Visible;
			}
			else if (m == 3)
			{
				_zDrawer.Child = _zWpDock;
				_page.ZoneRenderWallpapers();
				_zDrawer.Visibility = Visibility.Visible;
			}
			ZSlideDrawer(m == 2 || m == 3);
		}
		foreach (ZoneCard c in _page.ZoneCards.Values)
		{
			ZoneEditVisual(c);
		}
		if (_page.ZoneReady)
		{
			_page.ZoneLayout(_page.ZoneItems, null); // 编辑态底部多一行空格子 / 退出时收回
		}
		Window? w = Window.GetWindow(_page);
		if (edit && _zKeyWin == null && w != null)
		{
			_zKeyWin = w;
			w.PreviewKeyDown += ZOnKey;
		}
		else if (!edit && _zKeyWin != null)
		{
			_zKeyWin.PreviewKeyDown -= ZOnKey;
			_zKeyWin = null;
		}
		_page.NotifyLayoutEditing(edit);
	}

	private void ZOnKey(object sender, KeyEventArgs e)
	{
		if (_zMode == 0 || !_page.IsVisible)
		{
			return;
		}
		Key k = (e.Key == Key.System) ? e.SystemKey : e.Key;
		bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
		bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
		if (Keyboard.FocusedElement is TextBoxBase)
		{
			return;
		}
		if (ctrl && k == Key.Z && !shift)
		{
			e.Handled = true;
			ZoneUndo();
		}
		else if (ctrl && (k == Key.Y || (k == Key.Z && shift)))
		{
			e.Handled = true;
			ZoneRedo();
		}
		else if (k == Key.Escape)
		{
			e.Handled = true;
			ZoneSetMode((_zMode == 2 || _zMode == 3) ? 1 : 0);
		}
	}

	private void ZSlideDrawer(bool open)
	{
		double to = open ? 0.0 : -351.0;
		if (!Motion.Enabled)
		{
			_zDrawerT.BeginAnimation(TranslateTransform.XProperty, null);
			_zDrawerT.X = to;
			if (!open && _zDrawer != null)
			{
				_zDrawer.Visibility = Visibility.Collapsed;
			}
			return;
		}
		DoubleAnimation a = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(280))) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
		if (!open)
		{
			a.Completed += delegate
			{
				if (_zMode != 2 && _zMode != 3 && _zDrawer != null)
				{
					_zDrawer.Visibility = Visibility.Collapsed;
				}
			};
		}
		_zDrawerT.BeginAnimation(TranslateTransform.XProperty, a);
	}

	// ————— 编辑条(.ebar:.ebox + .hint + ⋯ 菜单) —————

	private FrameworkElement BuildZoneBar()
	{
		TextBlock h3 = ZText(I18n.L("编辑启动页"), 13.0, bold: true);
		h3.FontWeight = FontWeights.ExtraBold;
		h3.Margin = new Thickness(0.0, 0.0, 8.0, 0.0);
		Border add = _page.ZBarBtn(I18n.L("添加组件"), IcoPlus, 1, delegate
		{
			ZoneSetMode(2);
		});
		Border wallpaper = _page.ZBarBtn(I18n.L("更改壁纸"), IcoImage, 0, delegate
		{
			ZoneSetMode(3);
		});
		Border reset = _page.ZBarBtn(I18n.L("重置"), null, 0, ZoneReset);
		Border done = _page.ZBarBtn(I18n.L("完成"), null, 2, delegate
		{
			ZoneSetMode(0);
		});
		_zMoreBtn = _page.ZBarBtn(null, IcoMore, 3, delegate
		{
			if (_zMenu != null)
			{
				_zMenu.Visibility = (_zMenu.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
			}
		});
		_zMoreBtn.ToolTip = I18n.L("更多");
		StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
		row.Children.Add(h3);
		foreach (Border b in new Border[5] { add, wallpaper, reset, done, _zMoreBtn })
		{
			b.Margin = new Thickness((row.Children.Count > 1) ? 8.0 : 0.0, 0.0, 0.0, 0.0);
			row.Children.Add(b);
		}
		Border ebox = new Border
		{
			CornerRadius = new CornerRadius(12.0),
			Padding = new Thickness(14.0, 8.0, 8.0, 8.0),
			Background = White(247),
			HorizontalAlignment = HorizontalAlignment.Left,
			Effect = new DropShadowEffect { BlurRadius = 30.0, ShadowDepth = 10.0, Direction = 270.0, Opacity = 0.35, Color = Colors.Black },
			Child = row
		};
		ebox.SetValue(TextElement.ForegroundProperty, ZInk);
		h3.VerticalAlignment = VerticalAlignment.Center;
		WrapPanel hint = new WrapPanel { Margin = new Thickness(4.0, 8.0, 0.0, 0.0) };
		hint.SetValue(TextElement.ForegroundProperty, White(184));
		hint.Children.Add(ZText(I18n.L("拖动组件换位置 · 点尺寸标签切换大小 · "), 12.0));
		hint.Children.Add(ZText(I18n.L("拖右下角自由改大小 · "), 12.0));
		hint.Children.Add(ZKbd("Ctrl Z", 0.0));
		hint.Children.Add(ZText(" " + I18n.L("撤销") + " ", 12.0));
		hint.Children.Add(ZKbd("Ctrl Y", 0.0));
		hint.Children.Add(ZText(" " + I18n.L("重做"), 12.0));
		StackPanel menuList = new StackPanel();
		menuList.Children.Add(ZMenuItem(I18n.L("导入布局…"), ZoneImport));
		menuList.Children.Add(ZMenuItem(I18n.L("导出布局…"), ZoneExport));
		menuList.Children.Add(ZMenuItem(I18n.L("复制布局码"), delegate
		{
			try
			{
				Clipboard.SetText(LaunchZoneEditing.ToCode(_page.ZoneItems));
				_page.ZToast(I18n.L("已复制布局码，朋友粘贴到「导入布局」即可"));
			}
			catch
			{
				_page.ZToast(I18n.L("复制失败，剪贴板被占用"));
			}
		}));
		menuList.Children.Add(new Border { Height = 1.0, Background = ZLine, Margin = new Thickness(6.0, 4.0, 6.0, 4.0) });
		menuList.Children.Add(ZMenuItem(I18n.L("放弃这次改动"), delegate
		{
			ZPushHist();
			_page.ZoneItems = LaunchZoneEditing.FromJson(_zSavedJson) ?? _page.ZoneItems;
			_page.ZoneLayout(_page.ZoneItems, null);
			_page.ZToast(I18n.L("已恢复到上次保存的布局"));
		}));
		_zMenu = new Border
		{
			Width = 200.0,
			Padding = new Thickness(6.0),
			CornerRadius = new CornerRadius(12.0),
			Background = Brushes.White,
			Effect = new DropShadowEffect { BlurRadius = 32.0, ShadowDepth = 12.0, Direction = 270.0, Opacity = 0.35, Color = Colors.Black },
			Visibility = Visibility.Collapsed,
			Child = menuList
		};
		_zMenu.SetValue(TextElement.ForegroundProperty, ZInk);
		Canvas menuHost = new Canvas { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
		Canvas.SetRight(_zMenu, 0.0);
		Canvas.SetTop(_zMenu, 46.0);
		menuHost.Children.Add(_zMenu);
		StackPanel v = new StackPanel();
		v.Children.Add(ebox);
		v.Children.Add(hint);
		Grid g = new Grid();
		g.Children.Add(v);
		g.Children.Add(menuHost);
		return g;
	}

	private Border ZMenuItem(string text, Action click)
	{
		Border b = new Border
		{
			CornerRadius = new CornerRadius(8.0),
			Padding = new Thickness(10.0, 7.0, 10.0, 7.0),
			Background = Brushes.Transparent,
			Cursor = Cursors.Hand,
			Child = ZText(text, 13.0)
		};
		b.MouseEnter += delegate
		{
			b.Background = ZPaper2;
		};
		b.MouseLeave += delegate
		{
			b.Background = Brushes.Transparent;
		};
		b.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
		{
			e.Handled = true;
			if (_zMenu != null)
			{
				_zMenu.Visibility = Visibility.Collapsed;
			}
			click();
		};
		return b;
	}

	private void ZoneExport()
	{
		try
		{
			Microsoft.Win32.SaveFileDialog dlg = new Microsoft.Win32.SaveFileDialog
			{
				FileName = "launch.tipcl-layout.json",
				Filter = I18n.L("TipCL 布局") + " (*.tipcl-layout.json)|*.tipcl-layout.json|JSON (*.json)|*.json"
			};
			if (dlg.ShowDialog(Window.GetWindow(_page)) == true)
			{
				System.IO.File.WriteAllText(dlg.FileName, LaunchZoneEditing.ToJson(_page.ZoneItems), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				_page.ZToast(I18n.L("已导出布局"));
			}
		}
		catch (Exception ex)
		{
			_page.ZToast(I18n.L("导出失败：") + ex.Message);
		}
	}

	private void ZoneImport()
	{
		try
		{
			// 先看剪贴板里是不是布局码(「复制布局码」→ 朋友粘贴到「导入布局」),不是就选文件
			string clip = "";
			try
			{
				clip = Clipboard.ContainsText() ? Clipboard.GetText() : "";
			}
			catch
			{
			}
			List<ZoneItem>? items = clip.TrimStart().StartsWith(LaunchZone.CodePrefix, StringComparison.Ordinal) ? LaunchZoneEditing.FromCodeOrJson(clip) : null;
			if (items == null)
			{
				Microsoft.Win32.OpenFileDialog dlg = new Microsoft.Win32.OpenFileDialog
				{
					Filter = I18n.L("TipCL 布局") + " (*.tipcl-layout.json)|*.tipcl-layout.json|JSON (*.json)|*.json|" + I18n.L("所有文件") + "|*.*"
				};
				if (dlg.ShowDialog(Window.GetWindow(_page)) != true)
				{
					return;
				}
				items = LaunchZoneEditing.FromCodeOrJson(System.IO.File.ReadAllText(dlg.FileName));
			}
			if (items == null)
			{
				_page.ZToast(I18n.L("这不是启动页组件布局"));
				return;
			}
			ZPushHist();
			_page.ZoneItems = items;
			_page.ZoneLayout(_page.ZoneItems, null);
			_page.ZToast(I18n.L("已导入布局 · Ctrl+Z 撤销"));
		}
		catch (Exception ex)
		{
			_page.ZToast(I18n.L("导入失败：") + ex.Message);
		}
	}

	// ————— 组件库(.drawer / .lc) —————

	private Border BuildZoneDrawer()
	{
		TextBlock h3 = ZText(I18n.L("组件库"), 15.0, bold: true);
		h3.FontWeight = FontWeights.ExtraBold;
		TextBlock p = ZText(I18n.L("点「添加」放进启动页,想放哪就拖到哪"), 12.0);
		p.Foreground = ZInk3;
		p.Margin = new Thickness(0.0, 2.0, 0.0, 0.0);
		p.TextWrapping = TextWrapping.Wrap;
		StackPanel titles = new StackPanel();
		titles.Children.Add(h3);
		titles.Children.Add(p);
		Border close = _page.ZBarBtn(null, IcoClose, 3, delegate
		{
			ZoneSetMode(1);
		});
		close.ToolTip = I18n.L("关闭");
		close.VerticalAlignment = VerticalAlignment.Top;
		Grid head = new Grid { Margin = new Thickness(16.0, 16.0, 16.0, 12.0) };
		head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		head.Children.Add(titles);
		Grid.SetColumn(close, 1);
		close.Margin = new Thickness(8.0, 0.0, 0.0, 0.0);
		head.Children.Add(close);
		_zLibList.Margin = new Thickness(16.0, 0.0, 16.0, 16.0);
		ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _zLibList };
		DockPanel dock = new DockPanel();
		DockPanel.SetDock(head, Dock.Top);
		dock.Children.Add(head);
		dock.Children.Add(sv);
		_zLibDock = dock;
		_zWpDock = _page.BuildWallpaperDock();
		Border drawer = new Border
		{
			Width = 344.0,
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Stretch,
			Background = Brushes.White,
			RenderTransform = _zDrawerT,
			Visibility = Visibility.Collapsed,
			Effect = new DropShadowEffect { BlurRadius = 40.0, ShadowDepth = 12.0, Direction = 0.0, Opacity = 0.35, Color = Colors.Black },
			Child = dock
		};
		drawer.SetValue(TextElement.ForegroundProperty, ZInk);
		return drawer;
	}

	private void ZoneRenderLib()
	{
		if (_zMode != 2)
		{
			return;
		}
		_zLibList.Children.Clear();
		foreach (ZoneType t in LaunchZone.Types)
		{
			bool used = !t.Multi && _page.ZoneItems.Any((ZoneItem i) => i.Type == t.Key && !i.Hidden);
			string key = t.Key;
			ZoneItem sample = new ZoneItem { Id = "lib-" + t.Key, Type = t.Key, Size = t.Sizes.Contains(LaunchZone.Small) ? LaunchZone.Small : t.Sizes[0] };
			_zLibList.Children.Add(ZLibRow(sample, I18n.L(t.Name), I18n.L(t.Desc), t.Sizes, used, delegate
			{
				ZoneAdd(key, null);
			}));
		}
		// 用户自建的网页 / 按钮 / 快捷方式 / 分隔线组件也能放进组件区(游戏时长 / 时钟 / 便签与上面的内置组件同一种,不重复列)
		try
		{
			foreach (WidgetDef w in WidgetRegistry.AllWidgets())
			{
				if (w.Type == "playtime" || w.Type == "clock" || w.Type == "note")
				{
					continue;
				}
				string refId = LayoutEngine.CustomPrefix + w.Id;
				string[] sizes = LaunchZone.RefSizes(w.Type);
				bool used = _page.ZoneItems.Any((ZoneItem i) => i.Ref == refId && !i.Hidden);
				ZoneItem sample = new ZoneItem { Id = "lib-" + refId, Type = LaunchZone.TypeRef, Ref = refId, Size = LaunchZoneEditing.SmallestSize(sizes) };
				_zLibList.Children.Add(ZLibRow(sample, string.IsNullOrWhiteSpace(w.Title) ? I18n.L("自建组件") : w.Title, I18n.L("你建的组件"), sizes, used, delegate
				{
					ZoneAdd(LaunchZone.TypeRef, refId);
				}));
			}
		}
		catch
		{
		}
	}

	private FrameworkElement ZLibRow(ZoneItem sample, string name, string desc, string[] sizes, bool used, Action add)
	{
		// 缩略图:112×70,截图背景压 45% 暗,中间是按 2×1(没有就第一档)画的真组件,等比缩到 104×62 以内
		Border thumb = new Border { Height = 70.0, CornerRadius = new CornerRadius(8.0), ClipToBounds = true };
		Grid tg = new Grid();
		if (_page.ZoneBackground != null)
		{
			tg.Children.Add(new Rectangle { Fill = new ImageBrush(_page.ZoneBackground) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right, AlignmentY = AlignmentY.Center } });
		}
		else
		{
			tg.Children.Add(new Rectangle { Fill = ZSc(255, 0x1B, 0x22, 0x30) });
		}
		tg.Children.Add(new Rectangle { Fill = ZSc(115, 10, 14, 22) });
		// 主区域有四档(宽 / 半 × 铺满 / 4 行),缩略图按「宽 + 3 行」示意;其它组件按自己的尺寸档
		bool hero = (sample.Type == LaunchZone.HeroType);
		double w = LaunchZone.SpanW(hero ? 4 : LaunchZone.W(sample.Size));
		double h = LaunchZone.SpanH(hero ? 3 : LaunchZone.H(sample.Size));
		double k = Math.Min(104.0 / w, 62.0 / h);
		Border mini = new Border
		{
			Width = w,
			Height = h,
			CornerRadius = new CornerRadius(12.0),
			BorderThickness = new Thickness(1.0),
			Padding = new Thickness(14.0, 12.0, 14.0, 12.0),
			Background = ZWg,
			BorderBrush = W14,
			ClipToBounds = true,
			IsHitTestVisible = false,
			Child = _page.ZoneContent(sample, sample.Size, preview: true)
		};
		mini.SetValue(TextElement.ForegroundProperty, W100);
		tg.Children.Add(new Viewbox { Width = w * k, Height = h * k, Stretch = Stretch.Uniform, Child = mini, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
		thumb.Child = tg;
		StackPanel li = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12.0, 0.0, 12.0, 0.0) };
		li.Children.Add(ZText(name, 13.0, bold: true));
		TextBlock d = ZText(desc, 12.0);
		d.Foreground = ZInk2;
		li.Children.Add(d);
		// 主区域那四档是「宽 / 半 × 铺满 / 4 行」,不是 2×1 这种尺寸 —— 那一档不印尺寸;其它组件照旧
		if (!hero)
		{
			TextBlock dims = ZText(string.Join(" · ", sizes.Select(LaunchZone.DimLabel)), 12.0);
			dims.Foreground = ZInk3;
			dims.FontFamily = ZMono;
			li.Children.Add(dims);
		}
		Border btn = new Border
		{
			Height = 28.0,
			CornerRadius = new CornerRadius(8.0),
			BorderThickness = new Thickness(1.0),
			Padding = new Thickness(12.0, 0.0, 12.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center,
			Child = ZText(used ? I18n.L("已添加") : I18n.L("添加"), 13.0, !used)
		};
		((FrameworkElement)btn.Child).VerticalAlignment = VerticalAlignment.Center;
		if (used)
		{
			btn.Background = Brushes.Transparent;
			btn.BorderBrush = Brushes.Transparent;
			btn.SetValue(TextElement.ForegroundProperty, ZInk3);
		}
		else
		{
			btn.Cursor = Cursors.Hand;
			Action tone = delegate
			{
				btn.Background = btn.IsMouseOver ? _page.AccentA(255) : _page.AccentA(31);
				btn.BorderBrush = _page.AccentA(82);
				btn.SetValue(TextElement.ForegroundProperty, btn.IsMouseOver ? W100 : _page.AccentA(255));
			};
			tone();
			btn.MouseEnter += delegate
			{
				tone();
			};
			btn.MouseLeave += delegate
			{
				tone();
			};
			btn.MouseLeftButtonUp += delegate(object _, MouseButtonEventArgs e)
			{
				e.Handled = true;
				add();
			};
		}
		Grid g = new Grid();
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112.0) });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		g.Children.Add(thumb);
		Grid.SetColumn(li, 1);
		g.Children.Add(li);
		Grid.SetColumn(btn, 2);
		g.Children.Add(btn);
		return new Border
		{
			CornerRadius = new CornerRadius(12.0),
			Padding = new Thickness(8.0),
			Background = ZPaper2,
			Margin = new Thickness(0.0, 0.0, 0.0, 8.0),
			Child = g
		};
	}

	// kbd:等宽 12 号、左右 6(提示行 5)、圆角 8、14% 白底
	private static Border ZKbd(string text, double padY)
	{
		TextBlock t = new TextBlock { Text = text, FontFamily = ZMono, FontSize = 12.0, Foreground = W80 };
		return new Border
		{
			CornerRadius = new CornerRadius(8.0),
			Padding = new Thickness((padY > 0.0) ? 6.0 : 5.0, padY, (padY > 0.0) ? 6.0 : 5.0, padY),
			Background = W14,
			VerticalAlignment = VerticalAlignment.Center,
			Child = t
		};
	}

}
