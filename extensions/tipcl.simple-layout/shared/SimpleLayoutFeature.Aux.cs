using System;
using System.Linq;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using Element = System.Windows.FrameworkElement;
using BtnKind = TipCL.Services.BtnKind;
using Kit = TipCL.Services.Ui;
using Stack = TipCL.Services.SPanel;
#else
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Element = Avalonia.Controls.Control;
using BtnKind = TipCL.App.Ui.BtnKind;
using Kit = TipCL.App.Ui.Ui;
using Stack = Avalonia.Controls.StackPanel;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    partial void ApplyAux(Changes change, string role, Element anchor, Element[] parts)
    {
        switch (role)
        {
            case "aux.stack":
                AuxSpacing(change, (Stack)anchor);
                break;
            case "aux.empty-tasks":
                // The empty view's binding is released on the first task or mode switch.
                // Restore the original cleanup action without touching its command.
                change.Hide(parts[0]);
                var download = RowCommand(change, (Panel)anchor, "SimpleTaskDownload", Tr("下载"),
                    BtnKind.Soft, () => TipCL.Presentation.SimpleLayoutHost.InvokePrimary(anchor));
                download.HorizontalAlignment = HorizontalAlignment.Center;
                break;
            case "aux.task":
                // Keep the progress line full-width and its throughput next to the task name.
                var title = (TextBlock)parts[0];
                var status = (TextBlock)parts[1];
                var speed = (TextBlock)parts[2];
                if (title.Parent is not Panel labels || speed.Parent is not Grid original) break;
                var line = Kit.G(null, "*,Auto");
                line.Name = "SimpleTaskTitle";
                change.OnUndo(() =>
                {
                    labels.Children.Remove(line);
                    line.Children.Clear();
                    labels.Children.Insert(0, title);
                    original.Children.Add(speed);
                });
                labels.Children.Remove(title);
                original.Children.Remove(speed);
                line.Children.Add(title);
                line.Children.Add(speed); // still in column 1
                labels.Children.Insert(0, line);
                change.Set(title.FontSize, 14, v => title.FontSize = v);
                change.Set(status.TextWrapping, TextWrapping.Wrap, v => status.TextWrapping = v);
                break;
            case "aux.feedback":
                AuxCard(change, (Border)anchor);
                var editor = parts[0];
                change.Set(editor.Height, 96, v => editor.Height = v);
                break;
            case "aux.history":
                AuxCard(change, (Border)anchor);
                if (parts[0].Parent is Stack history)
                {
                    change.Hide((Element)history.Children[0]);
                    AuxFold(change, history, "SimpleFeedbackHistory", Tr("我提交过的"), parts);
                }
                break;
            case "aux.help":
                AuxCard(change, (Border)anchor);
                CompactHeader(change, (Grid)parts[0]);
                break;
            case "aux.card":
                AuxCard(change, (Border)anchor);
                break;
            case "aux.workspace":
                // Give the actions and recovery notice more room than the tree.
                var columns = ((Grid)anchor).ColumnDefinitions;
                change.Set(columns[0].Width, new GridLength(.32, GridUnitType.Star), v => columns[0].Width = v);
                change.Set(columns[0].MinWidth, 168, v => columns[0].MinWidth = v);
                change.Set(columns[0].MaxWidth, 280, v => columns[0].MaxWidth = v);
                change.Set(columns[1].Width, new GridLength(8), v => columns[1].Width = v);
                AuxCard(change, (Border)parts[0]);
                break;
            case "aux.world-info":
                var info = (Stack)anchor;
                AuxFold(change, info, "SimpleWorldInfo", Tr("世界详情"), info.Children.Cast<Element>().ToArray());
                break;
            case "aux.world-tools":
                AuxFold(change, (Panel)anchor, "SimpleWorldTools", Tr("更多"), parts);
                break;
            case "aux.batch":
                AuxFold(change, (Panel)anchor, "SimpleBatchTools", Tr("更多"), parts);
                break;
            case "aux.classic":
                var panel = (Stack)anchor;
                AuxSpacing(change, panel);
                var section = Kit.Txt(Tr("存档"), 14, bold: true);
                section.Name = "SimpleWorldList";
                change.OnUndo(() => panel.Children.Remove(section));
                panel.Children.Insert(panel.Children.IndexOf(parts[0]), section);
                break;
            case "aux.mod-row":
                var row = (Border)anchor;
                change.Set(row.Padding, new Thickness(10, 6, 10, 6), v => row.Padding = v);
                break;
            case "aux.mods":
                AuxFold(change, (Panel)anchor, "SimpleModTools", Tr("更多"), parts);
                break;
            case "aux.version":
                var form = (Stack)anchor;
                change.Set(parts[0].MinWidth, 0, v => parts[0].MinWidth = v);
                foreach (var field in form.Children.Cast<Element>())
                    change.Margin(field, new Thickness(0, 2, 0, 2));
                // Only optional display preferences fold. Never hide commands, security or identity.
                AuxFold(change, form, "SimpleWindowOptions", Tr("窗口设置"), new[] { parts[1], parts[2] });
                break;
#if !NETFRAMEWORK
            case "aux.launcher-import":
                change.Hide(parts[0]); // decorative heading; source count and scan options stay visible
                foreach (Border card in parts.Skip(1)) AuxCard(change, card);
                break;
            case "aux.bedrock":
                var body = (Stack)anchor;
                var method = Kit.Txt(Tr("导入方式"), 14, bold: true);
                method.Name = "SimpleBedrockMode";
                change.OnUndo(() => body.Children.Remove(method));
                body.Children.Insert(body.Children.IndexOf(parts[0]), method);
                foreach (var item in body.Children) change.Margin(item, new Thickness(0, 0, 0, 6));
                break;
#endif
        }
    }

    private static void AuxCard(Changes change, Border card)
    {
        change.Set(card.Padding, new Thickness(12, 10, 12, 10), v => card.Padding = v);
        if (card.Child is Stack stack) AuxSpacing(change, stack);
    }

    private static void AuxSpacing(Changes change, Stack stack)
    {
        change.Set(stack.Spacing, 8, v =>
        {
            stack.Spacing = v;
#if NETFRAMEWORK
            stack.InvalidateMeasure();
#endif
        });
    }

    // Keep focus on an already-open editor. Place the accessible toggle before
    // vertical sections so keyboard users reach the revealed controls with Tab.
    private static void AuxFold(Changes change, Panel owner, string name, string label, Element[] details)
    {
        Disclosure(change, owner, name, label, details);
        var toggle = (Button)owner.Children[owner.Children.Count - 1];
        if (owner is Stack { Orientation: Orientation.Vertical })
            change.Move(owner, toggle, owner.Children.IndexOf(details[0]));
    }
}
