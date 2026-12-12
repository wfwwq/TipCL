using System;
using System.Linq;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    // Pair passive labels only. The command column (including any permission
    // CTA) is never detached. Both labels remain readable and live.
    private static void Pair(Changes change, Panel stack, int index, string name)
    {
        if (stack.Children.Count < index + 2) return;
        var left = (Element)stack.Children[index];
        var right = (Element)stack.Children[index + 1];
        var line = new Grid { Name = name };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        change.OnUndo(() =>
        {
            stack.Children.Remove(line);
            line.Children.Clear();
            stack.Children.Insert(index, left);
            stack.Children.Insert(index + 1, right);
        });
        stack.Children.Remove(left);
        stack.Children.Remove(right);
        line.Children.Add(left);
        line.Children.Add(right);
        change.Set(Grid.GetColumn(right), 1, v => Grid.SetColumn(right, v));
        change.Set(right.VerticalAlignment, VerticalAlignment.Center, v => right.VerticalAlignment = v);
        change.Margin(right, new Thickness(10, 0, 0, 0));
        stack.Children.Insert(index, line);
    }

    private static void Hint(Changes change, Element anchor, string? text)
    {
        change.Set(AutomationProperties.GetHelpText(anchor), text, v => AutomationProperties.SetHelpText(anchor, v));
#if NETFRAMEWORK
        change.Set(anchor.ToolTip, (object?)text, v => anchor.ToolTip = v);
#else
        change.Set(ToolTip.GetTip(anchor), (object?)text, v => ToolTip.SetTip(anchor, v));
#endif
    }

    private static void CompactHeader(Changes change, Grid header)
    {
        if (header.Children.Count > 0 && header.Children[0] is Panel labels &&
            labels.Children.Count == 2 && labels.Children[0] is TextBlock title && labels.Children[1] is TextBlock note)
        {
            Pair(change, labels, 0, "SimpleListHeader");
            Hint(change, title, note.Text);
            change.Hide(note);
        }
    }

    private static void AccountMethods(Changes change, Grid header, Element[] secondary)
    {
        if (secondary[0].Parent is not Panel commands || commands.Parent != header || header.RowDefinitions.Count != 0) return;
        // Wrap long localized provider names instead of clipping them on small screens.
        var actions = new WrapPanel();
        var buttons = commands.Children.Cast<Element>().ToArray();
        var first = new RowDefinition { Height = GridLength.Auto };
        var second = new RowDefinition { Height = GridLength.Auto };
        change.OnUndo(() =>
        {
            header.Children.Remove(actions);
            header.RowDefinitions.Remove(first);
            header.RowDefinitions.Remove(second);
            actions.Children.Clear();
            foreach (var button in buttons) commands.Children.Add(button);
        });
        header.RowDefinitions.Add(first);
        header.RowDefinitions.Add(second);
        Grid.SetRow(actions, 1);
        Grid.SetColumnSpan(actions, 2);
        header.Children.Add(actions);
        commands.Children.Clear();
        foreach (var button in buttons)
        {
            change.Margin(button, new Thickness(0, 4, 8, 4));
            actions.Children.Add(button);
        }
        Disclosure(change, actions, "SimpleAccountMethods", Tr("其他登录方式"), secondary);
    }

    private static void Identity(Changes change, Border card, Element preview)
    {
        if (card.Child is not Panel stack) return;
        // The active name and provider precede the skin preview in the sidebar.
        change.Move(stack, preview, 1);
        change.Set(preview.Height, 110, v => preview.Height = v);
        change.Set(card.Padding, new Thickness(10), v => card.Padding = v);
    }

    private static void TaskProgress(Changes change, Border card, Element progress)
    {
        if (card.Child is not Panel stack) return;
        // Lead each running task with its live progress and throughput. The
        // status text, cancellation, diagnostics and open log remain in place.
        change.Move(stack, progress, 0);
        change.Set(card.Padding, new Thickness(10, 8, 10, 8), v => card.Padding = v);
    }

    private static void ConnectionStatus(Changes change, Border card, Element[] parts)
    {
        if (card.Child is not Panel stack || stack.Children.Count != 3 || stack.Children[1] != parts[1]) return;
        var status = (TextBlock)parts[0];
        change.Set(status.MaxWidth, 124, v => status.MaxWidth = v);
        change.Set(status.TextWrapping, TextWrapping.Wrap, v => status.TextWrapping = v);
        change.Set(card.Padding, new Thickness(10), v => card.Padding = v);
        Pair(change, stack, 0, "SimpleSessionStatus");
        if (parts.Length > 2)
            Disclosure(change, stack, "CompactNetworkSettings", Tr("连接设置"), new[] { parts[2] });
    }

