// 时光机：俯视预览。按操作包围盒画「每列最高的变化方块」，类别上色，红框标出将被回滚的范围；
// 滚轮缩放、左键拖动平移、双击复位。自绘（OnRender + DrawingContext）而不是往 Canvas 里堆子控件：
// 几千列方块也不会堆出几千个 Visual。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;
using TipCL.Services;

namespace TipCL.Pages.Version.TimeMachine;

/// <summary>预览里的一项操作（包围盒 + 可选的变化明细）。</summary>
public sealed class PreviewOperation
{
	/// <summary>会话/操作复合键：不同会话的操作 id 会重名，勾选与明细都按它认。</summary>
	public string Key = "";

	public string Id = "";

	public string Dimension = Dimensions.Overworld;

	public int MinX;

	public int MinZ;

	public int MaxX;

	public int MaxZ;

	public BlockCategory Category = BlockCategory.Other;

	public List<BlockChange> Changes;

	public bool Selected;

	internal Dictionary<long, PreviewColumn> Columns;
}

public readonly struct PreviewColumn
{
	public readonly int Y;

	public readonly BlockCategory Category;

	public PreviewColumn(int y, BlockCategory category)
	{
		Y = y;
		Category = category;
	}
}

/// <summary>类别 → 固定颜色（不跟主题走：预览要看的是方块类别，不是界面配色）。</summary>
public static class TimeMachineColors
{
	private static readonly Dictionary<BlockCategory, SolidColorBrush> Brushes = new Dictionary<BlockCategory, SolidColorBrush>();

	public static SolidColorBrush BrushOf(BlockCategory category)
	{
		if (Brushes.TryGetValue(category, out SolidColorBrush brush))
		{
			return brush;
		}
		brush = new SolidColorBrush(Of(category));
		brush.Freeze();
		Brushes[category] = brush;
		return brush;
	}

	public static Color Of(BlockCategory category)
	{
		return category switch
		{
			BlockCategory.Building => Color.FromRgb(76, 141, 246),
			BlockCategory.Farming => Color.FromRgb(63, 174, 90),
			BlockCategory.Redstone => Color.FromRgb(214, 69, 69),
			BlockCategory.Terrain => Color.FromRgb(160, 120, 80),
			BlockCategory.Decor => Color.FromRgb(184, 95, 203),
			BlockCategory.Entity => Color.FromRgb(224, 138, 46),
			BlockCategory.PlayerData => Color.FromRgb(46, 155, 107),
			_ => Color.FromRgb(138, 138, 138),
		};
	}

	public static string Label(BlockCategory category)
	{
		return category switch
		{
			BlockCategory.Building => I18n.L("建筑"),
			BlockCategory.Farming => I18n.L("农业"),
			BlockCategory.Redstone => I18n.L("红石"),
			BlockCategory.Terrain => I18n.L("地形"),
			BlockCategory.Decor => I18n.L("装饰"),
			BlockCategory.Entity => I18n.L("实体"),
			BlockCategory.PlayerData => I18n.L("玩家数据"),
			_ => I18n.L("其他"),
		};
	}
}


/// <summary>
/// 俯视预览的纯几何：按坐标取每列最高方块并分类。单独放在不继承控件的一层，net8 测试宿主
/// 才能直接调（WPF 的类型在 PresentationFramework 里，测试工程引不到）；界面渲染仍由 TopDownPreview 画。
/// </summary>
public static class TopDownColumns
{
	/// <summary>每列（X,Z）只留 Y 最高的那个变化方块，并按类别上色；状态表里查不到类别时退回操作自己的类别。</summary>
	public static Dictionary<long, PreviewColumn> Build(IEnumerable<BlockChange> changes, BlockStateTable table, BlockCategory fallback)
	{
		Dictionary<long, PreviewColumn> map = new Dictionary<long, PreviewColumn>();
		if (changes == null)
		{
			return map;
		}
		int air = ((table != null) ? table.Air : 0);
		foreach (BlockChange change in changes)
		{
			long key = ((long)change.X << 32) | (uint)change.Z;
			if (map.TryGetValue(key, out PreviewColumn value) && value.Y >= change.Y)
			{
				continue;
			}
			int state = ((change.After == air) ? change.Before : change.After);
			BlockCategory blockCategory = ((table == null) ? fallback : BlockCategories.Classify(table, state));
			map[key] = new PreviewColumn(change.Y, (blockCategory == BlockCategory.Other && fallback != BlockCategory.Other) ? fallback : blockCategory);
		}
		return map;
	}

}

