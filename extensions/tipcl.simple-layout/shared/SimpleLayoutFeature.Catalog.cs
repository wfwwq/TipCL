using System;
using System.Linq;
using TipCL.Presentation;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Pages;
using TipCL.Pages.Layout;
using TipCL.Services;
using Element = System.Windows.FrameworkElement;
using Kit = TipCL.Services.Ui;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using Element = Avalonia.Controls.Control;
using Kit = TipCL.App.Ui.Ui;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    partial void ApplyCatalog(Changes change, string role, Element anchor, Element[] parts)
    {
        switch (role)
        {
            case "catalog.library": LibraryShelf(change, (BlockHost)anchor, parts); break;
            case "catalog.manager": ManagerShelf(change, parts); break;
            case "catalog.manager.row": ManageRow(change, (Border)anchor, parts); break;
            case "catalog.release": ReleaseRow(change, (Border)anchor, (Grid)parts[0], parts[1]); break;
            case "catalog.channels": Channels(change, (Border)anchor, parts); break;
            case "catalog.result": CatalogResult(change, (Border)anchor, parts); break;
            case "catalog.detail": InstanceDetails(change, (Grid)anchor, parts); break;
            case "catalog.detail.row":
                if (parts[0] is Panel info && info.Children[0] is TextBlock name)
                {
                    Hint(change, name, name.Text);
                    if (info.Children.Count == 2 && info.Children[1] is TextBlock sub && sub.Text == name.Text)
                    {
                        change.Hide(sub);
                        change.Set(anchor.MinHeight, 36, v => anchor.MinHeight = v);
                    }
                }
                break;
            case "catalog.install": Installer(change, (Grid)anchor, parts); break;
            case "catalog.jvm":
                AutomationLabel(change, parts[0], Tr("实例内存"));
                AutomationLabel(change, parts[1], Tr("垃圾回收器"));
                Disclosure(change, (Panel)anchor, "JvmPriority", Tr("参数优先级"), new[] { parts[2] });
                break;
        }
    }

    // Only move the contributed control; keep the original click handler,
    // validation and command target. The inverse restores the initial order.
    private static void Transfer(Changes change, Element child, Panel destination, int index)
    {
        var source = (Panel)child.Parent!;
        var previous = source.Children.IndexOf(child);
        var focused = child.IsKeyboardFocusWithin;
        change.OnUndo(() =>
        {
            bool restore = child.IsKeyboardFocusWithin;
            destination.Children.Remove(child);
            source.Children.Insert(previous, child);
            if (restore) child.Focus();
        });
        source.Children.Remove(child);
        destination.Children.Insert(index, child);
        if (focused) child.Focus();
    }

    // Directory selection stays in the original card; an authored layout must
    // keep its own card visibility, width and widgets. The stock grid's cells
    // are a transient projection, not the saved page layout or its blocks.
    private static void LibraryShelf(Changes change, BlockHost host, Element[] p)
    {
        var left = (Border)p[0];
        var path = (TextBlock)p[1];
        var tools = (WrapPanel)p[2];
        var empty = (Panel)p[3];
        if (host.Editor is not DefaultLayout { Root: ScrollViewer { Content: GridCanvasPanel grid } }
            || grid.CellOf("versions") is not { } versions || grid.CellOf("folders") == null)
        {
            ManagerShelf(change, p.Skip(4).ToArray());
            return;
        }

        var folder = (Panel)left.Child!;
        // These are the separator and title of the old import section.
        int first = folder.Children.IndexOf(p[6]);
        change.Hide((Element)folder.Children[first - 1]);
        change.Hide((Element)folder.Children[first - 2]);
        if (empty.Children.OfType<TextBlock>().LastOrDefault() is { } hint)
            change.Set(hint.Text, Tr("点顶部“新建实例”或“导入”，也可以到“下载”页安装"), v => hint.Text = v);

        var manage = Kit.Btn("", BtnKind.Ghost);
        manage.Name = "ManageGameDirectories";
        manage.Focusable = true;
        manage.Margin = new Thickness(0, 0, 8, 6);
        tools.Children.Add(manage);
        change.OnUndo(() => tools.Children.Remove(manage));

        foreach (var action in p.Skip(4))
        {
            Transfer(change, action, tools, tools.Children.Count);
            change.Margin(action, new Thickness(0, 0, 8, 6));
        }
        Disclosure(change, tools, "SimpleImports", Tr("导入"), p.Skip(5).ToArray());
        // Keep the active directory visible even when the picker is closed.
        CurrentDirectory(change, tools, path);

        int x = versions.X, width = versions.W;
        bool opened = left.IsKeyboardFocusWithin;
        void Refresh()
        {
            versions.X = opened ? x : 0;
            versions.W = opened ? width : grid.Cols;
#if NETFRAMEWORK
            left.Visibility = opened ? Visibility.Visible : Visibility.Collapsed;
#else
            left.IsVisible = opened;
#endif
            grid.Reflow();
            var label = Tr(opened ? "收起游戏目录" : "管理游戏目录");
            manage.Content = label;
            AutomationProperties.SetName(manage, label);
        }
        void Toggle(object? sender, RoutedEventArgs args) { opened = !opened; Refresh(); }
        change.OnUndo(() =>
        {
            manage.Click -= Toggle;
            opened = true;
            Refresh();
        });
        manage.Click += Toggle;
        Refresh();
    }

    // The basename stays readable when the full path is wider than the
    // toolbar. Keep the actual path available and follow folder changes.
    private static void CurrentDirectory(Changes change, WrapPanel tools, TextBlock path)
    {
        var current = Kit.Small("");
        current.Name = "CurrentGameDirectory";
        current.MaxWidth = 236;
        current.TextTrimming = TextTrimming.CharacterEllipsis;
        current.VerticalAlignment = VerticalAlignment.Center;
        current.Margin = new Thickness(8, 0, 0, 6);
        void Update()
        {
            var full = (path.Text ?? "").TrimEnd('/', '\\');
            var leaf = full.Substring(full.LastIndexOfAny(new[] { '/', '\\' }) + 1);
            current.Text = leaf;
            AutomationProperties.SetName(current, leaf);
            AutomationProperties.SetHelpText(current, full);
#if NETFRAMEWORK
            current.ToolTip = full;
#else
            ToolTip.SetTip(current, full);
#endif
        }
#if NETFRAMEWORK
        var property = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        EventHandler changed = (_, _) => Update();
        property.AddValueChanged(path, changed);
        change.OnUndo(() => property.RemoveValueChanged(path, changed));
#else
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == TextBlock.TextProperty) Update();
        }
        path.PropertyChanged += Changed;
        change.OnUndo(() => path.PropertyChanged -= Changed);
