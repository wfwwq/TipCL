#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Element = System.Windows.FrameworkElement;
using Group = TipCL.Services.SPanel;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using TipCL.App.Pages.Layout;
using Element = Avalonia.Controls.Control;
using Group = Avalonia.Controls.StackPanel;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    partial void ApplyMarket(Changes change, string role, Element anchor, Element[] parts)
    {
        switch (role)
        {
            case "market.result":
                Result(change, (Grid)anchor, (Grid)parts[0], (TextBlock)parts[1], (Button)parts[2], (Grid)parts[3]);
                break;
            case "market.identity":
                ListingTitle(change, (Grid)anchor);
                break;
            case "market.installed":
                // Keep the current state (including pending restart) beside the
                // actual management commands. The whole row can still wrap.
                MoveTo(change, parts[0], (Panel)anchor, 0);
                change.Margin(parts[0], new Thickness(0, 4, 8, 4));
                break;
            case "market.detail":
                ListingTitle(change, (Grid)parts[0], detail: true);
                var body = (Group)parts[1];
                change.Set(body.Spacing, 8, x => body.Spacing = x);
                if (body.Children[0] is TextBlock summary && body.Children[1] is WrapPanel)
                    change.Move(body, summary, 1);
                break;
            case "market.manage":
                Disclosure(change, (Panel)anchor, "SimplePackMore", Tr("更多"), parts);
                break;
            case "market.mirrors":
                MirrorEditor(change, parts[0], (Panel)parts[1].Parent!);
                break;
#if NETFRAMEWORK
            case "market.fix":
                RepairDraft(change, (Grid)anchor, (Border)parts[0], parts[1], parts[2]);
                break;
#else
            case "market.ai-tools":
                AssistantHeader(change, (Grid)anchor, parts[0], parts);
                break;
            case "market.fix":
                // The owned repair panel sizes to content. Never constrain a
                // review card or status message to the old fixed 520px body.
                change.Set(anchor.Height, double.NaN, x => anchor.Height = x);
                FitConversation(change, (StackPanel)anchor, (ScrollViewer)parts[0], null);
                break;
#endif
            case "market.composer":
                Composer(change, parts);
                break;
        }
    }

    private static void ListingTitle(Changes change, Grid identity, bool detail = false)
    {
        var avatar = (Border)identity.Children[0];
        change.Set(avatar.Width, 36, x => avatar.Width = x);
        change.Set(avatar.Height, 36, x => avatar.Height = x);
        change.Margin(avatar, new Thickness(0, 0, 8, 0));
        var glyph = (TextBlock)avatar.Child!;
        change.Set(glyph.FontSize, 16, x => glyph.FontSize = x);
        var labels = (Group)identity.Children[1];
        change.Set(labels.Spacing, 2, x => labels.Spacing = x);
        var name = (TextBlock)labels.Children[0];
        change.Set(name.FontSize, detail ? 16 : 14, x => name.FontSize = x);
        Hint(change, name, name.Text);
        if (identity.Children.Count > 2 && identity.Children[2] is Element badge)
        {
            change.Set(badge.VerticalAlignment, VerticalAlignment.Center, x => badge.VerticalAlignment = x);
            change.Margin(badge, new Thickness(8, 0, 0, 0));
        }
    }

    private static void Result(Changes change, Grid slot, Grid identity, TextBlock summary, Button card, Grid data)
    {
        ListingTitle(change, identity);
        change.Margin(slot, new Thickness(4));
        change.Set(card.MinHeight, 90, x => card.MinHeight = x);
        change.Set(card.Padding, new Thickness(12, 10, 12, 10), x => card.Padding = x);
        // The independent install button stays a sibling of the details button:
        // neither click routing nor the keyboard/permission path is replaced.
        var body = (Grid)card.Content!;
        AddColumns(change, body);
        change.Set(Grid.GetColumn(data), 1, x => Grid.SetColumn(data, x));
        change.Set(Grid.GetRow(data), 0, x => Grid.SetRow(data, x));
        change.Set(Grid.GetColumnSpan(summary), 2, x => Grid.SetColumnSpan(summary, x));
        change.Margin(summary, new Thickness(0, 6, 0, 0));
        change.Set(summary.MaxHeight, 57, x => summary.MaxHeight = x);
#if !NETFRAMEWORK
        change.Set(summary.MaxLines, 3, x => summary.MaxLines = x);
#endif
        Hint(change, summary, summary.Text);
        var category = (TextBlock)data.Children[0];
        change.Set(category.MaxWidth, 108, x => category.MaxWidth = x);
        change.Margin(category, new Thickness(8, 0, 0, 0));
        Hint(change, category, category.Text);
        if (slot.Children.Count > 1 && slot.Children[1] is Button install)
        {
            change.Set(install.VerticalAlignment, VerticalAlignment.Top, x => install.VerticalAlignment = x);
            change.Margin(install, new Thickness(0, 14, 12, 0));
        }
    }

    // Only the editable rows and editor commands move. Keep source precedence,
    // review warnings, and the unverified-package switch permanently visible.
    private static void MirrorEditor(Changes change, Element rows, Panel commands)
    {
        var section = (Panel)rows.Parent!;
        var editor = new Group { Spacing = 8 };
        var title = Tr("编辑") + " · " + Tr("加速镜像");
        var fold = new Expander
        {
            Name = "SimpleMarketMirrors", Header = title, Content = editor,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsExpanded = rows.IsKeyboardFocusWithin || commands.IsKeyboardFocusWithin,
#if !NETFRAMEWORK
            ContentTransition = null,
#endif
        };
        AutomationProperties.SetName(fold, title);
        MoveTo(change, rows, editor, 0);
        MoveTo(change, commands, editor, 1);
        change.OnUndo(() => section.Children.Remove(fold));
        section.Children.Add(fold);
    }

    private static void Composer(Changes change, Element[] parts)
    {
#if NETFRAMEWORK
        // The same live Send/Stop host follows the draft instead of competing
        // for space with the model, attachment and permission controls.
        var input = (Grid)parts[0];
        var send = parts[1];
        AddColumns(change, input);
        MoveTo(change, send, input, input.Children.Count);
        change.Set(Grid.GetColumn(send), 1, x => Grid.SetColumn(send, x));
        change.Set(send.VerticalAlignment, VerticalAlignment.Bottom, x => send.VerticalAlignment = x);
        var tools = ((Grid)parts[2]).ColumnDefinitions;
        change.Set(tools[1].Width, new GridLength(1, GridUnitType.Star), x => tools[1].Width = x);
        change.Set(tools[5].Width, GridLength.Auto, x => tools[5].Width = x);
        change.Set(parts[3].Width, double.NaN, x => parts[3].Width = x);
#else
        if (parts[0].Parent is StackPanel draft &&
            draft.Parent is FillPanel { BoundFill: false, Parent: ScrollViewer viewport, FillChild: ScrollViewer chat } blocks &&
            blocks.Children.Count == 3 && blocks.Children[1] == chat && blocks.Children[2] == draft)
        {
            // The factory FillPanel can stretch only its *last* child inside
            // an outer scroller. Here the conversation precedes the composer.
            change.Set<Control?>(blocks.FillChild, null, x => blocks.FillChild = x);
            FitConversation(change, blocks, chat, viewport);
        }
        var columns = (StackPanel)((Border)parts[0]).Child!;
        var input = (Grid)columns.Children[0];
        var attach = new ColumnDefinition { Width = GridLength.Auto };
        change.OnUndo(() => input.ColumnDefinitions.Remove(attach));
        input.ColumnDefinitions.Insert(0, attach);
        foreach (var c in input.Children)
            change.Set(Grid.GetColumn(c), Grid.GetColumn(c) + 1, x => Grid.SetColumn(c, x));
        MoveTo(change, parts[1], input, 0);
        change.Set(parts[1].VerticalAlignment, VerticalAlignment.Bottom, x => parts[1].VerticalAlignment = x);
        change.Margin(parts[1], new Thickness(0, 0, 8, 0));
#endif
    }

