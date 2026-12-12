using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TipCL.Models;
using System.Windows.Media;
using TipCL.Services;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Layout;
using TipCL.Core.Plugins;

namespace TipCL.Pages.Layout;

internal interface ILayoutGridCard
{
    BlockSpec Spec { get; }
}

internal interface ILaunchZoneEditor
{
    int Mode { get; }
    List<ZoneItem> LoadZoneItems();
    void SaveNote();
    string WidgetTitle(string? id);
    FrameworkElement BuildWidget(ZoneItem item, string size, bool preview);
    void ZoneBeginEdit();
    void ZoneOpenLibrary();
    void ZoneSetMode(int mode);
    void EnsureCells(int rows);
    void Attach(LaunchPage.ZoneCard card, string id);
    void ZoneEditVisual(LaunchPage.ZoneCard card);
    void RefreshTools(LaunchPage.ZoneCard card, ZoneItem item, ZoneRect rect);
}

internal interface ILayoutFeature
{
    void RegisterWidgets();
    void AttachLibrary(BlockHost host);
    ILaunchZoneEditor LaunchEditor(LaunchPage page, Grid root, Grid host, StackPanel foot);
    ILayoutSurface Create(string pageId, IReadOnlyList<BlockSpec> specs, Thickness? contentMargin, PageLayoutV2? defaultPage, BlockNativeLayout? native);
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
    UIElement BuildLayoutView();
    void OpenLayoutAdvanced();
    bool OpenPageForLayoutEdit(string pageId);
}

internal interface ILayoutSurface
{
    FrameworkElement Root { get; }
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
    bool IsNativeDefault { get; }
    bool IsBlockHidden(string id);
    void ResetPageFromMenu();
    bool DevSelect(string blockId);
    void OpenAddDrawer();
    double[]? EditMargin { get; set; }
    event Action<bool>? EditingChanged;
}

/// <summary>The base launcher renders factory blocks only. It never loads user layouts,
/// creates widgets or writes profiles. Keep the same grid and native page geometry.</summary>
internal sealed partial class DefaultLayout : ILayoutSurface
{
    private readonly ScrollViewer? _scroll;
    public FrameworkElement Root { get; }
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
    public bool IsNativeDefault { get; }
    public bool IsBlockHidden(string id) => State.Hidden.Contains(id);
    public void ResetPageFromMenu() { }
    public bool DevSelect(string blockId) => false;
    public void OpenAddDrawer() { }
    public double[]? EditMargin { get; set; }
    public event Action<bool>? EditingChanged { add { } remove { } }

    public DefaultLayout(string pageId, IReadOnlyList<BlockSpec> specs, Thickness? contentMargin, PageLayoutV2? defaultPage, BlockNativeLayout? native)
    {
        var blocks = specs.Where(x => x != null && !string.IsNullOrEmpty(x.Id))
            .GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.Last());
        if (pageId is "settings:general" or "settings:network" or "java") _sectionBlocks = blocks;
        var refs = blocks.Values.Select(x => new LayoutBlockRef(x.Id, x.DefaultVisible)).ToList();
        State = LayoutEngine.LoadState(pageId, defaultPage?.Clone(), refs);
        if (native?.Root != null)
        {
            IsNativeDefault = true;
            native.Attach?.Invoke();
            Root = native.Root;
            return;
        }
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
            grid.FillIds = specs.Where(x => x.Fill).Select(x => x.Id).ToArray();
            scroll.SizeChanged += (_, _) => grid.FillHeight = Math.Max(0, scroll.ActualHeight - margin.Top - margin.Bottom);
            foreach (var id in visible)
                grid.Children.Add(new Border { Tag = id, Child = blocks[id].Content });
            scroll.Content = grid;
        }
        else
        {
            var list = Ui.V(plan.Gap);
            list.Margin = margin;
            foreach (var id in visible)
                if (blocks[id].Content is { } content) list.Children.Add(content);
            scroll.Content = list;
        }
        TipCL.Presentation.SimpleLayoutHost.Bind((FrameworkElement)scroll.Content!, "blocks:" + pageId);
    }

    public bool ScrollBy(int delta)
    {
        if (_scroll == null) return false;
        double old = _scroll.VerticalOffset;
        _scroll.ScrollToVerticalOffset(old - delta / 3.0);
        return old != _scroll.VerticalOffset;
    }
}