/// <summary>时间线的俯视地图。</summary>
public sealed class TopDownPreview : FrameworkElement
{
	private static readonly Brush RedFrame = Frozen(Color.FromRgb(214, 69, 69));

	private static readonly Brush RedTint = Frozen(Color.FromArgb(31, 214, 69, 69));

	private static readonly Brush AccentFrame = Frozen(Color.FromRgb(46, 155, 107));

	private static readonly Brush Muted = Frozen(Color.FromRgb(138, 138, 138));

	private readonly List<PreviewOperation> _ops = new List<PreviewOperation>();

	private string _dimension = Dimensions.Overworld;

	private (int MinX, int MinZ, int MaxX, int MaxZ)? _focus;

	private double _zoom = 1.0;

	private double _panX;

	private double _panY;

	private bool _dragging;

	private Point _dragAt;

	private double _dragPanX;

	private double _dragPanY;

	private BlockStateTable _table;

	private (string Dim, int MinX, int MinZ, int MaxX, int MaxZ)? _pendingFit;

	public TopDownPreview()
	{
		ClipToBounds = true;
		Focusable = true;
		Cursor = Cursors.SizeAll;
		SnapsToDevicePixels = true;
		MinHeight = 180.0;
	}

	/// <summary>预览里的操作数（测试 / DevShot 用）。</summary>
	public int OperationCount
	{
		get
		{
			return _ops.Count;
		}
	}

	public string Dimension
	{
		get
		{
			return _dimension;
		}
	}

	public double Zoom
	{
		get
		{
			return _zoom;
		}
	}

	/// <summary>当前勾选操作在世界坐标里的并集（没有勾选时为 null）。</summary>
	public Rect? SelectedWorldBounds
	{
		get
		{
			Rect? red = null;
			foreach (PreviewOperation op in _ops)
			{
				if (!op.Selected || !string.Equals(op.Dimension, _dimension, StringComparison.Ordinal))
				{
					continue;
				}
				Rect box = new Rect(op.MinX, op.MinZ, Math.Max(1, op.MaxX - op.MinX + 1), Math.Max(1, op.MaxZ - op.MinZ + 1));
				red = (red.HasValue ? Rect.Union(red.Value, box) : box);
			}
			return red;
		}
	}

	public void SetData(IEnumerable<PreviewOperation> ops, string? dimension, BlockStateTable table)
	{
		_ops.Clear();
		if (ops != null)
		{
			_ops.AddRange(ops);
		}
		_table = table;
		if (!string.IsNullOrEmpty(dimension))
		{
			_dimension = dimension;
		}
		if (!_ops.Exists((PreviewOperation o) => string.Equals(o.Dimension, _dimension, StringComparison.Ordinal)))
		{
			_dimension = ((_ops.Count > 0) ? _ops[0].Dimension : Dimensions.Overworld);
		}
		_focus = null;
		_zoom = 1.0;
		_panX = 0.0;
		_panY = 0.0;
		InvalidateVisual();
	}

	/// <summary>只改勾选状态，不重建图层。</summary>
	public void SetSelected(HashSet<string> selected)
	{
		foreach (PreviewOperation op in _ops)
		{
			op.Selected = selected != null && selected.Contains(op.Key);
		}
		InvalidateVisual();
	}

