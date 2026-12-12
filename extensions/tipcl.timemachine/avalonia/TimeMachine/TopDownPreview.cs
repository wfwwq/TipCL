// 时光机界面：俯视预览（§13）。按操作包围盒画「每列最高的变化方块」，类别上色，
// 红框标出将被回滚的范围；滚轮缩放、左键拖动平移、双击复位。自绘不走 Canvas 子控件，
// 几千个方块也不会堆出几千个 Visual。
using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using TipCL.App.Common;
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.App.Pages.Version.TimeMachine;

/// <summary>预览里的一项操作（包围盒 + 可选的变化明细）。</summary>
internal sealed class PreviewOperation
{
    /// <summary>「会话/操作」复合键（<see cref="TimeMachineKeys.Of"/>）：不同会话的操作 id 都叫 op-1、op-2，只按 Id 认会串到别的会话。</summary>
    public string Key = "";
    public string Id = "";
    public string Dimension = Dimensions.Overworld;
    public int MinX, MinZ, MaxX, MaxZ;
    public BlockCategory Category = BlockCategory.Other;
    public List<BlockChange>? Changes;
    public bool Selected;
    public bool IsConflict;

    internal Dictionary<long, PreviewColumn>? Columns;
}

internal readonly struct PreviewColumn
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
internal static class TimeMachineColors
{
    private static readonly Dictionary<BlockCategory, IBrush> Brushes = new();

    public static IBrush BrushOf(BlockCategory category)
    {
        if (Brushes.TryGetValue(category, out IBrush? brush)) return brush;
        brush = new SolidColorBrush(Of(category));
        Brushes[category] = brush;
        return brush;
    }

    public static Color Of(BlockCategory category) => category switch
    {
        BlockCategory.Building => Color.FromRgb(0x4C, 0x8D, 0xF6),
        BlockCategory.Farming => Color.FromRgb(0x3F, 0xAE, 0x5A),
        BlockCategory.Redstone => Color.FromRgb(0xD6, 0x45, 0x45),
        BlockCategory.Terrain => Color.FromRgb(0xA0, 0x78, 0x50),
        BlockCategory.Decor => Color.FromRgb(0xB8, 0x5F, 0xCB),
        BlockCategory.Entity => Color.FromRgb(0xE0, 0x8A, 0x2E),
        BlockCategory.PlayerData => Color.FromRgb(0x2E, 0x9B, 0x6B),
        _ => Color.FromRgb(0x8A, 0x8A, 0x8A),
    };

    public static string Label(BlockCategory category) => category switch
    {
        BlockCategory.Building => I18nCore.Tr("建筑"),
        BlockCategory.Farming => I18nCore.Tr("农业"),
        BlockCategory.Redstone => I18nCore.Tr("红石"),
        BlockCategory.Terrain => I18nCore.Tr("地形"),
        BlockCategory.Decor => I18nCore.Tr("装饰"),
        BlockCategory.Entity => I18nCore.Tr("实体"),
        BlockCategory.PlayerData => I18nCore.Tr("玩家数据"),
        _ => I18nCore.Tr("其他"),
    };
}

/// <summary>俯视预览的视口几何（纯函数，测试直接调）：可见范围裁剪、每个勾选操作各自一个红框。</summary>
internal static class TopDownGeometry
{
    /// <summary>屏幕视口对应的世界坐标范围（含一格余量）。ox/oy 是世界原点在屏幕上的位置，scale 是每格像素。</summary>
    public static (double MinX, double MinZ, double MaxX, double MaxZ) VisibleWorld(double ox, double oy, double scale, double width, double height)
    {
        double s = Math.Max(1e-6, scale);
        return (-ox / s - 1, -oy / s - 1, (width - ox) / s + 1, (height - oy) / s + 1);
    }

    public static bool Intersects(int minX, int minZ, int maxX, int maxZ, (double MinX, double MinZ, double MaxX, double MaxZ) v)
        => (double)maxX + 1 >= v.MinX && minX <= v.MaxX && (double)maxZ + 1 >= v.MinZ && minZ <= v.MaxZ;

    public static bool Contains(int x, int z, (double MinX, double MinZ, double MaxX, double MaxZ) v)
        => (double)x + 1 >= v.MinX && x <= v.MaxX && (double)z + 1 >= v.MinZ && z <= v.MaxZ;

