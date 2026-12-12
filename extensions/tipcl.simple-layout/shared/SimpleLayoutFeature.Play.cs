using System;
using System.Linq;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Pages;
using TipCL.Pages.Layout;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TipCL.App.Pages.Layout;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    // Keep each command and its state in the original launcher. Undo in reverse
    // order so a mode toggle restores exact child order, even across a refresh.
    private static void InTray(Changes change, Panel tray, Element item)
    {
        if (item.Parent is not Panel source) return;
        int index = source.Children.IndexOf(item);
        change.OnUndo(() =>
        {
            tray.Children.Remove(item);
            source.Children.Insert(index, item);
        });
        source.Children.Remove(item);
        change.Margin(item, new Thickness(0, 0, 8, 4));
        tray.Children.Add(item);
    }

    private static void LaunchTools(Changes change, Panel hero, Element[] parts)
    {
        var commands = (Panel)parts[3];
        var tray = new WrapPanel { Name = "CompactLaunchTools", Margin = new Thickness(0, 10, 0, 0) };
        change.OnUndo(() => hero.Children.Remove(tray));
        hero.Children.Insert(hero.Children.IndexOf(parts[4]) + 1, tray);
        change.Margin(commands, new Thickness(0));
        var row = commands.Children.Cast<Element>().ToArray();
        foreach (var command in row.Skip(2)) InTray(change, tray, command);
        // The launcher still swaps Start and Stop and owns busy/error visibility.
        foreach (var primary in row.Take(2))
        {
            change.Margin(primary, new Thickness(0));
            change.Set(primary.MinWidth, 218, v => primary.MinWidth = v);
            change.Set(primary.Height, 52, v => primary.Height = v);
        }
        foreach (var utility in row.Skip(2).Take(2))
            change.Set(utility.Height, 36, v => utility.Height = v);
#if !NETFRAMEWORK
        // On Linux the fallback font can measure ExtraBold Latin text at zero
        // height. The button's panel content also needs an explicit spoken name.
        if (row[0] is Border { Child: Button { Content: Panel line } start } &&
            line.Children.Count > 1 && line.Children[1] is TextBlock label)
        {
            change.Set(label.FontWeight, FontWeight.Bold, v => label.FontWeight = v);
            change.Set(AutomationProperties.GetName(start), label.Text, v => AutomationProperties.SetName(start, v));
        }
        if (parts.Length > 5 && parts[5] is TextBlock version)
        {
            change.Set(version.MaxWidth, 200, v => version.MaxWidth = v);
            change.Set(version.TextTrimming, TextTrimming.CharacterEllipsis, v => version.TextTrimming = v);
        }
#endif
        void KeyTarget(Element target, string caption)
        {
            change.Set(target.Focusable, true, v => target.Focusable = v);
            change.Set(AutomationProperties.GetName(target), caption, v => AutomationProperties.SetName(target, v));
        }
        KeyTarget(parts[1], Tr("选择实例"));
        KeyTarget(row[2], Tr("启动配置"));
        KeyTarget(row[3], Tr("联机"));
        Disclosure(change, tray, "SimpleLaunchDetails", Tr("详情"), new[] { parts[0], parts[2] });
    }

    // Only DefaultLayout binds these grids. No writes to the layout editor's
    // document or geometry; restore the factory cells when the pack steps out.
    private static void PlayGrid(Changes change, Element blocks, string role)
    {
        if (blocks is not GridCanvasPanel grid || role is not ("blocks:multiplayer" or "blocks:playtime")) return;
        var factory = role == "blocks:multiplayer" ? PageDefaultLayouts.Multiplayer() : PageDefaultLayouts.Playtime();
        var surface = role == "blocks:multiplayer" ? PageDefaultLayouts.Multiplayer() : PageDefaultLayouts.Playtime();
        var (mode, cols, row, gap) = (grid.Mode, grid.Cols, grid.RowH, grid.Gap);
        bool? wide = null;
        void Arrange(double width)
        {
            bool split = width >= 840;
            if (wide == split) return;
            wide = split;
            void At(string id, int y, int x = 0, int span = 12)
            {
                var block = surface.Blocks.Single(b => b.Id == id);
                block.X = x;
                block.Y = y;
                block.W = block.Span = span;
            }
            if (role == "blocks:multiplayer")
            {
                At("state", 1, 0, split ? 5 : 12);
                At("actions", split ? 1 : 2, split ? 5 : 0, split ? 7 : 12);
                At("room", split ? 2 : 3, 0, split ? 5 : 12);
                At("players", split ? 2 : 4, split ? 5 : 0, split ? 7 : 12);
                At("nodes", split ? 3 : 5);
            }
            else
            {
                At("total", 0, 0, split ? 4 : 12);
                At("range", split ? 0 : 1, split ? 4 : 0, split ? 8 : 12);
                At("list", split ? 1 : 2);
            }
            grid.SetLayout(mode, cols, row, 8, surface);
        }
        void Resize(object? _, SizeChangedEventArgs args) => Arrange(args.NewSize.Width);
        change.OnUndo(() =>
        {
            grid.SizeChanged -= Resize;
            grid.SetLayout(mode, cols, row, gap, factory);
        });
        grid.SizeChanged += Resize;
#if NETFRAMEWORK
        Arrange(grid.ActualWidth);
#else
        // Avalonia's canvas measures through a zero-size child host, so
        // revealing a row alone cannot invalidate its containing grid.
        void AfterDisclosure(object? _, Avalonia.Interactivity.RoutedEventArgs args)
        {
            if (args.Source is Button { Name: "CompactNetworkSettings" or "CompactNetworkInfo"
                or "SimpleNetworkHelp" or "CompactStatsOptions" })
                Avalonia.Threading.Dispatcher.UIThread.Post(grid.InvalidateMeasure, Avalonia.Threading.DispatcherPriority.Loaded);
        }
        grid.AddHandler(Button.ClickEvent, AfterDisclosure, handledEventsToo: true);
        change.OnUndo(() => grid.RemoveHandler(Button.ClickEvent, AfterDisclosure));
        Arrange(grid.Bounds.Width);
#endif
    }

    partial void ApplyPlay(Changes change, string role, Element anchor, Element[] parts)
    {
        switch (role)
        {
            case "play.network-action":
                var action = (Border)anchor;
                change.Set(action.Padding, new Thickness(12), v => action.Padding = v);
                change.Hide(parts[0]); // decorative letter only; keep all notices and consent text
                break;
            case "play.network-info":
                Disclosure(change, (Panel)anchor, "CompactNetworkInfo", Tr("会合节点与项目"), parts);
                break;
            case "play.servers":
            case "play.range":
                // Server imports and destructive stats actions are secondary.
                // Leave the instance picker, count, add and refresh visible.
                var card = (Border)anchor;
                var previous = card.Child;
                var tray = new WrapPanel { Name = role == "play.range" ? "CompactTimeRange" : "CompactServers" };
                change.OnUndo(() => card.Child = previous);
                card.Child = tray;
                change.Set(card.Padding, new Thickness(10, 10, 10, 6), v => card.Padding = v);
                foreach (var part in parts) InTray(change, tray, part);
                if (role == "play.range")
                    Disclosure(change, tray, "CompactStatsOptions", Tr("更多"), parts.Skip(3).ToArray());
                else
                    Disclosure(change, tray, "CompactServerFiles", Tr("导入与导出"), parts.Skip(3).ToArray());
                break;
#if NETFRAMEWORK
            case "play.server-files":
                Disclosure(change, (Panel)anchor, "CompactServerFiles", Tr("导入与导出"), parts);
                break;
            case "play.server-lan":
                Disclosure(change, (Panel)anchor, "CompactLanHint", Tr("局域网"), parts);
                break;
#endif
            case "play.total":
                var total = (Border)anchor;
                var metric = (TextBlock)parts[0];
                change.Set(total.Padding, new Thickness(12, 8, 12, 8), v => total.Padding = v);
                change.Set(metric.FontSize, 21, v => metric.FontSize = v);
                if (metric.Parent is Panel column) Pair(change, column, 0, "CompactPlaytimeTotal");
                if (total.Child is Grid body) change.Hide((Element)body.Children[1]);
                break;
            case "play.metric-row":
                change.Hide(parts[0]); // duplicate duration; the live value remains on the right
                break;
        }
    }
}