	/// <summary>某个操作的会话刚被完整读出来：换成真实方块上色。</summary>
	public void UpdateChanges(string key, List<BlockChange> changes)
	{
		PreviewOperation op = _ops.Find((PreviewOperation o) => string.Equals(o.Key, key, StringComparison.Ordinal));
		if (op == null)
		{
			return;
		}
		op.Changes = changes;
		op.Columns = null;
		InvalidateVisual();
	}

	/// <summary>定位到一个操作（并切到它的维度）。</summary>
	public void FocusOn(PreviewOperation op)
	{
		if (op == null)
		{
			return;
		}
		_dimension = op.Dimension;
		_focus = (op.MinX, op.MinZ, op.MaxX, op.MaxZ);
		if (!TryViewport(out Rect view, out (int, int, int, int) world))
		{
			return;
		}
		double num = FitScale(view, world);
		double num2 = Math.Max(1, op.MaxX - op.MinX + 1);
		double num3 = Math.Max(1, op.MaxZ - op.MinZ + 1);
		double val = Math.Min(view.Width * 0.72 / (num2 * num), view.Height * 0.72 / (num3 * num));
		_zoom = Math.Max(0.5, Math.Min(24.0, val));
		double num4 = num * _zoom;
		double num5 = (op.MinX + op.MaxX + 1) / 2.0;
		double num6 = (op.MinZ + op.MaxZ + 1) / 2.0;
		double num7 = (world.Item1 + world.Item3 + 1) / 2.0;
		double num8 = (world.Item2 + world.Item4 + 1) / 2.0;
		_panX = (0.0 - (num5 - num7)) * num4;
		_panY = (0.0 - (num6 - num8)) * num4;
		InvalidateVisual();
	}

	/// <summary>把某个区域铺满视口，但不画定位框（打开时先看最近一次会话）。</summary>
	public void FitArea(string dimension, int minX, int minZ, int maxX, int maxZ)
	{
		_pendingFit = (dimension, minX, minZ, maxX, maxZ);
		_dimension = dimension;
		_focus = null;
		if (ApplyPendingFit())
		{
			InvalidateVisual();
		}
	}

	public void ResetView()
	{
		_focus = null;
		_zoom = 1.0;
		_panX = 0.0;
		_panY = 0.0;
		InvalidateVisual();
	}

	private bool ApplyPendingFit()
	{
		if (!_pendingFit.HasValue || base.ActualWidth < 2.0 || base.ActualHeight < 2.0)
		{
			return false;
		}
		(string, int, int, int, int) value = _pendingFit.Value;
		_pendingFit = null;
		_dimension = value.Item1;
		_focus = null;
		_zoom = 1.0;
		_panX = 0.0;
		_panY = 0.0;
		if (!TryViewport(out Rect view, out (int, int, int, int) world))
		{
			return true;
		}
		double num = FitScale(view, world);
		double num2 = Math.Max(1, value.Item4 - value.Item2 + 1);
		double num3 = Math.Max(1, value.Item5 - value.Item3 + 1);
		double val = Math.Min(view.Width * 0.82 / (num2 * num), view.Height * 0.82 / (num3 * num));
		_zoom = Math.Max(0.5, Math.Min(24.0, val));
		double num4 = num * _zoom;
		double num5 = (value.Item2 + value.Item4 + 1) / 2.0;
		double num6 = (value.Item3 + value.Item5 + 1) / 2.0;
		double num7 = (world.Item1 + world.Item3 + 1) / 2.0;
		double num8 = (world.Item2 + world.Item4 + 1) / 2.0;
		_panX = (0.0 - (num5 - num7)) * num4;
		_panY = (0.0 - (num6 - num8)) * num4;
		return true;
	}

