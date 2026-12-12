using System;
using System.Collections.Generic;
using TipCL.Presentation;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using Kit = TipCL.App.Ui.Ui;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Extensions;

/// <summary>One per window, never a global theme. Every mutation has a matching
/// inverse, including listeners and the loaded mode button. No page recreation.</summary>
internal sealed partial class SimpleLayoutFeature : ISimpleLayoutFeature
{
    private bool _compact;
    private Action _modeChanged = null!;
#if NETFRAMEWORK
    private MainWindow _window = null!;
#endif

    public void Initialize(Window window, Action modeChanged)
    {
        _modeChanged = modeChanged;
        // First explicit activation means compact. A returning user can have
        // chosen Full. Never reinterpret legacy navigation or layout profiles.
#if NETFRAMEWORK
        _window = (MainWindow)window;
        _compact = _window.Prefs.SimpleLayout ?? true;
#else
        _compact = UiPrefs.Load().SimpleLayout ?? true;
#endif
    }

    private static string Tr(string text) =>
#if NETFRAMEWORK
        I18n.L(text);
#else
        I18nCore.Tr(text);
#endif

    private void SaveMode()
    {
#if NETFRAMEWORK
        _window.Prefs.SimpleLayout = _compact;
        _window.SaveUiPrefs();
#else
        var prefs = UiPrefs.Load();
        prefs.SimpleLayout = _compact;
        prefs.Save();
#endif
    }

    private void ModeSwitch(Changes change, Border slot, Element wordmark)
    {
        var button = Kit.Btn("", BtnKind.Soft);
        button.Name = "SwitchSimpleLayout";
        button.Padding = new Thickness(6, 0, 6, 0);
        button.Margin = new Thickness(6, 0, 0, 0);
        button.Height = 28;
        button.MinWidth = 0;
        button.Focusable = true;
        void Label()
        {
            button.Content = _compact ? Tr("简洁") : Tr("完整");
            var hint = _compact ? Tr("当前为简洁布局，切换到完整布局") : Tr("当前为完整布局，切换到简洁布局");
            AutomationProperties.SetName(button, hint);
#if NETFRAMEWORK
            button.ToolTip = hint;
#else
            ToolTip.SetTip(button, hint);
#endif
        }
        Label();
        void ToggleMode(object? sender, RoutedEventArgs e)
        {
            _compact = !_compact;
            try { _modeChanged(); }
            catch
            {
                _compact = !_compact;
                _modeChanged();
                throw;
            }
            Label();
            SaveMode();
        }
        change.Hide(wordmark);
        var old = slot.Child;
        change.OnUndo(() => slot.Child = old);
        slot.Child = button;
        button.Click += ToggleMode;
        change.OnUndo(() => button.Click -= ToggleMode);
    }

    public int Columns(int normal) => !_compact ? normal : normal >= 3 ? 2 : 1;

    public IDisposable? Apply(string role, Element anchor, Element[] parts)
    {
        if (!_compact && role != "mode-switch") return null;
        var change = new Changes();
        try
        {
            switch (role)
            {
                case "mode-switch": ModeSwitch(change, (Border)anchor, parts[0]); break;
                case "home.hero": Home(change, (Panel)anchor, parts); break;
                case "library.tools": Library(change, anchor, parts); break;
                case "library.version": Version(change, (Border)anchor, parts); break;
                case "download.sources": Downloads(change, (Grid)anchor, parts); break;
                case "download.filters":
                    change.Margin(anchor, new Thickness(10, 0, 10, 0));
                    change.Margin(parts[2], new Thickness(10, 0, 10, 10));
                    break;
                case "extensions.tabs": change.Margin(anchor, new Thickness(12, 8, 12, 6)); break;
                case "extensions.card": ExtensionRow(change, anchor, parts); break;
                case "settings.nav": Settings(change, (Panel)anchor, parts[0]); break;
                case "tasks.header":
                case "instance.header": CompactHeader(change, (Grid)anchor); break;
                case "account.identity": Identity(change, (Border)anchor, parts[0]); break;
                case "tasks.progress": TaskProgress(change, (Border)anchor, parts[0]); break;
                case "multiplayer.status": ConnectionStatus(change, (Border)anchor, parts); break;
                case "assistant.welcome": Assistant(change, anchor, parts); break;
#if !NETFRAMEWORK
                case "assistant.header": AssistantHeader(change, (Grid)anchor, parts[0]); break;
#endif
                default:
                    if (role.StartsWith("blocks:", StringComparison.Ordinal)) Blocks(change, anchor, role);
                    break;
            }
            return change;
        }
        catch { change.Dispose(); throw; }
    }

    // Record only properties owned by this contribution. Dynamic visibility,
    // template resources, focus, selection and text remain with the launcher.
    private sealed class Changes : IDisposable
    {
        private readonly Stack<Action> _undo = new();

        internal void OnUndo(Action action) => _undo.Push(action);

        internal void Set<T>(T before, T after, Action<T> write)
        {
            if (EqualityComparer<T>.Default.Equals(before, after)) return;
            OnUndo(() => write(before));
            write(after);
        }

        internal void Margin(Element control, Thickness margin)
            => Set(control.Margin, margin, v => control.Margin = v);

        internal void Hide(Element control)
        {
#if NETFRAMEWORK
            Set(control.Visibility, Visibility.Collapsed, v => control.Visibility = v);
#else
            Set(control.IsVisible, false, v => control.IsVisible = v);
#endif
        }

        internal void Move(Panel parent, Element child, int index)
        {
            int old = parent.Children.IndexOf(child);
            if (old < 0 || old == index) return;
            void Place(int to)
            {
                parent.Children.Remove(child);
                parent.Children.Insert(Math.Min(to, parent.Children.Count), child);
            }
            OnUndo(() => Place(old));
            Place(index);
        }

        public void Dispose()
        {
            while (_undo.Count > 0) _undo.Pop()();
        }
    }
}