#endif
        Update();
        tools.Children.Add(current);
        change.OnUndo(() => tools.Children.Remove(current));
    }

    private static void ManagerShelf(Changes change, Element[] p)
    {
        if (p[0].Parent is not Panel actions) return;
        change.Move(actions, p[0], actions.Children.IndexOf(p[1]));
        Disclosure(change, actions, "SimpleImports", Tr("导入"), p.Skip(1).ToArray());
    }

    private static Button RowCommand(Changes change, Panel owner, string name, string label,
        BtnKind kind, Action execute)
    {
        var button = Kit.Btn(label, kind);
        button.Name = name;
        button.Focusable = true;
        button.Margin = new Thickness(4, 0, 0, 0);
        void Click(object? sender, RoutedEventArgs args) => execute();
        change.OnUndo(() => { button.Click -= Click; owner.Children.Remove(button); });
        owner.Children.Add(button);
        button.Click += Click;
        return button;
    }

    // Keep the real buttons and their per-instance captures. A popup from an
    // inactive/replaced row cannot dispatch a stale command.
    private static void LibraryActions(Changes change, Border row, Panel actions, Element uninstall)
    {
        var originals = actions.Children.OfType<Button>().OrderBy(b => ReferenceEquals(b, uninstall)).ToArray();
        if (row.Child is Grid body) VersionIdentity(change, (Element)body.Children[1]);
        bool focusMenu = actions.IsKeyboardFocusWithin;
        foreach (var b in originals) change.Hide(b);
        RowCommand(change, actions, "LibraryLaunch", Tr("启动"), BtnKind.Primary,
            () => SimpleLayoutHost.InvokePrimary(row));
        ContextMenu? menu = null;
        Button? more = null;
        void Open()
        {
            if (menu != null && menu.IsOpen) return;
            menu = new ContextMenu();
            foreach (var original in originals)
            {
#if NETFRAMEWORK
                var label = original.ToolTip as string;
#else
                var label = ToolTip.GetTip(original) as string;
#endif
                var item = new MenuItem { Header = label, IsEnabled = original.IsEnabled };
                if (ReferenceEquals(original, uninstall)) menu.Items.Add(new Separator());
                item.Click += (_, _) =>
                {
                    if (row.IsLoaded && original.IsEnabled && SimpleLayoutHost.IsCompact(row))
                        original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                menu.Items.Add(item);
            }
#if NETFRAMEWORK
            menu.PlacementTarget = more;
            menu.IsOpen = true;
#else
            menu.Open(more!);
#endif
        }
        more = RowCommand(change, actions, "LibraryMore", "…", BtnKind.Chip, Open);
        AutomationProperties.SetName(more, Tr("更多"));
        Hint(change, more, Tr("更多"));
        if (focusMenu) more.Focus();
        change.OnUndo(() =>
        {
#if NETFRAMEWORK
            if (menu != null) menu.IsOpen = false;
#else
            menu?.Close();
#endif
        });
    }

    // The name row is horizontally packed and would otherwise paint across
    // commands. On narrow panes reserve a second line for isolation controls.
    private static void VersionIdentity(Changes change, Element body)
    {
        if (body is not Panel column || column.Children[0] is not Panel names
            || names.Children[0] is not TextBlock title) return;
        var sub = column.Children.OfType<TextBlock>().LastOrDefault()?.Text;
        Hint(change, column, title.Text + (string.IsNullOrEmpty(sub) ? "" : "\n" + sub));
        if (names.Children.Count > 1)
        {
            // Keep badges below long names instead of cutting them in half.
            WidthRuleForBadges(change, column, names);
        }
    }

    private static void WidthRuleForBadges(Changes change, Panel column, Panel names)
    {
        Changes? narrow = null;
        change.OnUndo(() => narrow?.Dispose());
        WidthRule(change, column, width =>
        {
            if (width >= 410 || width <= 0) { narrow?.Dispose(); narrow = null; return; }
            if (narrow != null) return;
            var shift = narrow = new Changes();
            Transfer(shift, (Element)names.Children[1], column, 1);
        });
    }


    // The manager is about settings, not another launch screen. Keep the
    // isolation switch and favorite exposed. The existing native menu already
    // includes uninstall, save management, repair and all contextual actions.
    private static void ManageRow(Changes change, Border row, Element[] p)
    {
        var actions = (Panel)p[1];
        var gear = (Button)p[3];
        change.Hide(p[2]);
        change.Set(p[0].ClipToBounds, true, v => p[0].ClipToBounds = v);
        change.Set(row.Padding, new Thickness(6, 4, 6, 4), v => row.Padding = v);
        AutomationLabel(change, gear, Tr("版本设置"));
        // The same isolation status is already live beside the switch.
        if (actions.Children[0] is Border { Child: TextBlock active } && p[0] is Panel title &&
            title.Children[0] is Panel names && names.Children.Count > 1 && names.Children[1] is Panel badges)
            foreach (var badge in badges.Children.OfType<Border>())
                if (badge.Child is TextBlock text && text.Text == active.Text) change.Hide(badge);
        VersionIdentity(change, p[0]);
        Changes? lower = null;
        change.OnUndo(() => lower?.Dispose());
        WidthRule(change, row, width =>
        {
            if (width >= 620 || width <= 0) { lower?.Dispose(); lower = null; return; }
            if (lower != null || row.Child is not Grid body) return;
            var move = lower = new Changes();
            RowAfter(move, body, actions, 3);
            move.Set(Grid.GetColumnSpan(p[0]), 2, n => Grid.SetColumnSpan(p[0], n));
            move.Set(actions.HorizontalAlignment, HorizontalAlignment.Right, v => actions.HorizontalAlignment = v);
            move.Margin(actions, new Thickness(0, 4, 0, 0));
        });
        var more = RowCommand(change, actions, "ManageVersionMore", "…", BtnKind.Chip,
            () => SimpleLayoutHost.InvokePrimary(row));
        AutomationProperties.SetName(more, Tr("更多"));
        Hint(change, more, Tr("更多"));
    }

    // Install source follows the same identity-first scan line as the
    // library. This changes just the realized grid, not its list/container.
    private static void ReleaseRow(Changes change, Border row, Grid grid, Element install)
    {
        var name = (TextBlock)grid.Children[0];
        var tag = (Element)grid.Children[1];
        change.Set(grid.ColumnDefinitions[0].Width, new GridLength(1, GridUnitType.Star),
            w => grid.ColumnDefinitions[0].Width = w);
        change.Set(grid.ColumnDefinitions[1].Width, GridLength.Auto,
            w => grid.ColumnDefinitions[1].Width = w);
        change.Margin(tag, new Thickness(8, 0, 16, 0));
        change.Set(row.Padding, new Thickness(10, 0, 10, 0), v => row.Padding = v);
        Hint(change, name, name.Text);
        AutomationLabel(change, install, Tr("安装") + " " + name.Text);
    }

    // Search and all five live selectors stay in the open. Local/link imports,
    // update and export have their own wrapping line instead of a fixed rail.
    private static void Channels(Changes change, Border card, Element[] p)
    {
        CompactHeader(change, (Grid)p[0]);
        var filters = (WrapPanel)p[1];
        if (p[2].Parent is not Panel actions) return;
        change.Set(card.Padding, new Thickness(10, 8, 10, 6), v => card.Padding = v);
        change.Margin(card, new Thickness(0, 4, 0, 4));
        // Show who will receive the download immediately after its source.
        change.Move(filters, actions, filters.Children.Count - 1);
        change.Move(filters, (Element)p[4].Parent!, 1);
        change.Move(filters, (Element)p[3].Parent!, 0);
        var extras = new WrapPanel();
        var owner = (Panel)filters.Parent!;
        change.OnUndo(() => owner.Children.Remove(extras));
        owner.Children.Add(extras);
        foreach (var item in actions.Children.Cast<Element>().Skip(1).ToArray())
        {
            Transfer(change, item, extras, extras.Children.Count);
            change.Margin(item, new Thickness(0, 0, 8, 4));
        }
        Disclosure(change, actions, "CatalogTools", Tr("更多操作"), new Element[] { extras });
    }

    private static void CatalogResult(Changes change, Border card, Element[] p)
    {
        var details = (Panel)p[0];
        change.Set(card.Padding, new Thickness(10, 8, 10, 8), v => card.Padding = v);
        change.Set(details.ClipToBounds, true, v => details.ClipToBounds = v);
        foreach (var text in details.Children.OfType<TextBlock>())
        {
            change.Set(text.TextTrimming, TextTrimming.CharacterEllipsis, v => text.TextTrimming = v);
            change.Set(text.TextWrapping, TextWrapping.NoWrap, v => text.TextWrapping = v);
            Hint(change, text, text.Text);
        }
        if (details.Children[0] is TextBlock title)
        {
            AutomationLabel(change, p[1], Tr("收藏") + " " + title.Text);
            AutomationLabel(change, p[2], Tr("安装") + " " + title.Text);
        }
    }

    private static void WidthRule(Changes change, Element control, Action<double> arrange)
    {
        void Resize(object? _, SizeChangedEventArgs e) => arrange(e.NewSize.Width);
        control.SizeChanged += Resize;
        change.OnUndo(() => control.SizeChanged -= Resize);
#if NETFRAMEWORK
        arrange(control.ActualWidth);
#else
        arrange(control.Bounds.Width);
#endif
    }

    private static void RowAfter(Changes change, Grid grid, Element item, int columns)
    {
        if (grid.RowDefinitions.Count == 0)
        {
            var first = new RowDefinition { Height = GridLength.Auto };
            grid.RowDefinitions.Add(first);
            change.OnUndo(() => grid.RowDefinitions.Remove(first));
        }
        var row = new RowDefinition { Height = GridLength.Auto };
        grid.RowDefinitions.Add(row);
        change.OnUndo(() => grid.RowDefinitions.Remove(row));
        change.Set(Grid.GetRow(item), grid.RowDefinitions.Count - 1, i => Grid.SetRow(item, i));
        change.Set(Grid.GetColumn(item), 0, i => Grid.SetColumn(item, i));
        change.Set(Grid.GetColumnSpan(item), columns, i => Grid.SetColumnSpan(item, i));
    }

    // The loader choices retain their actual selected/disabled/ready states.
    // On a laptop the five tiles break at 3+2, not five unreadable slivers.
    private static void Installer(Changes change, Grid choices, Element[] p)
    {
        var bar = (Border)p[0];
        var foot = (Grid)p[1];
        AutomationLabel(change, p[2], Tr("返回"));
        change.Set(bar.Padding, new Thickness(12, 8, 12, 8), v => bar.Padding = v);
        Changes? split = null;
        int count = 5;
        change.OnUndo(() => split?.Dispose());
        WidthRule(change, choices, width =>
        {
            int next = width <= 0 || width >= 880 ? 5 : width >= 560 ? 3 : 2;
            if (next == count) return;
            split?.Dispose();
            split = null;
            count = next;
            if (count == 5) return;
            var c = split = new Changes();
            for (int i = count; i < 5; i++)
            {
                var column = choices.ColumnDefinitions[i];
                c.Set(column.Width, new GridLength(0), v => column.Width = v);
            }
            for (int i = 0; i < choices.Children.Count; i++)
            {
                if (i % count == 0)
                {
                    var row = new RowDefinition { Height = GridLength.Auto };
                    choices.RowDefinitions.Add(row);
                    c.OnUndo(() => choices.RowDefinitions.Remove(row));
                }
                var tile = (Element)choices.Children[i];
                c.Set(Grid.GetColumn(tile), i % count, v => Grid.SetColumn(tile, v));
                c.Set(Grid.GetRow(tile), i / count, v => Grid.SetRow(tile, v));
                c.Margin(tile, new Thickness(0, 0, 8, 8));
            }
            if (count > 2) return;
            // Keep the one install command reachable even if its summary is long.
            var action = (Element)foot.Children[1];
            RowAfter(c, foot, action, 3);
            c.Set(action.HorizontalAlignment, HorizontalAlignment.Right, v => action.HorizontalAlignment = v);
            c.Margin(action, new Thickness(0, 4, 0, 0));
        });
    }

    // Isolation notices are dynamic and may contain long paths: they get a
    // dedicated line below the selector instead of sharing its shrinking gap.
    private static void InstanceDetails(Changes change, Grid controls, Element[] p)
    {
        var version = p[0];
        AutomationLabel(change, p[1], Tr("返回"));
        change.Set(version.MinWidth, 128, v => version.MinWidth = v);
        change.Set(version.MaxWidth, 220, v => version.MaxWidth = v);
        foreach (var note in p.Skip(2))
        {
            change.Set(note.MaxWidth, double.PositiveInfinity, v => note.MaxWidth = v);
            RowAfter(change, controls, note, controls.ColumnDefinitions.Count);
        }
    }

    private static void AutomationLabel(Changes change, Element element, string name)
        => change.Set(AutomationProperties.GetName(element), name, v => AutomationProperties.SetName(element, v));
}