	protected override void OnRender(DrawingContext dc)
	{
		base.OnRender(dc);
		ApplyPendingFit();
		Rect all = new Rect(0.0, 0.0, base.ActualWidth, base.ActualHeight);
		Brush bg = TryFindResource("B.Paper2") as Brush;
		Brush border = TryFindResource("B.Line") as Brush;
		dc.DrawRectangle(bg ?? Brushes.White, (border == null) ? null : new Pen(border, 1.0), all);
		if (all.Width < 2.0 || all.Height < 2.0)
		{
			return;
		}
		List<PreviewOperation> list = _ops.FindAll((PreviewOperation o) => string.Equals(o.Dimension, _dimension, StringComparison.Ordinal));
		if (list.Count == 0)
		{
			DrawCentered(dc, all, I18n.L("还没有可预览的改动"));
			return;
		}
		if (!TryViewport(out Rect view, out (int, int, int, int) world))
		{
			return;
		}
		double num = FitScale(view, world) * _zoom;
		double num2 = (world.Item1 + world.Item3 + 1) / 2.0;
		double num3 = (world.Item2 + world.Item4 + 1) / 2.0;
		double num4 = view.Width / 2.0 + _panX - num2 * num;
		double num5 = view.Height / 2.0 + _panY - num3 * num;
		foreach (PreviewOperation item in list)
		{
			if (item.Changes == null || item.Changes.Count == 0)
			{
				Color color = TimeMachineColors.Of(item.Category);
				Brush brush = Frozen(Color.FromArgb(48, color.R, color.G, color.B));
				Brush brush2 = Frozen(Color.FromArgb(160, color.R, color.G, color.B));
				Rect rectangle = new Rect(num4 + item.MinX * num, num5 + item.MinZ * num, Math.Max(1.0, (item.MaxX - item.MinX + 1) * num), Math.Max(1.0, (item.MaxZ - item.MinZ + 1) * num));
				dc.DrawRectangle(brush, new Pen(brush2, 1.0), rectangle);
				continue;
			}
			Dictionary<long, PreviewColumn> dictionary = item.Columns ?? (item.Columns = TopDownColumns.Build(item.Changes, _table, item.Category));
			double num6 = Math.Max(1.0, num);
			foreach (KeyValuePair<long, PreviewColumn> item2 in dictionary)
			{
				int num7 = (int)(item2.Key >> 32);
				int num8 = (int)(item2.Key & 0xFFFFFFFF);
				dc.DrawRectangle(TimeMachineColors.BrushOf(item2.Value.Category), null, new Rect(num4 + num7 * num, num5 + num8 * num, num6, num6));
			}
		}
		if (_focus.HasValue)
		{
			(int, int, int, int) value = _focus.Value;
			Rect rectangle2 = new Rect(num4 + value.Item1 * num, num5 + value.Item2 * num, Math.Max(1.0, (value.Item3 - value.Item1 + 1) * num), Math.Max(1.0, (value.Item4 - value.Item2 + 1) * num));
			Pen pen = new Pen(AccentFrame, 1.5);
			pen.DashStyle = new DashStyle(new double[2] { 4.0, 3.0 }, 0.0);
			dc.DrawRectangle(null, pen, rectangle2);
		}
		Rect? rect = null;
		foreach (PreviewOperation item3 in list)
		{
			if (item3.Selected)
			{
				Rect rect2 = new Rect(num4 + item3.MinX * num, num5 + item3.MinZ * num, Math.Max(1.0, (item3.MaxX - item3.MinX + 1) * num), Math.Max(1.0, (item3.MaxZ - item3.MinZ + 1) * num));
				rect = (rect.HasValue ? Rect.Union(rect.Value, rect2) : rect2);
			}
		}
		if (rect.HasValue)
		{
			dc.DrawRectangle(RedTint, new Pen(RedFrame, 2.0), rect.Value);
		}
		string text = DimensionName(_dimension) + " · " + _zoom.ToString("0.0", CultureInfo.InvariantCulture) + "×";
		DrawText(dc, text, new Point(10.0, view.Height - 22.0), Muted, 11.0);
		DrawText(dc, I18n.L("滚轮缩放 · 拖动平移 · 双击复位"), new Point(Math.Max(10.0, view.Width - 176.0), view.Height - 22.0), Muted, 11.0);
	}

