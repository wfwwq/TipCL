using System;
using System.Linq;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Element = System.Windows.FrameworkElement;
using Rail = TipCL.Services.SPanel;
using BlockList = TipCL.Services.SPanel;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Element = Avalonia.Controls.Control;
using Rail = Avalonia.Controls.StackPanel;
using BlockList = TipCL.App.Pages.Layout.FillPanel;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    // Title → launch → live progress → metadata. Move only the two passive
    // rows, not the launch/stop controls or the optional preflight warning.
    private static void Home(Changes change, Panel hero, Element[] p)
    {
        change.Move(hero, p[0], 4);
        change.Move(hero, p[2], 3);
        change.Margin(p[1], new Thickness(0, 0, 0, 10));
        if (p[1] is Panel title && title.Children.Count > 0 && title.Children[0] is TextBlock name)
        {
            change.Set(name.FontSize, 26, v => name.FontSize = v);
#if !NETFRAMEWORK
            change.Set(name.FontWeight, FontWeight.Bold, v => name.FontWeight = v);
#endif
        }
        change.Margin(p[2], new Thickness(0, 10, 0, 2));
        change.Margin(p[4], new Thickness(0, 8, 0, 0));
        Disclosure(change, hero, "SimpleLaunchDetails", Tr("详情"), new[] { p[0], p[2] });
    }

    // The toolbar becomes the list header. Keep its count, every importer,
    // search input and row action. Move the redundant hint to the count.
    private static void Library(Changes change, Element header, Element[] p)
    {
        var count = p[1];
        var hint = (TextBlock)p[3];
        change.Hide(p[0]);
        change.Hide(hint);
        change.Set(AutomationProperties.GetHelpText(count), hint.Text, text => AutomationProperties.SetHelpText(count, text));
#if NETFRAMEWORK
        change.Set(count.ToolTip, (object)hint.Text, tip => count.ToolTip = tip);
        change.Margin(count, new Thickness(0, 0, 8, 0));
#else
        change.Set(ToolTip.GetTip(count), (object?)hint.Text, tip => ToolTip.SetTip(count, tip));
        if (count.Parent is Panel old && p[2] is WrapPanel actions)
        {
            int index = old.Children.IndexOf(count);
            change.OnUndo(() => { actions.Children.Remove(count); old.Children.Insert(index, count); });
            old.Children.Remove(count);
            actions.Children.Insert(0, count);
            change.Margin(count, new Thickness(0, 0, 8, 6));
        }
#endif
    }

    private static void Version(Changes change, Border row, Element[] p)
    {
        change.Set(row.MinHeight, 50, v => row.MinHeight = v);
        change.Set(row.Padding, new Thickness(6, 4, 6, 4), v => row.Padding = v);
        change.Margin(p[0], new Thickness(8, 0, 6, 0));
        // Long IDs and loader badges must not paint over row actions.
        change.Set(p[0].ClipToBounds, true, v => p[0].ClipToBounds = v);
    }

    // Wide: persistent source rail, with a task dock below it. The right-hand
    // pane starts at the top, so query, filters and results get the full height.
    // Narrow: return the rail above results instead of squeezing catalog controls.
    private static void Downloads(Changes change, Grid shell, Element[] p)
    {
        var top = (Grid)p[0];
        var rail = (Rail)p[1];
        var surface = p[2];
        var content = p[3];
        var actions = p[4];
        change.Margin(top, new Thickness(10, 8, 10, 8));
        Changes? side = null;
        void Arrange(double width)
        {
            if (width < 850)
            {
                side?.Dispose();
                side = null;
                return;
            }
            if (side != null || shell.ColumnDefinitions.Count != 0 || top.RowDefinitions.Count != 0) return;
            var shift = side = new Changes();
            var first = new ColumnDefinition { Width = GridLength.Auto };
            var second = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
            shift.OnUndo(() => { shell.ColumnDefinitions.Remove(second); shell.ColumnDefinitions.Remove(first); });
            shell.ColumnDefinitions.Add(first);
            shell.ColumnDefinitions.Add(second);
            var railRow = new RowDefinition { Height = GridLength.Auto };
            var taskRow = new RowDefinition { Height = new GridLength(1, GridUnitType.Star) };
            shift.OnUndo(() => { top.RowDefinitions.Remove(taskRow); top.RowDefinitions.Remove(railRow); });
            top.RowDefinitions.Add(railRow);
            top.RowDefinitions.Add(taskRow);
            shift.Set(Grid.GetRowSpan(top), 2, i => Grid.SetRowSpan(top, i));
            shift.Set(Grid.GetRow(content), 0, i => Grid.SetRow(content, i));
            shift.Set(Grid.GetRowSpan(content), 2, i => Grid.SetRowSpan(content, i));
            shift.Set(Grid.GetColumn(content), 1, i => Grid.SetColumn(content, i));
            shift.Set(Grid.GetColumn(actions), 0, i => Grid.SetColumn(actions, i));
            shift.Set(Grid.GetRow(actions), 1, i => Grid.SetRow(actions, i));
            shift.Set(actions.VerticalAlignment, VerticalAlignment.Bottom, v => actions.VerticalAlignment = v);
            shift.Set(surface.HorizontalAlignment, HorizontalAlignment.Stretch, v => surface.HorizontalAlignment = v);
            shift.Set(rail.Orientation, Orientation.Vertical, v => { rail.Orientation = v; rail.InvalidateMeasure(); });
            shift.Margin(top, new Thickness(10, 10, 0, 10));
            shift.Margin(content, new Thickness(0, 10, 0, 0));
        }
        void Resize(object? _, SizeChangedEventArgs e) => Arrange(e.NewSize.Width);
        change.OnUndo(() => { shell.SizeChanged -= Resize; side?.Dispose(); });
        shell.SizeChanged += Resize;
#if NETFRAMEWORK
        Arrange(shell.ActualWidth);
#else
        Arrange(shell.Bounds.Width);
#endif
    }

    // The original three filter commands remain responsible for querying. Show
    // the active filter even while the alternatives are tucked away.
    private static void Filters(Changes change, Panel choices)
    {
        var buttons = choices.Children.OfType<Button>().ToArray();
        if (buttons.Length != 3) return;
        string Summary()
        {
#if NETFRAMEWORK
            var current = buttons.FirstOrDefault(b => b.FontWeight == FontWeights.Bold) ?? buttons[0];
            string? label = current.Content as string;
#else
            var current = buttons.FirstOrDefault(b => b.Content is TextBlock t && t.FontWeight == FontWeight.SemiBold) ?? buttons[0];
            string? label = (current.Content as TextBlock)?.Text;
#endif
            return string.IsNullOrEmpty(label) ? Tr("筛选") : Tr("筛选") + " · " + label;
        }
        Disclosure(change, choices, "SimpleVersionFilter", Tr("筛选"), buttons, Summary);
    }

    // One line per description. Keep warnings, review and install/remove visible.
    private static void ExtensionRow(Changes change, Element row, Element[] p)
    {
        change.Margin(row, new Thickness(4));
        if (p.Length != 0 && p[0] is TextBlock description)
        {
            change.Margin(description, new Thickness(0, 3, 0, 3));
            change.Set(description.Height, double.NaN, v => description.Height = v);
            change.Set(description.TextWrapping, TextWrapping.NoWrap, v => description.TextWrapping = v);
            Hint(change, description, description.Text);
        }
        if (p.Length > 1 && p[1] is Button detail)
        {
            change.Set(detail.MinHeight, 106, v => detail.MinHeight = v);
            change.Set(detail.Padding, new Thickness(12, 8, 12, 8), v => detail.Padding = v);
        }
        else if (row is Border card)
        {
            change.Set(card.Padding, new Thickness(10, 8, 10, 8), v => card.Padding = v);
        }
    }

    // Preserve the same settings editors and labels. Their logical parent chain
    // remains searchable even when the native Expander is closed.
    private static void SettingsGroup(Changes change, Panel group)
    {
        if (group.Children.Count != 2 || group.Children[0] is not TextBlock title
            || group.Children[1] is not Border card) return;
        var fold = new Expander
        {
            Name = "SimpleSettingsGroup",
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = card.IsKeyboardFocusWithin,
#if !NETFRAMEWORK
            ContentTransition = null,
#endif
        };
        AutomationProperties.SetName(fold, title.Text);
        change.OnUndo(() =>
        {
            group.Children.Remove(fold);
            fold.Content = fold.Header = null;
            group.Children.Add(title);
            group.Children.Add(card);
        });
        group.Children.Clear();
        fold.Header = title;
        fold.Content = card;
        group.Children.Add(fold);
    }

    // Keep the search and inline matches at the top of the page. Bring save
    // progress to the top of the rail and group the two most frequent sections
    // together. No form or text box is moved out of its original parent.
    private static void Settings(Changes change, Panel nav, Element saveState)
    {
        if (nav.Children.Count < 3) return;
        var first = (Element)nav.Children[0];
        var second = (Element)nav.Children[1];
        var quick = new Grid { Name = "SimpleSettingsQuick" };
        quick.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        quick.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        change.OnUndo(() =>
        {
            nav.Children.Remove(quick);
            quick.Children.Clear();
            nav.Children.Insert(0, first);
            nav.Children.Insert(1, second);
        });
        nav.Children.Remove(first);
        nav.Children.Remove(second);
        quick.Children.Add(first);
        quick.Children.Add(second);
        change.Set(Grid.GetColumn(second), 1, v => Grid.SetColumn(second, v));
        nav.Children.Insert(0, quick);

        foreach (Element item in quick.Children)
        {
#if NETFRAMEWORK
            var tab = (System.Windows.Controls.Primitives.ToggleButton)item;
            var label = (TextBlock)tab.Content;
#else
            var tab = (Border)item;
            var label = (TextBlock)tab.Child!;
            change.Set(tab.MinWidth, 0, v => tab.MinWidth = v);
#endif
            change.Set(tab.HorizontalAlignment, HorizontalAlignment.Stretch, v => tab.HorizontalAlignment = v);
            change.Set(tab.Padding, new Thickness(4, 6, 4, 6), v => tab.Padding = v);
            change.Set(label.Width, double.NaN, v => label.Width = v);
            change.Set(label.TextWrapping, TextWrapping.Wrap, v => label.TextWrapping = v);
        }
        change.Move(nav, saveState, 0);
        change.Margin(saveState, new Thickness(6, 0, 0, 4));
#if !NETFRAMEWORK
        change.Margin(nav, new Thickness(10, 6, 0, 4));
#endif
    }

    // Secondary routes share factory block containers. Avoid authored profiles:
    // these slots are registered only by DefaultLayout, never by the editor.
    private static void Blocks(Changes change, Element blocks, string role)
    {
        var m = blocks.Margin;
        change.Margin(blocks, new Thickness(Math.Min(m.Left, role == "blocks:launch" ? 26 : 12),
            Math.Min(m.Top, 8), Math.Min(m.Right, 12), Math.Min(m.Bottom, 10)));
        if (blocks is BlockList list)
            change.Set(list.Spacing, Math.Min(list.Spacing, 6), v => { list.Spacing = v; list.InvalidateMeasure(); });
    }
}
