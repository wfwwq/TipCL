using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia.Controls;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.Presentation;

// Only named presentation slots cross this boundary. All visual choices and the
// mode switch are in the verified extension, never in the base launcher.
internal interface ISimpleLayoutFeature
{
    void Initialize(Window window, Action modeChanged);
    IDisposable? Apply(string role, Element anchor, Element[] parts);
    int Columns(int normal);
}

internal sealed class SimpleLayoutHost
{
    private static readonly ConditionalWeakTable<Window, SimpleLayoutHost> Windows = new();
    private readonly List<Binding> _attached = new();
    private ISimpleLayoutFeature? _active;

    internal static void Connect(Window window)
    {
        var host = new SimpleLayoutHost();
        Windows.Add(window, host);
        var registration = ExtensionPacks.RegisterRefresh(ExtensionPacks.SimpleLayout, () => Refresh(window));
        window.Closed += (_, _) =>
        {
            registration.Dispose();
            Windows.Remove(window);
            foreach (var slot in host._attached.ToArray()) slot.Detach();
        };
        Refresh(window);
    }

    internal static void Refresh(Window window)
    {
        if (!Windows.TryGetValue(window, out var host)) return;
        var next = PlayerPack.Open<ISimpleLayoutFeature>(ExtensionPacks.SimpleLayout, "SimpleLayoutFeature");
        next?.Initialize(window, () => host.Rebind(keepSwitch: true));
        var previous = host._active;
        host._active = next;
        try { host.Rebind(keepSwitch: false); }
        catch
        {
            host._active = previous;
            host.Rebind(keepSwitch: false);
            throw;
        }
    }

    private void Rebind(bool keepSwitch)
    {
        foreach (var slot in _attached.ToArray())
            if (!keepSwitch || slot.Role != "mode-switch") slot.Update();
    }

    private static SimpleLayoutHost? For(Element anchor)
    {
#if NETFRAMEWORK
        var window = Window.GetWindow(anchor);
#else
        var window = TopLevel.GetTopLevel(anchor) as Window;
#endif
        return window != null && Windows.TryGetValue(window, out var host) ? host : null;
    }

    internal static void Bind(Element anchor, string role, params Element[] parts)
        => _ = new Binding(anchor, role, parts, null);

    internal static void BindGrid(Element grid, Action reflow)
        => _ = new Binding(grid, "grid", Array.Empty<Element>(), reflow);

    internal static int Columns(Element grid, int normalColumnCount)
        => For(grid)?._active?.Columns(normalColumnCount) ?? normalColumnCount;

    // Loaded/Unloaded pairs cover cached pages and late content (search results,
    // asynchronous catalog rows). The window keeps no detached page references.
    private sealed class Binding
    {
        internal readonly string Role;
        private readonly Element _anchor;
        private readonly Element[] _parts;
        private readonly Action? _reflow;
        private SimpleLayoutHost? _host;
        private IDisposable? _applied;

        internal Binding(Element anchor, string role, Element[] parts, Action? reflow)
        {
            _anchor = anchor;
            Role = role;
            _parts = parts;
            _reflow = reflow;
            anchor.Loaded += (_, _) => Attach();
            anchor.Unloaded += (_, _) => Detach();
            if (anchor.IsLoaded) Attach();
        }

        private void Attach()
        {
            var host = For(_anchor);
            if (host == null || host == _host) return;
            Detach();
            _host = host;
            host._attached.Add(this);
            Update();
        }

        internal void Update()
        {
            _applied?.Dispose();
            _applied = null;
            if (_host == null) return;
            if (_reflow != null) _reflow();
            else _applied = _host._active?.Apply(Role, _anchor, _parts);
        }

        internal void Detach()
        {
            _host?._attached.Remove(this);
            _host = null;
            _applied?.Dispose();
            _applied = null;
        }
    }
}
