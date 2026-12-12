using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;
using TipCL.Core.Plugins;

namespace TipCL.App.Pages.Layout;

internal interface ILayoutFeature
{
    void RegisterWidgets();
    void WidgetDiagnostics(List<string> problems, TipCL.App.Shell.MainWindow? window, string pageId);
    ILayoutSurface Create(string pageId, IReadOnlyList<BlockSpec> specs, Thickness? contentMargin, PageLayoutV2? defaultPage);
    ILayoutSettings Settings(SettingsPage owner);
    int? KnownBlockCount(string id);
    string Hint { get; }
}

internal static class LayoutExtension
{
    internal static ILayoutFeature? Open() =>
        PlayerPack.Open<ILayoutFeature>(ExtensionPacks.Layout, "LayoutFeature");
}

internal interface ILayoutSettings
{
    Control BuildLayoutView();
    void OpenLayoutAdvanced();
    bool ApplyLayoutLive();
    int LayoutLiveRefreshCount { get; }
}

internal interface ILayoutSurface
{
    Control Root { get; }
    LayoutPageState State { get; }
    bool CanEdit { get; }
    bool IsEditing { get; }
    bool IsSaving { get; }
    event Action? Changed;
    void EnterEdit();
    void ExitEdit();
    void MutatePage(Action<PageLayoutV2> mutate);
    void SetBlockHidden(string id, bool hidden);
    void RefreshThemeVisuals();
    void ReloadFromStore();
    void ApplyVariant(double width);
    bool ScrollBy(int delta);
    bool CollapseIdleBottom { get; set; }
    bool IsAutoGrid { get; }
    bool SelectBlock(string blockId);
    bool OpenAddDrawer();
    void ResetPage();
}

/// <summary>The base launcher renders factory blocks only. It never loads user layouts,
/// creates widgets or writes profiles. Keep the same grid and native page geometry.</summary>
internal sealed partial class DefaultLayout : ILayoutSurface
{
    private readonly ScrollViewer? _scroll;
    public Control Root { get; }
    public LayoutPageState State { get; }
    public bool CanEdit => false;
    public bool IsEditing => false;
    public bool IsSaving => false;
    public event Action? Changed { add { } remove { } }
    public void EnterEdit() { }
    public void ExitEdit() { }
    public void MutatePage(Action<PageLayoutV2> mutate) { }
    public void SetBlockHidden(string id, bool hidden) { }
    public void RefreshThemeVisuals() { }
    public void ReloadFromStore() { }
    public void ApplyVariant(double width) { }
    public bool CollapseIdleBottom { get; set; }
    public bool IsAutoGrid => false;
    public bool SelectBlock(string blockId) => false;
    public bool OpenAddDrawer() => false;
    public void ResetPage() { }

    public DefaultLayout(string pageId, IReadOnlyList<BlockSpec> specs, Thickness? contentMargin, PageLayoutV2? defaultPage)
    {
        var blocks = specs.Where(x => x != null && !string.IsNullOrEmpty(x.Id))
            .GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.Last());
        if (pageId is "settings:general" or "settings:network" or "java") _sectionBlocks = blocks;
        var refs = blocks.Values.Select(x => new LayoutBlockRef(x.Id, x.DefaultVisible)).ToList();
        State = LayoutEngine.LoadState(pageId, defaultPage?.Clone(), refs);
        var plan = State.Plan();
        var visible = State.VisibleIds().Where(blocks.ContainsKey).ToList();
        var margin = contentMargin ?? new Thickness(plan.Pad[0], plan.Pad[1], plan.Pad[2], plan.Pad[3]);
        var scroll = _scroll = new ScrollViewer
        {
            Background = Brushes.Transparent,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Root = scroll;
        if (State.Page.Mode == LayoutSchema.ModeGrid)
        {
            var grid = new GridCanvasPanel { Margin = margin };
            grid.SetLayout(State.Page.Mode, LayoutGrid.Columns(State.Page), State.Page.RowH, plan.Gap, State.Page);
            grid.FillId = visible.FirstOrDefault(id => LayoutFill.GetFillsViewport(blocks[id].Content));
            if (grid.FillId == null)
            {
                grid.FillId = visible.FirstOrDefault(id => LayoutFill.GetFillsBody(blocks[id].Content));
                grid.FillSoft = grid.FillId != null;
                if (grid.FillSoft)
                    scroll.SizeChanged += (_, e) => grid.LimitSoftFill(e.NewSize.Height);
            }
            foreach (var id in visible)
                grid.Children.Add(new Border { Tag = id, Child = blocks[id].Content });
            scroll.Content = grid;
        }
        else
        {
            var list = new FillPanel { Spacing = plan.Gap };
            string? fill = visible.FirstOrDefault(id => LayoutFill.GetFillsViewport(blocks[id].Content))
                ?? visible.LastOrDefault(id => LayoutFill.GetFillsBody(blocks[id].Content));
            if (fill != null) list.FillChild = blocks[fill].Content;
            list.Margin = margin;
            foreach (var id in visible)
                if (blocks[id].Content is { } content) list.Children.Add(content);
            scroll.Content = list;
        }
        TipCL.Presentation.SimpleLayoutHost.Bind((Control)scroll.Content!, "blocks:" + pageId);
    }

    public bool ScrollBy(int delta)
    {
        if (_scroll == null) return false;
        var old = _scroll.Offset;
        _scroll.Offset = new Vector(old.X, old.Y - delta / 3.0);
        return old != _scroll.Offset;
    }
}
