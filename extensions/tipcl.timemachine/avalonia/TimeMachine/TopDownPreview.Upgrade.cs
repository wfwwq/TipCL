using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Anvil;

namespace TipCL.App.Pages.Version.TimeMachine;

internal sealed partial class TopDownPreview
{
    public string Dimension => _dimension;
    public event Action<int, int>? PointPicked;
    public event Action<int, int, int, int>? AreaPicked;
    private bool _boxSelecting;
    private Point _boxStart;
    private Point _boxEnd;

    public void SetVisual(RollbackVisualPreview preview, int mode, string dimension, int minY, int maxY, BlockStateTable table)
    {
        List<PreviewOperation> operations = new List<PreviewOperation>();
        foreach (var group in preview.Cells.Where(c => c.Dimension == dimension && c.Y >= minY && c.Y <= maxY)
            // Resolve the top column BEFORE grouping by conflict; a lower conflict
            // must not paint over a higher non-conflicting block (or vice versa).
            .GroupBy(c => (c.X, c.Z)).Select(column => column.OrderByDescending(c => c.Y).First())
            .GroupBy(c => c.Conflict))
        {
            List<BlockChange> cells = group.Select(c =>
            {
                int state = mode == 0 ? c.Before : mode == 1 ? c.Current : c.Result;
                return new BlockChange { Dimension = c.Dimension, X = c.X, Y = c.Y, Z = c.Z, Before = state, After = state };
            }).ToList();
            operations.Add(new PreviewOperation
            {
                Key = "visual-" + group.Key, Id = "visual-" + group.Key, Dimension = dimension,
                Changes = cells, IsConflict = group.Key, MinX = cells.Min(c => c.X), MaxX = cells.Max(c => c.X),
                MinZ = cells.Min(c => c.Z), MaxZ = cells.Max(c => c.Z),
            });
        }
        SetData(operations, dimension, table, preserveView: true);
    }

    private (int X, int Z)? WorldAt(Point point)
    {
        if (!TryViewport(out Rect view, out var world)) return null;
        double scale = FitScale(view, world) * _zoom;
        double ox = view.Width / 2 + _panX - ((double)world.MinX + world.MaxX + 1) / 2 * scale;
        double oy = view.Height / 2 + _panY - ((double)world.MinZ + world.MaxZ + 1) / 2 * scale;
        double x = Math.Floor((point.X - ox) / scale), z = Math.Floor((point.Y - oy) / scale);
        if (double.IsNaN(x) || double.IsNaN(z) || x < int.MinValue || x > int.MaxValue || z < int.MinValue || z > int.MaxValue) return null;
        return ((int)x, (int)z);
    }

    private void CancelGesture()
    {
        _dragging = false;
        _boxSelecting = false;
        InvalidateVisual();
    }

    private void BeginBox(Point point)
    {
        _dragging = false;
        _boxSelecting = true;
        _boxStart = _boxEnd = point;
        InvalidateVisual();
    }

    private bool MoveBox(Point point)
    {
        if (!_boxSelecting) return false;
        _boxEnd = point;
        InvalidateVisual();
        return true;
    }

    private bool EndBox(Point point)
    {
        if (!_boxSelecting) return false;
        var start = WorldAt(_boxStart);
        var end = WorldAt(point);
        _boxSelecting = false;
        InvalidateVisual();
        if (start.HasValue && end.HasValue)
            AreaPicked?.Invoke(Math.Min(start.Value.X, end.Value.X), Math.Min(start.Value.Z, end.Value.Z),
                Math.Max(start.Value.X, end.Value.X), Math.Max(start.Value.Z, end.Value.Z));
        return true;
    }

    private void PickPoint(Point point)
    {
        if (Math.Abs(point.X - _dragAt.X) + Math.Abs(point.Y - _dragAt.Y) > 5) return;
        var position = WorldAt(point);
        if (position.HasValue) PointPicked?.Invoke(position.Value.X, position.Value.Z);
    }

    private void DrawBox(DrawingContext context)
    {
        if (!_boxSelecting) return;
        Rect rect = new Rect(Math.Min(_boxStart.X, _boxEnd.X), Math.Min(_boxStart.Y, _boxEnd.Y),
            Math.Abs(_boxEnd.X - _boxStart.X), Math.Abs(_boxEnd.Y - _boxStart.Y));
        context.DrawRectangle(null, new Pen(AccentBrush, 2), rect);
    }
}