    /// <summary>当前维度里每个勾选操作各自的包围盒（不做并集：两个相隔很远的操作不该连成一个大框）。</summary>
    public static List<(int MinX, int MinZ, int MaxX, int MaxZ)> SelectedFrames(IEnumerable<PreviewOperation>? ops, string dimension)
    {
        var list = new List<(int, int, int, int)>();
        if (ops == null) return list;
        foreach (PreviewOperation op in ops)
        {
            if (op.Selected && string.Equals(op.Dimension, dimension, StringComparison.Ordinal))
                list.Add((op.MinX, op.MinZ, op.MaxX, op.MaxZ));
        }
        return list;
    }
}

/// <summary>时间线的俯视地图。</summary>
internal sealed partial class TopDownPreview : Control
{
    private static readonly IBrush RedFrame = new SolidColorBrush(Color.FromRgb(0xD6, 0x45, 0x45));
    private static readonly IBrush RedTint = new SolidColorBrush(Color.FromArgb(0x1F, 0xD6, 0x45, 0x45));
    internal static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<TopDownPreview, IBrush?>("AccentBrush");
    internal static readonly StyledProperty<IBrush?> MutedBrushProperty =
        AvaloniaProperty.Register<TopDownPreview, IBrush?>("MutedBrush");
    private IBrush AccentBrush => GetValue(AccentBrushProperty) ?? Brushes.Transparent;
    private IBrush Muted => GetValue(MutedBrushProperty) ?? Brushes.Transparent;
    static TopDownPreview() => AffectsRender<TopDownPreview>(AccentBrushProperty, MutedBrushProperty);
    private static readonly Pen RedPen = new(RedFrame, 2);
    private Pen FocusPen => new(AccentBrush, 1.5) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
    private static readonly Dictionary<BlockCategory, (IBrush Fill, Pen Line)> BoxStyles = new();

