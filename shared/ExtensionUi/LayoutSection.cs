// A transient view of a block document, not a layout mutation. The same
// projection is consumed by the read-only host and the optional layout editor.
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Launcher.Layout;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using UiKit = TipCL.Services.Ui;
using Element = System.Windows.UIElement;
namespace TipCL.Pages.Layout;
#else
using Avalonia;
using Avalonia.Controls;
using UiKit = TipCL.App.Ui.Ui;
using Element = Avalonia.Controls.Control;
namespace TipCL.App.Pages.Layout;
#endif

internal interface ISectionLayout
{
    void ShowSection(LayoutSection? section);
}

internal sealed class LayoutSection
{
    private readonly string[] _ids;
    private readonly string? _reveal;

    internal LayoutSection(string[] ids, string? reveal = null)
        => (_ids, _reveal) = (ids, reveal);

    internal IEnumerable<string> Visible(LayoutPageState state)
        => _ids.Where(id => state.Order.Contains(id) && (!state.Hidden.Contains(id) || id == _reveal));

    internal LayoutPlan Plan(LayoutPageState state)
    {
        var page = new PageLayoutV2 { Gap = 8, Pad = new[] { 18d, 8d, 14d, 16d } };
        foreach (var id in Visible(state)) page.Blocks.Add(new BlockLayout { Id = id });
        return LayoutEngine.Plan(state.PageId, page);
    }
}

internal sealed partial class DefaultLayout : ISectionLayout
{
    private readonly Dictionary<string, BlockSpec>? _sectionBlocks;
    private Panel? _original;
    private Element[]? _originalChildren;
    private double _originalTop;

    void ISectionLayout.ShowSection(LayoutSection? section)
    {
        if (_sectionBlocks == null || _scroll?.Content is not Panel current) return;
        if (section == null)
        {
            if (_original == null) return;
            current.Children.Clear();
            foreach (var item in _originalChildren!) _original.Children.Add(item);
            _scroll.Content = _original;
            _originalChildren = null;
            _original = null;
#if NETFRAMEWORK
            _scroll.ScrollToVerticalOffset(_originalTop);
#else
            _scroll.Offset = new Vector(0, _originalTop);
#endif
            return;
        }
        if (_original == null)
        {
            _original = current;
            _originalChildren = current.Children.Cast<Element>().ToArray();
#if NETFRAMEWORK
            _originalTop = _scroll.VerticalOffset;
#else
            _originalTop = _scroll.Offset.Y;
#endif
            current.Children.Clear();
            current = UiKit.V(8);
            current.Margin = new Thickness(18, 8, 14, 16);
            _scroll.Content = current;
        }
        current.Children.Clear();
        foreach (var id in section.Visible(State))
        {
            if (!_sectionBlocks.TryGetValue(id, out var block) || block.Content == null) continue;
            // Grid layouts wrap each control in a host-owned border. Move the
            // wrapper intact; a normally hidden search result has no wrapper.
            current.Children.Add(_originalChildren!.FirstOrDefault(item =>
                item is Border wrapper && wrapper.Child == block.Content) ?? block.Content);
        }
#if NETFRAMEWORK
        _scroll.ScrollToTop();
#else
        _scroll.Offset = default;
#endif
    }
}
