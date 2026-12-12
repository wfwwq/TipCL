using System;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace TipCL.Pages;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
namespace TipCL.App.Pages.Launch;
#endif

/// <summary>Observe without capturing: taps, scrolling and text selection
/// belong to the original control until a deliberate stationary hold wins.</summary>
internal static class HomeCardHold
{
    private const int DelayMs = 550;
    private const int Slop = 8;

    // The compact pack makes the native glass controls focusable. Forward
    // keyboard activation to the same selection, configuration and navigation
    // paths without creating proxy buttons or synthesizing pointer events.
    internal static void LaunchKey(
#if NETFRAMEWORK
        FrameworkElement target,
#else
        Control target,
#endif
        Action activate)
    {
        target.KeyDown += (_, e) =>
        {
            if (!target.IsFocused || e.Key is not (Key.Enter or Key.Space) ||
                !TipCL.Presentation.SimpleLayoutHost.IsCompact(target)) return;
#if NETFRAMEWORK
            if (e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None) return;
#else
            if (e.KeyModifiers != KeyModifiers.None) return;
#endif
            e.Handled = true;
            activate();
        };
    }

    private static bool CanStart(Visual? source, Grid root)
    {
        while (source != root && source != null)
        {
            if (source is Button or TextBox or ComboBox or Slider or Thumb or ScrollBar or CheckBox) return false;
#if NETFRAMEWORK
            source = VisualTreeHelper.GetParent(source) as Visual;
#else
            source = source.GetVisualParent();
#endif
        }
        return source == root;
    }

    internal static void Watch(Grid root, Func<bool> editing, Action begin, Action? cancel = null,
        Action? leaving = null)
    {
        root.Focusable = true;
        AutomationProperties.SetName(root, HomeCardOptions.Tr("调整首页卡片"));
        AutomationProperties.SetHelpText(root, HomeCardOptions.Tr("长按首页卡片或按 F2 编辑"));
        var hold = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DelayMs) };
        Point origin = default;
        bool dragged = false;
        Window? window = null;
        void Cancel()
        {
            hold.Stop();
            if (window != null) window.Deactivated -= Deactivated;
            window = null;
        }
        void Deactivated(object? sender, EventArgs e) => Cancel();
        void Down(Visual? source, Point position)
        {
            Cancel();
            if (editing() || !CanStart(source, root)) return;
#if NETFRAMEWORK
            window = Window.GetWindow(root);
#else
            window = TopLevel.GetTopLevel(root) as Window;
#endif
            if (window == null) return;
            window.Deactivated += Deactivated;
            origin = position;
            hold.Start();
        }
        void Move(Point position)
        {
            if (!hold.IsEnabled) return;
            double dx = position.X - origin.X, dy = position.Y - origin.Y;
            if (dx * dx + dy * dy <= Slop * Slop) return;
            dragged = true;
            Cancel();
        }
        void KeyDown(object? sender, KeyEventArgs e)
        {
            Cancel();
#if NETFRAMEWORK
            if (Keyboard.Modifiers != ModifierKeys.None || e.IsRepeat) return;
#else
            if (e.KeyModifiers != KeyModifiers.None) return;
#endif
            if (e.Key == Key.F2 && !editing())
            {
                e.Handled = true;
                begin();
            }
            else if (e.Key == Key.Escape && editing() && cancel != null)
            {
                e.Handled = true;
                cancel();
            }
        }

#if NETFRAMEWORK
        root.PreviewKeyDown += KeyDown;
        root.PreviewMouseDown += (_, e) =>
        {
            Cancel();
            dragged = false;
            if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None)
                Down(e.OriginalSource as Visual, e.GetPosition(root));
        };
        root.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) Move(e.GetPosition(root));
            else Cancel();
        };
        root.PreviewMouseWheel += delegate { Cancel(); };
        root.MouseLeave += delegate { Cancel(); };
        root.LostMouseCapture += delegate { Cancel(); };
        root.PreviewMouseUp += (_, e) =>
        {
            Cancel();
            if (e.ChangedButton != MouseButton.Left) return;
            if (dragged && Mouse.Captured == null) e.Handled = true;
            dragged = false;
            if (!root.IsMouseCaptured) return;
            e.Handled = true;
            root.ReleaseMouseCapture();
        };
        hold.Tick += delegate
        {
            Cancel();
            if (!root.IsVisible || !root.IsMouseOver || editing() || Mouse.LeftButton != MouseButtonState.Pressed) return;
            if (root.CaptureMouse()) begin();
        };
        root.Unloaded += delegate
        {
            Cancel();
            if (root.IsMouseCaptured) root.ReleaseMouseCapture();
            leaving?.Invoke();
        };
#else
        IPointer? pointer = null;
        IInputElement? target = null;
        root.AddHandler(InputElement.KeyDownEvent, KeyDown, RoutingStrategies.Tunnel);
        root.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            Cancel();
            dragged = false;
            if (!e.Pointer.IsPrimary || e.ClickCount != 1 || e.KeyModifiers != KeyModifiers.None ||
                e.GetCurrentPoint(root).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            pointer = e.Pointer;
            target = pointer.Captured;
            Down(e.Source as Visual, e.GetPosition(root));
        }, RoutingStrategies.Tunnel);
        root.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (pointer == e.Pointer && e.GetCurrentPoint(root).Properties.IsLeftButtonPressed)
                Move(e.GetPosition(root));
            else Cancel();
        }, RoutingStrategies.Tunnel);
        root.AddHandler(InputElement.PointerWheelChangedEvent, delegate { Cancel(); }, RoutingStrategies.Tunnel);
        root.PointerExited += (_, e) =>
        {
            // Capture can synthesize exit before a move inside the same card.
            if (pointer != e.Pointer || new Rect(root.Bounds.Size).Contains(e.GetPosition(root))) return;
            if (hold.IsEnabled) dragged = true;
            Cancel();
        };
        root.PointerCaptureLost += delegate { Cancel(); };
        root.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            Cancel();
            if (pointer != e.Pointer) return;
            // Suppress raw release-to-open gestures after a drag; leave any
            // transferred capture (e.g. a scroll gesture) to its new owner.
            if (dragged && e.Pointer.Captured == target) e.Handled = true;
            pointer = null;
            target = null;
            if (e.Pointer.Captured != root) return;
            e.Handled = true;
            e.Pointer.Capture(null);
        }, RoutingStrategies.Tunnel);
        hold.Tick += delegate
        {
            Cancel();
            if (!root.IsEffectivelyVisible || root.GetVisualRoot() == null || editing() ||
                pointer == null || pointer.Captured != target) return;
            pointer.Capture(root);
            if (pointer.Captured == root) begin();
        };
        root.DetachedFromVisualTree += delegate
        {
            Cancel();
            if (pointer?.Captured == root) pointer.Capture(null);
            pointer = null;
            target = null;
            leaving?.Invoke();
        };
#endif
    }
}