    /// <summary>没有明细的操作画半透明框：画刷 / 画笔按类别缓存，别每帧每个操作 new 一次。</summary>
    private static (IBrush Fill, Pen Line) BoxStyle(BlockCategory category)
    {
        if (BoxStyles.TryGetValue(category, out var style)) return style;
        Color c = TimeMachineColors.Of(category);
        style = (new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B)), new Pen(new SolidColorBrush(Color.FromArgb(0xA0, c.R, c.G, c.B)), 1));
        BoxStyles[category] = style;
        return style;
    }

    /// <summary>测试用：当前勾选的红框个数（每个勾选操作一个）。</summary>
    internal int SelectedFrameCount => TopDownGeometry.SelectedFrames(_ops, _dimension).Count;

    internal int OperationCount => _ops.Count;

    private readonly List<PreviewOperation> _ops = new();
    private string _dimension = Dimensions.Overworld;
    private (int MinX, int MinZ, int MaxX, int MaxZ)? _focus;
    private double _zoom = 1;
    private double _panX;
    private double _panY;
    private bool _dragging;
    private Point _dragAt;
    private double _dragPanX;
    private double _dragPanY;
    private BlockStateTable? _table;
    private (string Dim, int MinX, int MinZ, int MaxX, int MaxZ)? _pendingFit;

    public TopDownPreview()
    {
        this[!AccentBrushProperty] = Res.BindFrom(this, "B.Accent");
        this[!MutedBrushProperty] = Res.BindFrom(this, "B.InkMuted");
        PointerCaptureLost += (_, _) => CancelGesture();
        PropertyChanged += (_, e) => { if (e.Property == IsEnabledProperty && !IsEnabled) CancelGesture(); };
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.SizeAll);
        PointerWheelChanged += OnWheel;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
    }

    public void SetData(IEnumerable<PreviewOperation> ops, string? dimension, BlockStateTable table, bool preserveView = false)
    {
        string previousDimension = _dimension;
        _ops.Clear();
        if (ops != null) _ops.AddRange(ops);
        _table = table;
        _dimension = !string.IsNullOrEmpty(dimension) ? dimension! : (_ops.Count > 0 ? _ops[0].Dimension : Dimensions.Overworld);
        _pendingFit = null;
        _focus = null;
        CancelGesture();
        if (!preserveView || previousDimension != _dimension)
        {
            _zoom = 1;
            _panX = _panY = 0;
        }
        InvalidateVisual();
    }

    /// <summary>只改勾选状态，不重建图层。</summary>
    public void SetSelected(ISet<string> selectedKeys)
    {
        foreach (PreviewOperation op in _ops) op.Selected = selectedKeys.Contains(op.Key);
        InvalidateVisual();
    }

    /// <summary>某个操作的会话刚被完整读出来：换成真实方块上色。<paramref name="key"/> 是「会话/操作」复合键。</summary>
    public void UpdateChanges(string key, List<BlockChange> changes)
    {
        PreviewOperation? op = _ops.Find(o => string.Equals(o.Key, key, StringComparison.Ordinal));
        if (op == null) return;
        op.Changes = changes;
        op.Columns = null;
        InvalidateVisual();
    }

    /// <summary>定位到一个操作（并切到它的维度）。</summary>
    public void FocusOn(PreviewOperation op)
    {
        _pendingFit = null;
        CancelGesture();
        _dimension = op.Dimension;
        _focus = (op.MinX, op.MinZ, op.MaxX, op.MaxZ);
        if (!TryViewport(out Rect view, out (int MinX, int MinZ, int MaxX, int MaxZ) world)) return;
        double s0 = FitScale(view, world);
        double w = Math.Max(1, (double)op.MaxX - op.MinX + 1);
        double h = Math.Max(1, (double)op.MaxZ - op.MinZ + 1);
        double target = Math.Min(view.Width * 0.72 / (w * s0), view.Height * 0.72 / (h * s0));
        _zoom = Math.Clamp(target, 0.5, 24.0);
        double s = s0 * _zoom;
        double cx = ((double)op.MinX + op.MaxX + 1) / 2.0;
        double cz = ((double)op.MinZ + op.MaxZ + 1) / 2.0;
        double worldCx = ((double)world.MinX + world.MaxX + 1) / 2.0;
        double worldCz = ((double)world.MinZ + world.MaxZ + 1) / 2.0;
        _panX = -(cx - worldCx) * s;
        _panY = -(cz - worldCz) * s;
        InvalidateVisual();
    }

    /// <summary>把某个区域铺满视口，但不画定位框（打开时先看最近一次会话）。</summary>
    public void FitArea(string dimension, int minX, int minZ, int maxX, int maxZ)
    {
        _pendingFit = (dimension, minX, minZ, maxX, maxZ);
        _dimension = dimension;
        _focus = null;
        if (ApplyPendingFit()) InvalidateVisual();
    }

    /// <summary>尺寸还没铺开时（Build 后立刻 Refresh）把 fit 留到第一帧再算。</summary>
    private bool ApplyPendingFit()
    {
        if (_pendingFit is not { } fit || Bounds.Width < 2 || Bounds.Height < 2) return false;
        _pendingFit = null;
        _dimension = fit.Dim;
        _focus = null;
        _zoom = 1;
        _panX = 0;
        _panY = 0;
        if (!TryViewport(out Rect view, out (int MinX, int MinZ, int MaxX, int MaxZ) world)) return true;
        double s0 = FitScale(view, world);
        double w = Math.Max(1, (double)fit.MaxX - fit.MinX + 1);
        double h = Math.Max(1, (double)fit.MaxZ - fit.MinZ + 1);
        double target = Math.Min(view.Width * 0.82 / (w * s0), view.Height * 0.82 / (h * s0));
        _zoom = Math.Clamp(target, 0.5, 24.0);
        double s = s0 * _zoom;
        double cx = ((double)fit.MinX + fit.MaxX + 1) / 2.0;
        double cz = ((double)fit.MinZ + fit.MaxZ + 1) / 2.0;
        double worldCx = ((double)world.MinX + world.MaxX + 1) / 2.0;
        double worldCz = ((double)world.MinZ + world.MaxZ + 1) / 2.0;
        _panX = -(cx - worldCx) * s;
        _panY = -(cz - worldCz) * s;
        return true;
    }

    public void ResetView()
    {
        _pendingFit = null;
        CancelGesture();
        _focus = null;
        _zoom = 1;
        _panX = 0;
        _panY = 0;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        ApplyPendingFit();
        Rect all = new(Bounds.Size);
        IBrush? bg = UiClass.Brush("B.Paper2");
        IBrush? border = UiClass.Brush("B.Line");
        if (bg != null) context.DrawRectangle(bg, border == null ? null : new Pen(border, 1), all);
        Rect view = all;
        if (view.Width < 2 || view.Height < 2) return;

        List<PreviewOperation> dim = _ops.FindAll(o => string.Equals(o.Dimension, _dimension, StringComparison.Ordinal));
        if (dim.Count == 0)
        {
            DrawCentered(context, view, I18nCore.Tr("还没有可预览的改动"));
            return;
        }
        if (!TryViewport(out view, out (int MinX, int MinZ, int MaxX, int MaxZ) world)) return;

        double s = FitScale(view, world) * _zoom;
        double cx = ((double)world.MinX + world.MaxX + 1) / 2.0;
        double cz = ((double)world.MinZ + world.MaxZ + 1) / 2.0;
        double ox = view.Width / 2 + _panX - cx * s;
        double oy = view.Height / 2 + _panY - cz * s;

        // 视口裁剪：只画落在可见范围里的操作与列；一格不足 1 像素时同一像素只画一次。
        var visible = TopDownGeometry.VisibleWorld(ox, oy, s, view.Width, view.Height);
        HashSet<long>? painted = s < 1.0 ? new HashSet<long>() : null;
        foreach (PreviewOperation op in dim)
        {
            if (!TopDownGeometry.Intersects(op.MinX, op.MinZ, op.MaxX, op.MaxZ, visible)) continue;
            if (op.Changes == null || op.Changes.Count == 0)
            {
                (IBrush fill, Pen line) = BoxStyle(op.Category);
                var box = new Rect(
                    ox + op.MinX * s,
                    oy + op.MinZ * s,
                    Math.Max(1, ((double)op.MaxX - op.MinX + 1) * s),
                    Math.Max(1, ((double)op.MaxZ - op.MinZ + 1) * s));
                context.DrawRectangle(fill, line, box);
                continue;
            }
            Dictionary<long, PreviewColumn> columns = op.Columns ??= BuildColumns(op);
            double cell = Math.Max(1.0, s);
            foreach (KeyValuePair<long, PreviewColumn> kv in columns)
            {
                int x = (int)(kv.Key >> 32);
                int z = (int)(kv.Key & 0xFFFFFFFF);
                if (!TopDownGeometry.Contains(x, z, visible)) continue;
                double px = ox + x * s;
                double py = oy + z * s;
                if (painted != null && !painted.Add(((long)Math.Floor(px) << 32) | (uint)(int)Math.Floor(py))) continue;
                context.DrawRectangle(op.IsConflict ? Brushes.Magenta : TimeMachineColors.BrushOf(kv.Value.Category), null, new Rect(px, py, cell, cell));
            }
        }

        // 点中操作的定位框（主题色），再叠将被回滚范围的红框。
        if (_focus is { } f)
        {
            var box = new Rect(ox + f.MinX * s, oy + f.MinZ * s,
                Math.Max(1, ((double)f.MaxX - f.MinX + 1) * s), Math.Max(1, ((double)f.MaxZ - f.MinZ + 1) * s));
            context.DrawRectangle(null, FocusPen, box);
        }
        // 红框按操作分别画：两个相隔很远的操作不连成一个大框（并集会把中间没动过的地方也标成「将被回滚」）。
        foreach ((int MinX, int MinZ, int MaxX, int MaxZ) fr in TopDownGeometry.SelectedFrames(dim, _dimension))
        {
            if (!TopDownGeometry.Intersects(fr.MinX, fr.MinZ, fr.MaxX, fr.MaxZ, visible)) continue;
            var box = new Rect(ox + fr.MinX * s, oy + fr.MinZ * s,
                Math.Max(1, ((double)fr.MaxX - fr.MinX + 1) * s), Math.Max(1, ((double)fr.MaxZ - fr.MinZ + 1) * s));
            context.DrawRectangle(RedTint, RedPen, box);
        }

        DrawBox(context);
        string dimName = DimensionName(_dimension);
        string info = dimName + " · " + _zoom.ToString("0.0", CultureInfo.InvariantCulture) + "×";
        DrawText(context, info, new Point(10, view.Height - 22), Muted, 11);
        DrawText(context, I18nCore.Tr("滚轮缩放 · 拖动平移 · 双击复位"), new Point(view.Width - 176, view.Height - 22), Muted, 11);
    }

    // ———————————————— 内部 ————————————————

    private bool TryViewport(out Rect view, out (int MinX, int MinZ, int MaxX, int MaxZ) world)
    {
        view = new Rect(Bounds.Size);
        world = default;
        bool any = false;
        int minX = 0, minZ = 0, maxX = 0, maxZ = 0;
        foreach (PreviewOperation op in _ops)
        {
            if (!string.Equals(op.Dimension, _dimension, StringComparison.Ordinal)) continue;
            if (!any) { minX = op.MinX; maxX = op.MaxX; minZ = op.MinZ; maxZ = op.MaxZ; any = true; }
            else
            {
                minX = Math.Min(minX, op.MinX); maxX = Math.Max(maxX, op.MaxX);
                minZ = Math.Min(minZ, op.MinZ); maxZ = Math.Max(maxZ, op.MaxZ);
            }
        }
        if (!any) return false;
        world = (minX, minZ, maxX, maxZ);
        return view.Width > 2 && view.Height > 2;
    }

    private static double FitScale(Rect view, (int MinX, int MinZ, int MaxX, int MaxZ) world)
    {
        const double pad = 18;
        double w = Math.Max(1, (double)world.MaxX - world.MinX + 1);
        double h = Math.Max(1, (double)world.MaxZ - world.MinZ + 1);
        double sx = Math.Max(1, view.Width - pad * 2) / w;
        double sz = Math.Max(1, view.Height - pad * 2) / h;
        return Math.Max(0.02, Math.Min(sx, sz));
    }

    private Dictionary<long, PreviewColumn> BuildColumns(PreviewOperation op)
    {
        var map = new Dictionary<long, PreviewColumn>();
        if (op.Changes == null) return map;
        int air = _table?.Air ?? 0;
        foreach (BlockChange c in op.Changes)
        {
            long key = ((long)c.X << 32) | (uint)c.Z;
            if (map.TryGetValue(key, out PreviewColumn old) && old.Y >= c.Y) continue;
            int state = c.After == air ? c.Before : c.After;
            BlockCategory cat = _table == null ? op.Category : BlockCategories.Classify(_table, state);
            map[key] = new PreviewColumn(c.Y, cat == BlockCategory.Other && op.Category != BlockCategory.Other ? op.Category : cat);
        }
        return map;
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_boxSelecting || !IsEnabled || !TryViewport(out Rect view, out _)) return;
        double old = _zoom;
        _zoom = Math.Clamp(_zoom * Math.Pow(1.2, e.Delta.Y), 0.35, 24.0);
        double k = _zoom / old;
        Point p = e.GetPosition(this);
        double dx = p.X - view.Width / 2;
        double dy = p.Y - view.Height / 2;
        _panX = dx - (dx - _panX) * k;
        _panY = dy - (dy - _panY) * k;
        e.Handled = true;
        InvalidateVisual();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0) { BeginBox(e.GetPosition(this)); e.Pointer.Capture(this); e.Handled = true; return; }
        if (e.ClickCount >= 2)
        {
            ResetView();
            e.Handled = true;
            return;
        }
        _dragging = true;
        _dragAt = e.GetPosition(this);
        _dragPanX = _panX;
        _dragPanY = _panY;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (MoveBox(e.GetPosition(this))) return;
        if (!_dragging) return;
        Point p = e.GetPosition(this);
        _panX = _dragPanX + (p.X - _dragAt.X);
        _panY = _dragPanY + (p.Y - _dragAt.Y);
        InvalidateVisual();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        if (EndBox(e.GetPosition(this))) { e.Pointer.Capture(null); e.Handled = true; return; }
        if (!_dragging) return;
        PickPoint(e.GetPosition(this));
        _dragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    /// <summary>给「每列最高变化方块」上色时的方块状态表（RollbackService 在打开时已设为共享表）。</summary>
    private static string DimensionName(string dimension) => dimension switch
    {
        Dimensions.Nether => I18nCore.Tr("下界"),
        Dimensions.End => I18nCore.Tr("末地"),
        Dimensions.Overworld => I18nCore.Tr("主世界"),
        _ => dimension,
    };

    private void DrawCentered(DrawingContext context, Rect view, string text)
    {
        FormattedText ft = new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            Typeface.Default, 12, Muted);
        context.DrawText(ft, new Point((view.Width - ft.Width) / 2, (view.Height - ft.Height) / 2));
    }

    private static void DrawText(DrawingContext context, string text, Point at, IBrush brush, double size)
    {
        FormattedText ft = new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);
        context.DrawText(ft, at);
    }
}