	private bool TryViewport(out Rect view, out (int MinX, int MinZ, int MaxX, int MaxZ) world)
	{
		view = new Rect(0.0, 0.0, base.ActualWidth, base.ActualHeight);
		world = (0, 0, 0, 0);
		bool flag = false;
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		foreach (PreviewOperation op in _ops)
		{
			if (!string.Equals(op.Dimension, _dimension, StringComparison.Ordinal))
			{
				continue;
			}
			if (!flag)
			{
				num = op.MinX;
				num3 = op.MaxX;
				num2 = op.MinZ;
				num4 = op.MaxZ;
				flag = true;
			}
			else
			{
				num = Math.Min(num, op.MinX);
				num3 = Math.Max(num3, op.MaxX);
				num2 = Math.Min(num2, op.MinZ);
				num4 = Math.Max(num4, op.MaxZ);
			}
		}
		if (!flag)
		{
			return false;
		}
		world = (num, num2, num3, num4);
		return view.Width > 2.0 && view.Height > 2.0;
	}

	private static double FitScale(Rect view, (int MinX, int MinZ, int MaxX, int MaxZ) world)
	{
		double num = Math.Max(1, world.MaxX - world.MinX + 1);
		double num2 = Math.Max(1, world.MaxZ - world.MinZ + 1);
		double num3 = Math.Max(1.0, view.Width - 36.0) / num;
		double num4 = Math.Max(1.0, view.Height - 36.0) / num2;
		return Math.Max(0.02, Math.Min(num3, num4));
	}

	protected override void OnMouseWheel(MouseWheelEventArgs e)
	{
		base.OnMouseWheel(e);
		if (!TryViewport(out Rect view, out _))
		{
			return;
		}
		double zoom = _zoom;
		_zoom = Math.Max(0.35, Math.Min(24.0, _zoom * Math.Pow(1.2, e.Delta / 120.0)));
		double num = _zoom / zoom;
		Point point = e.GetPosition(this);
		double num2 = point.X - view.Width / 2.0;
		double num3 = point.Y - view.Height / 2.0;
		_panX = num2 - (num2 - _panX) * num;
		_panY = num3 - (num3 - _panY) * num;
		e.Handled = true;
		InvalidateVisual();
	}

	protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
	{
		base.OnMouseLeftButtonDown(e);
		if (e.ClickCount >= 2)
		{
			ResetView();
			return;
		}
		_dragging = true;
		_dragAt = e.GetPosition(this);
		_dragPanX = _panX;
		_dragPanY = _panY;
		CaptureMouse();
		e.Handled = true;
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		base.OnMouseMove(e);
		if (_dragging)
		{
			Point point = e.GetPosition(this);
			_panX = _dragPanX + (point.X - _dragAt.X);
			_panY = _dragPanY + (point.Y - _dragAt.Y);
			InvalidateVisual();
		}
	}

	protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
	{
		base.OnMouseLeftButtonUp(e);
		if (_dragging)
		{
			_dragging = false;
			ReleaseMouseCapture();
		}
	}

	private static string DimensionName(string dimension)
	{
		return dimension switch
		{
			Dimensions.Nether => I18n.L("下界"),
			Dimensions.End => I18n.L("末地"),
			Dimensions.Overworld => I18n.L("主世界"),
			_ => dimension,
		};
	}

	private void DrawCentered(DrawingContext dc, Rect view, string text)
	{
		FormattedText formattedText = NewText(text, Muted, 12.0);
		dc.DrawText(formattedText, new Point((view.Width - formattedText.Width) / 2.0, (view.Height - formattedText.Height) / 2.0));
	}

	private void DrawText(DrawingContext dc, string text, Point at, Brush brush, double size)
	{
		dc.DrawText(NewText(text, brush, size), at);
	}

	private FormattedText NewText(string text, Brush brush, double size)
	{
		double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
		return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, pixelsPerDip);
	}

	private static Brush Frozen(Color color)
	{
		SolidColorBrush solidColorBrush = new SolidColorBrush(color);
		solidColorBrush.Freeze();
		return solidColorBrush;
	}
}
