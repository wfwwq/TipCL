using System;
using System.Linq;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Pages;
using TipCL.Pages.Layout;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Interactivity;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Settings;
using TipCL.App.Ui;
using Kit = TipCL.App.Ui.Ui;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Extensions;

internal sealed partial class SimpleLayoutFeature
{
    // Keep the launcher's actual ordered tabs (including user-defined ones).
    // The native scroller brings focused tabs into view and the arrows give
    // mouse users a way to reach overflow without changing the saved shell.
    private static void ShellTabs(Changes change, Panel tabs, Element accountName)
    {
        if (tabs.Parent is not Grid parent) return;
        int index = parent.Children.IndexOf(tabs);
        var strip = Kit.G(null, "Auto,*,Auto");
        strip.Name = "SimpleShellTabs";
        Grid.SetColumn(strip, Grid.GetColumn(tabs));
        var viewer = new ScrollViewer
        {
            Name = "SimpleTabViewport",
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(0)
        };
        Grid.SetColumn(viewer, 1);
        strip.Children.Add(viewer);
        Button Step(int direction, string label)
        {
            var button = Kit.Btn(direction < 0 ? "‹" : "›", BtnKind.Ghost);
            button.Name = direction < 0 ? "SimplePreviousTabs" : "SimpleNextTabs";
            button.Width = 26;
            button.MinWidth = 0;
            button.Padding = new Thickness(0);
            button.Focusable = true;
            AutomationProperties.SetName(button, Tr(label));
#if NETFRAMEWORK
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(button, true);
#endif
            void Scroll(object? sender, RoutedEventArgs args)
            {
#if NETFRAMEWORK
                viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset + direction * Math.Max(48, viewer.ViewportWidth - 30));
#else
                viewer.Offset = new Vector(viewer.Offset.X + direction * Math.Max(48, viewer.Viewport.Width - 30), 0);
#endif
            }
            button.Click += Scroll;
            change.OnUndo(() => button.Click -= Scroll);
            Grid.SetColumn(button, direction < 0 ? 0 : 2);
            strip.Children.Add(button);
            return button;
        }
        var left = Step(-1, "上一页");
        var right = Step(1, "下一页");
        void Adapt(object? sender, SizeChangedEventArgs args)
        {
#if NETFRAMEWORK
            bool overflow = tabs.DesiredSize.Width > strip.ActualWidth + 1;
            left.Visibility = right.Visibility = overflow ? Visibility.Visible : Visibility.Collapsed;
#else
            bool overflow = tabs.DesiredSize.Width > strip.Bounds.Width + 1;
            left.IsVisible = right.IsVisible = overflow;
#endif
        }
        change.Set(accountName.MaxWidth, Math.Min(80, accountName.MaxWidth), v => accountName.MaxWidth = v);
        change.OnUndo(() =>
        {
            tabs.SizeChanged -= Adapt;
            strip.SizeChanged -= Adapt;
            // A move back to the host can clear focus on the same native tab.
#if NETFRAMEWORK
            var owner = Window.GetWindow(tabs);
            var focused = tabs.IsKeyboardFocusWithin ? System.Windows.Input.Keyboard.FocusedElement as Element : null;
#else
            var owner = TopLevel.GetTopLevel(tabs);
            var manager = owner?.FocusManager;
            var focused = tabs.IsKeyboardFocusWithin ? manager?.GetFocusedElement() as Element : null;
#endif
            viewer.Content = null;
            parent.Children.Remove(strip);
            parent.Children.Insert(index, tabs);
#if NETFRAMEWORK
            if (owner != null && focused is { IsEnabled: true, IsVisible: true }
                && ReferenceEquals(Window.GetWindow(focused), owner) && System.Windows.Input.Keyboard.FocusedElement == null)
                focused.Focus();
#else
            if (owner != null && focused is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true }
                && ReferenceEquals(TopLevel.GetTopLevel(focused), owner) && manager?.GetFocusedElement() == null)
                focused.Focus();
#endif
        });
        tabs.SizeChanged += Adapt;
        strip.SizeChanged += Adapt;
        parent.Children.Remove(tabs);
        viewer.Content = tabs;
        parent.Children.Insert(index, strip);
    }

    private static void AccountRow(Changes change, Panel tags, Panel commands)
    {
        if (tags.Parent is not Panel body || body.Children.Count != 2 ||
            body.Children[1] is not TextBlock id || commands.Children.Count == 0) return;
        var labels = new WrapPanel();
        var actions = new WrapPanel();
        var originals = tags.Children.Cast<Element>().ToArray();
        var buttons = commands.Children.Cast<Element>().ToArray();
        change.OnUndo(() =>
        {
            body.Children.Remove(labels);
            body.Children.Remove(actions);
            labels.Children.Clear();
            actions.Children.Clear();
            foreach (var label in originals) tags.Children.Add(label);
            foreach (var button in buttons) commands.Children.Add(button);
        });
        change.Hide(tags);
        change.Hide(commands);
        change.Set(id.TextWrapping, TextWrapping.Wrap, v => id.TextWrapping = v);
        tags.Children.Clear();
        commands.Children.Clear();
        foreach (var label in originals)
        {
            change.Margin(label, new Thickness(0, 2, 6, 2));
            labels.Children.Add(label);
        }
        foreach (var button in buttons)
        {
            change.Margin(button, new Thickness(0, 2, 6, 2));
            actions.Children.Add(button);
        }
        body.Children.Insert(0, labels);
        body.Children.Add(actions);
        // Keep activation, status and sign-in provider in the first layer.
        // The original confirmation still handles removal from the detail row.
        Disclosure(change, actions, "SimpleAccountDetails", Tr("账号详情"),
            new Element[] { id, buttons[buttons.Length - 1] });
    }

    private static void JavaSettings(Changes change, Element anchor, Border install)
    {
        if (anchor is not BlockHost { Sections: { } sections } || install.Child is not Element content) return;
        change.OnUndo(() => sections.ShowSection(null));
        sections.ShowSection(new LayoutSection(new[] { "defaults", "install", "list", "intro" }));
        // Reuse the existing controls, handlers and vendor selection, so that
        // search can open the actual live panel without creating a new editor.
        install.Child = null;
        var fold = Fold("SimpleJavaInstall", Tr("下载新运行时"), content);
        change.OnUndo(() => { fold.Content = null; install.Child = content; });
        install.Child = fold;
    }
}
