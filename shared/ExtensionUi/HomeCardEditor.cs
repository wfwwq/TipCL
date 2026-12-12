using System;
using System.Collections.Generic;
using System.Linq;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TipCL.Services;
using Kit = TipCL.Services.Ui;
namespace TipCL.Pages;
#else
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using TipCL.App.Ui;
using Kit = TipCL.App.Ui.Ui;
namespace TipCL.App.Pages.Launch;
#endif

/// <summary>Transient controls for the built-in cards. No writes until Done.
/// The optional layout pack has its own editor and only shares the entry gesture.</summary>
internal sealed class HomeCardEditor
{
    private readonly Grid _root;
    private readonly Func<bool, HomeCardOptions> _read;
    private readonly Action<HomeCardOptions> _preview, _save;
    private readonly Action<bool> _reserveHeader;
    private readonly Dictionary<string, (Grid Frame, Border Body)> _cards = new();
    private readonly List<Action> _restore = new();
    private readonly DispatcherTimer _motion = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly List<RotateTransform> _angles = new();
    private readonly Button _manage, _done;
    private readonly Panel _bar;
    private HomeCardOptions? _draft;
    private int _step;

    internal bool Editing => _draft != null;
    internal bool Compact { get; private set; }
    private static string Tr(string text) => HomeCardOptions.Tr(text);

    internal HomeCardEditor(Grid root, Func<bool, HomeCardOptions> read, Action<HomeCardOptions> preview,
        Action<HomeCardOptions> save, Action<bool> reserveHeader)
    {
        _root = root;
        _read = read;
        _preview = preview;
        _save = save;
        _reserveHeader = reserveHeader;
        _manage = Kit.Btn(Tr("添加与排序"), BtnKind.Normal, async delegate
        {
            if (_draft is not { } current || !_manage!.IsEnabled) return;
            _manage.IsEnabled = false;
            try
            {
                var changes = current.Copy();
                if (await changes.ShowAsync() && ReferenceEquals(current, _draft))
                {
                    _draft = changes;
                    Redraw();
                }
            }
            finally
            {
                _manage.IsEnabled = true;
                if (Editing) _manage.Focus();
            }
        });
        _manage.Name = "ManageHomeCards";
        var cancel = Kit.Btn(Tr("取消"), BtnKind.Normal, delegate { Finish(false); });
        cancel.Name = "CancelHomeCards";
        _done = Kit.Btn(Tr("完成"), BtnKind.Primary, delegate { Finish(true); });
        _done.Name = "DoneHomeCards";
        _bar = Kit.H(6, _manage, cancel, _done);
        _bar.Name = "HomeCardTools";
        _bar.Margin = new Thickness(0, 6, 20, 6);
        _bar.HorizontalAlignment = HorizontalAlignment.Right;
        _bar.VerticalAlignment = VerticalAlignment.Top;
#if NETFRAMEWORK
        Panel.SetZIndex(_bar, 5);
#endif
        _motion.Tick += delegate
        {
            if (!Motion.Enabled || !Editing)
            {
                StopMotion();
                return;
            }
            // An alternating, sub-degree rotation. Never move the hit target for launch.
            double tilt = 0.32 * Math.Sin(++_step * Math.PI / 3);
            for (int i = 0; i < _angles.Count; ++i)
                _angles[i].Angle = (i % 2 == 0 ? tilt : -tilt);
        };
        HomeCardHold.Watch(root, () => Editing, Begin, () => Finish(false), () => Finish(false, false));
        TipCL.Presentation.SimpleLayoutHost.BindGrid(root, RefreshMode);
    }

    private void RefreshMode()
    {
        // A mode switch must never transfer an open draft to another profile.
        if (Editing) return;
        bool compact = TipCL.Presentation.SimpleLayoutHost.IsCompact(_root);
        if (Compact == compact) return;
        var previous = _read(Compact);
        Compact = compact;
        var next = _read(Compact);
        if (!previous.Cards.SequenceEqual(next.Cards)) _preview(next);
    }

    internal void Register(string id, Grid frame, Border body)
    {
        frame.Name = "HomeCard_" + id;
        _cards[id] = (frame, body);
    }

    private void Begin()
    {
        if (Editing) return;
        _draft = _read(Compact);
        _reserveHeader(true);
        _root.Children.Add(_bar);
        _done.Focus();
        Paint();
    }

    private void Finish(bool apply, bool focus = true)
    {
        if (_draft is not { } current) return;
        var original = _read(Compact);
        bool changed = !current.Preference().SequenceEqual(original.Preference());
        if (apply && changed) _save(current);
        _draft = null;
        Clear();
        _root.Children.Remove(_bar);
        _reserveHeader(false);
        if (!apply && changed) _preview(original);
        if (focus)
        {
            RefreshMode();
            _root.Focus();
        }
    }

    private void Redraw()
    {
        Clear();
        _preview(_draft!);
        Paint();
        _manage.Focus();
    }

    private void Paint()
    {
        bool animate = Motion.Enabled;
#if !NETFRAMEWORK
        // Settings may not have been opened yet in this process.
        animate = animate && TipCL.Core.Py.Truthy(TipCL.Core.Launcher.Config.CONFIG.Get("ui_motion", true));
#endif
        foreach (var (id, title, visible) in _draft!.Cards)
        {
            if (!visible || !_cards.TryGetValue(id, out var card)) continue;
            var frame = card.Frame;
            var remove = Kit.Btn("−", BtnKind.Normal);
            remove.Name = "RemoveHomeCard_" + id;
            remove.Width = remove.Height = 30;
            remove.MinWidth = remove.MinHeight = 0;
            remove.HorizontalContentAlignment = HorizontalAlignment.Center;
            remove.VerticalContentAlignment = VerticalAlignment.Center;
            remove.Content = new TextBlock { Text = "−", FontSize = 19 };
            remove.Padding = new Thickness(0);
            remove.Margin = new Thickness(0, 3, 3, 0);
            remove.HorizontalAlignment = HorizontalAlignment.Right;
            remove.VerticalAlignment = VerticalAlignment.Top;
            HomeCardOptions.Describe(remove, string.Format(Tr("移除{0}"), title));
            remove.Click += delegate
            {
                if (_draft != null && _draft.Hide(id)) Redraw();
            };
            frame.Children.Add(remove);
            _restore.Add(() => frame.Children.Remove(remove));
            if (!animate) continue;
            var turn = new RotateTransform();
            _angles.Add(turn);
#if NETFRAMEWORK
            frame.RenderTransformOrigin = new Point(0.5, 0.5);
#endif
            frame.RenderTransform = turn;
            _restore.Add(() => frame.RenderTransform = null);
        }
        foreach (var (_, body) in _cards.Values)
        {
            // The editing buttons are siblings, not children of the live card.
            // Keep pointer AND keyboard away from the original actions.
            body.IsHitTestVisible = false;
            body.IsEnabled = false;
            _restore.Add(() => { body.IsEnabled = true; body.IsHitTestVisible = true; });
        }
        if (_angles.Count != 0) _motion.Start();
    }

    private void StopMotion()
    {
        _motion.Stop();
        foreach (var turn in _angles) turn.Angle = 0;
        _angles.Clear();
    }

    private void Clear()
    {
        StopMotion();
        foreach (var reset in _restore) reset();
        _restore.Clear();
    }
}
