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

// Optional: an earlier pack that implements only the original contract still loads.
internal interface ICompactPresentation
{
    bool Compact { get; }
}

internal sealed class SimpleLayoutHost
{
    private static readonly ConditionalWeakTable<Window, SimpleLayoutHost> Windows = new();
    private static readonly ConditionalWeakTable<Element, Action> PrimaryActions = new();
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
        // An owned dialog belongs to its launcher's presentation, not to
        // another open window or a process-wide preference.
        for (; window != null; window = window.Owner as Window)
            if (Windows.TryGetValue(window, out var host)) return host;
        return null;
    }

    internal static void Bind(Element anchor, string role, params Element[] parts)
        => _ = new Binding(anchor, role, parts, null);

    // A row contributes its own primary command, not a copy of its validation
    // or launch logic. A detached control cannot trigger a stale command.
    internal static void BindAction(Element anchor, string role, Action primary, params Element[] parts)
    {
        PrimaryActions.Add(anchor, primary);
        Bind(anchor, role, parts);
    }

    internal static void InvokePrimary(Element anchor)
    {
        if (anchor.IsLoaded && anchor.IsEnabled && IsCompact(anchor) && PrimaryActions.TryGetValue(anchor, out var command))
            command();
    }

#if NETFRAMEWORK
    // A modeless repair window has no Owner. Resolve its presentation from
    // the originating launcher, but retain the panel's own attach/detach.
    internal static void BindFrom(MainWindow context, Element anchor, string role, params Element[] parts)
        => _ = new Binding(anchor, role, parts, null, context);
#endif

    internal static void BindGrid(Element grid, Action reflow)
        => _ = new Binding(grid, "grid", Array.Empty<Element>(), reflow);

    internal static bool IsCompact(Element anchor)
        => For(anchor)?._active is ICompactPresentation { Compact: true };

    internal static int Columns(Element grid, int normalColumnCount)
        => For(grid)?._active?.Columns(normalColumnCount) ?? normalColumnCount;

    // Loaded/Unloaded pairs cover cached pages and late content (search results,
    // asynchronous catalog rows). The window keeps no detached page references.
    private sealed class Binding
    {
        internal readonly string Role;
        private readonly Element _anchor;
        private readonly Element _context;
        private readonly Element[] _parts;
        private readonly Action? _reflow;
        private SimpleLayoutHost? _host;
        private IDisposable? _applied;

        internal Binding(Element anchor, string role, Element[] parts, Action? reflow, Element? context = null)
        {
            _anchor = anchor;
            _context = context ?? anchor;
            Role = role;
            _parts = parts;
            _reflow = reflow;
            anchor.Loaded += (_, _) => Attach();
            anchor.Unloaded += (_, _) => Detach();
            if (anchor.IsLoaded) Attach();
        }

        private void Attach()
        {
            var host = For(_context);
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
