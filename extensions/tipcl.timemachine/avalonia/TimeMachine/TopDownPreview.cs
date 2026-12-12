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
using UiClass = TipCL.App.Ui.Ui;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.App.Pages.Version.TimeMachine;

/// <summary>预览里的一项操作（包围盒 + 可选的变化明细）。</summary>
internal sealed class PreviewOperation
{
    public string Id = "";
    public string Dimension = Dimensions.Overworld;
    public int MinX, MinZ, MaxX, MaxZ;
    public BlockCategory Category = BlockCategory.Other;
    public List<BlockChange>? Changes;
    public bool Selected;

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

/// <summary>时间线的俯视地图。</summary>
internal sealed class TopDownPreview : Control
{
    private static readonly IBrush RedFrame = new SolidColorBrush(Color.FromRgb(0xD6, 0x45, 0x45));
    private static readonly IBrush RedTint = new SolidColorBrush(Color.FromArgb(0x1F, 0xD6, 0x45, 0x45));
    private static readonly IBrush AccentFrame = new SolidColorBrush(Color.FromRgb(0x2E, 0x9B, 0x6B));
    private static readonly IBrush Muted = new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));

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
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.SizeAll);
        PointerWheelChanged += OnWheel;
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += OnReleased;
    }

    public void SetData(IEnumerable<PreviewOperation> ops, string? dimension, BlockStateTable table)
    {
        _ops.Clear();
        _ops.AddRange(ops);
        _table = table;
        if (!string.IsNullOrEmpty(dimension)) _dimension = dimension!;
        if (!_ops.Exists(o => string.Equals(o.Dimension, _dimension, StringComparison.Ordinal)))
            _dimension = _ops.Count > 0 ? _ops[0].Dimension : Dimensions.Overworld;
        _focus = null;
        _zoom = 1;
        _panX = 0;
        _panY = 0;
        InvalidateVisual();
    }

    /// <summary>只改勾选状态，不重建图层。</summary>
    public void SetSelected(HashSet<string> selected)
    {
        foreach (PreviewOperation op in _ops) op.Selected = selected.Contains(op.Id);
        InvalidateVisual();
    }

    /// <summary>某个操作的会话刚被完整读出来：换成真实方块上色。</summary>
    public void UpdateChanges(string opId, List<BlockChange> changes)
    {
        PreviewOperation? op = _ops.Find(o => string.Equals(o.Id, opId, StringComparison.Ordinal));
        if (op == null) return;
        op.Changes = changes;
        op.Columns = null;
        InvalidateVisual();
    }

    /// <summary>定位到一个操作（并切到它的维度）。</summary>
    public void FocusOn(PreviewOperation op)
    {
        _dimension = op.Dimension;
        _focus = (op.MinX, op.MinZ, op.MaxX, op.MaxZ);
        if (!TryViewport(out Rect view, out (int MinX, int MinZ, int MaxX, int MaxZ) world)) return;
        double s0 = FitScale(view, world);
        double w = Math.Max(1, op.MaxX - op.MinX + 1);
        double h = Math.Max(1, op.MaxZ - op.MinZ + 1);
        double target = Math.Min(view.Width * 0.72 / (w * s0), view.Height * 0.72 / (h * s0));
        _zoom = Math.Clamp(target, 0.5, 24.0);
        double s = s0 * _zoom;
        double cx = (op.MinX + op.MaxX + 1) / 2.0;
        double cz = (op.MinZ + op.MaxZ + 1) / 2.0;
        double worldCx = (world.MinX + world.MaxX + 1) / 2.0;
        double worldCz = (world.MinZ + world.MaxZ + 1) / 2.0;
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
        double w = Math.Max(1, fit.MaxX - fit.MinX + 1);
        double h = Math.Max(1, fit.MaxZ - fit.MinZ + 1);
        double target = Math.Min(view.Width * 0.82 / (w * s0), view.Height * 0.82 / (h * s0));
        _zoom = Math.Clamp(target, 0.5, 24.0);
        double s = s0 * _zoom;
        double cx = (fit.MinX + fit.MaxX + 1) / 2.0;
        double cz = (fit.MinZ + fit.MaxZ + 1) / 2.0;
        double worldCx = (world.MinX + world.MaxX + 1) / 2.0;
        double worldCz = (world.MinZ + world.MaxZ + 1) / 2.0;
        _panX = -(cx - worldCx) * s;
        _panY = -(cz - worldCz) * s;
        return true;
    }

    public void ResetView()
    {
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
        double cx = (world.MinX + world.MaxX + 1) / 2.0;
        double cz = (world.MinZ + world.MaxZ + 1) / 2.0;
        double ox = view.Width / 2 + _panX - cx * s;
        double oy = view.Height / 2 + _panY - cz * s;

        foreach (PreviewOperation op in dim)
        {
            if (op.Changes == null || op.Changes.Count == 0)
            {
                Color c = TimeMachineColors.Of(op.Category);
                var fill = new SolidColorBrush(Color.FromArgb(0x30, c.R, c.G, c.B));
                var line = new SolidColorBrush(Color.FromArgb(0xA0, c.R, c.G, c.B));
                var box = new Rect(
                    ox + op.MinX * s,
                    oy + op.MinZ * s,
                    Math.Max(1, (op.MaxX - op.MinX + 1) * s),
                    Math.Max(1, (op.MaxZ - op.MinZ + 1) * s));
                context.DrawRectangle(fill, new Pen(line, 1), box);
                continue;
            }
            Dictionary<long, PreviewColumn> columns = op.Columns ??= BuildColumns(op);
            double cell = Math.Max(1.0, s);
            foreach (KeyValuePair<long, PreviewColumn> kv in columns)
            {
                int x = (int)(kv.Key >> 32);
                int z = (int)(kv.Key & 0xFFFFFFFF);
                context.DrawRectangle(TimeMachineColors.BrushOf(kv.Value.Category), null,
                    new Rect(ox + x * s, oy + z * s, cell, cell));
            }
        }

        // 点中操作的定位框（主题色），再叠将被回滚范围的红框。
        if (_focus is { } f)
        {
            var box = new Rect(ox + f.MinX * s, oy + f.MinZ * s,
                Math.Max(1, (f.MaxX - f.MinX + 1) * s), Math.Max(1, (f.MaxZ - f.MinZ + 1) * s));
            context.DrawRectangle(null, new Pen(AccentFrame, 1.5) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) }, box);
        }
        Rect? red = null;
        foreach (PreviewOperation op in dim)
        {
            if (!op.Selected) continue;
            var box = new Rect(ox + op.MinX * s, oy + op.MinZ * s,
                Math.Max(1, (op.MaxX - op.MinX + 1) * s), Math.Max(1, (op.MaxZ - op.MinZ + 1) * s));
            red = red is { } r ? r.Union(box) : box;
        }
        if (red is { } rr)
        {
            context.DrawRectangle(RedTint, new Pen(RedFrame, 2), rr);
        }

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
        double w = Math.Max(1, world.MaxX - world.MinX + 1);
        double h = Math.Max(1, world.MaxZ - world.MinZ + 1);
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
        if (!TryViewport(out Rect view, out _)) return;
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
        if (e.ClickCount >= 2)
        {
            ResetView();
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
        if (!_dragging) return;
        Point p = e.GetPosition(this);
        _panX = _dragPanX + (p.X - _dragAt.X);
        _panY = _dragPanY + (p.Y - _dragAt.Y);
        InvalidateVisual();
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
    }

    /// <summary>给「每列最高变化方块」上色时的方块状态表（RollbackService 在打开时已设为共享表）。</summary>
    private static string DimensionName(string dimension) => dimension switch
    {
        Dimensions.Nether => I18nCore.Tr("下界"),
        Dimensions.End => I18nCore.Tr("末地"),
        Dimensions.Overworld => I18nCore.Tr("主世界"),
        _ => dimension,
    };

    private static void DrawCentered(DrawingContext context, Rect view, string text)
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