#if !NETFRAMEWORK
    // Model, permissions and secondary commands can each be longer than a
    // narrow window. They wrap on separate rows instead of crowding the title.
    private static void AssistantHeader(Changes change, Grid header, Element firstCommand, Element[]? secondary = null)
    {
        if (header.RowDefinitions.Count != 0 || firstCommand.Parent is not Panel actions) return;
        int count = actions.Children.IndexOf(firstCommand);
        if (count < 1) return;
        var status = new WrapPanel { Name = "SimpleAssistantStatus", Margin = new Thickness(0, 4, 0, 0) };
        var upper = new RowDefinition { Height = GridLength.Auto };
        var lower = new RowDefinition { Height = GridLength.Auto };
        change.OnUndo(() =>
        {
            header.Children.Remove(status);
            header.RowDefinitions.Remove(lower);
            header.RowDefinitions.Remove(upper);
            int index = 0;
            while (status.Children.Count > 0)
            {
                var child = status.Children[0];
                status.Children.RemoveAt(0);
                actions.Children.Insert(index++, child);
            }
        });
        for (int i = 0; i < count; i++)
        {
            var child = actions.Children[0];
            actions.Children.RemoveAt(0);
            change.Margin(child, new Thickness(0, 0, 8, 2));
            status.Children.Add(child);
        }
        header.RowDefinitions.Add(upper);
        header.RowDefinitions.Add(lower);
        Grid.SetColumnSpan(status, 2);
        Grid.SetRow(status, 1);
        header.Children.Add(status);
        if (secondary == null) return;

        var tools = new WrapPanel();
        var row = new RowDefinition { Height = GridLength.Auto };
        header.RowDefinitions.Add(row);
        Grid.SetColumnSpan(tools, 2);
        Grid.SetRow(tools, 2);
        header.Children.Add(tools);
        change.OnUndo(() =>
        {
            header.Children.Remove(tools);
            header.RowDefinitions.Remove(row);
        });
        foreach (var command in secondary)
        {
            MoveTo(change, command, tools, tools.Children.Count);
            change.Margin(command, new Thickness(0, 4, 8, 0));
        }
        Disclosure(change, actions, "SimpleAiMore", Tr("更多"), new Element[] { tools });
    }
#endif

    private static void Assistant(Changes change, Element welcome, Element[] parts)
    {
        // Remove the decorative emblem, never the direct-send explanation,
        // permission status, review cards, attachment or input controls.
#if NETFRAMEWORK
        change.Hide(parts[0]);
        change.Margin(welcome, new Thickness(0, 10, 0, 8));
        change.Margin(parts[1], new Thickness(0));
        change.Margin(parts[2], new Thickness(0, 4, 0, 8));
        var examples = parts[3];
        change.Set(examples.Width, double.NaN, v => examples.Width = v);
        change.Set(examples.MaxWidth, 620, v => examples.MaxWidth = v);
        change.Set(examples.HorizontalAlignment, HorizontalAlignment.Stretch, v => examples.HorizontalAlignment = v);
        Disclosure(change, (Panel)welcome, "SimpleSuggestions", Tr("常见问题"), new[] { parts[2], examples });
#else
        if (parts[0] is not Panel banner || banner.Children.Count != 3) return;
        change.Hide(banner.Children[0]);
        change.Margin(banner, new Thickness(0, 6, 0, 6));
        Pair(change, banner, 1, "SimpleAssistantWelcome");
        Disclosure(change, (Panel)welcome, "SimpleSuggestions", Tr("常见问题"), new[] { parts[1], ((Grid)banner.Children[1]).Children[1] });
#endif
    }
}