#if NETFRAMEWORK
    private static void RepairDraft(Changes change, Grid host, Border card, Element input, Element send)
    {
        // A horizontal SPanel measures text with infinite width. Give the draft
        // only the remaining row, without reparenting a live IME or Send/Stop.
        var row = (Group)input.Parent!;
        change.Set(card.Padding, new Thickness(10, 8, 10, 8), x => card.Padding = x);
        change.Set(send.VerticalAlignment, VerticalAlignment.Bottom, x => send.VerticalAlignment = x);
        double original = input.Width;
        void Fit(object? sender, SizeChangedEventArgs? e)
        {
            double width = host.ActualWidth - card.Margin.Left - card.Margin.Right
                - card.Padding.Left - card.Padding.Right - card.BorderThickness.Left - card.BorderThickness.Right
                - row.Spacing - send.DesiredSize.Width;
            if (width > 0) input.Width = width;
        }
        change.OnUndo(() =>
        {
            host.SizeChanged -= Fit;
            send.SizeChanged -= Fit;
            input.Width = original;
        });
        host.SizeChanged += Fit;
        send.SizeChanged += Fit;
        Fit(null, null);
    }
#else
    private static void FitConversation(Changes change, Panel body, ScrollViewer chat, ScrollViewer? viewport)
    {
        var head = body.Children[0];
        var draft = body.Children[2];
        double height = chat.Height;
        void Resize(object? sender, SizeChangedEventArgs? e)
        {
            // Keep a usable message area when a long approval or slash list
            // appears. The page can still scroll; only the history is sized.
            double room = viewport == null ? 400 : viewport.Bounds.Height - body.Margin.Top - body.Margin.Bottom;
            double spacing = body is StackPanel stack ? stack.Spacing : ((FillPanel)body).Spacing;
            chat.Height = System.Math.Max(80, room - head.Bounds.Height - draft.Bounds.Height - 2 * spacing);
        }
        change.OnUndo(() =>
        {
            if (viewport != null) viewport.SizeChanged -= Resize;
            head.SizeChanged -= Resize;
            draft.SizeChanged -= Resize;
            chat.Height = height;
        });
        if (viewport != null) viewport.SizeChanged += Resize;
        head.SizeChanged += Resize;
        draft.SizeChanged += Resize;
        Resize(null, null);
    }
#endif

    private static void AddColumns(Changes change, Grid grid)
    {
        var content = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var trailing = new ColumnDefinition { Width = GridLength.Auto };
        change.OnUndo(() =>
        {
            grid.ColumnDefinitions.Remove(trailing);
            grid.ColumnDefinitions.Remove(content);
        });
        grid.ColumnDefinitions.Add(content);
        grid.ColumnDefinitions.Add(trailing);
    }

    private static void MoveTo(Changes change, Element child, Panel target, int index)
    {
        var parent = (Panel)child.Parent!;
        int old = parent.Children.IndexOf(child);
        change.OnUndo(() =>
        {
            target.Children.Remove(child);
            parent.Children.Insert(old, child);
        });
        parent.Children.Remove(child);
        target.Children.Insert(index, child);
    }
}
