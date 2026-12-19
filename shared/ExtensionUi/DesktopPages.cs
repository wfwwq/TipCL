using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using TipCL.Pages;
#else
using Avalonia.Controls;
using Avalonia.Threading;
using TipCL.App.Common;
#endif

namespace TipCL.Presentation;

/// <summary>The built-in bundles belong to the process. Instantiated controls
/// and overrides are per-window; native pages remain in the shell cache.</summary>
internal sealed class DesktopPages : IDisposable
{
    private sealed class Lifetime : IDisposable
    {
        private readonly DefaultServiceBundle _services;
        private readonly DesktopPageBundle _pages;
        internal Lifetime(CompositionHost host)
        {
            _services = new DefaultServiceBundle(host);
            try { _pages = new DesktopPageBundle(host); }
            catch { _services.Dispose(); throw; }
        }

        public void Dispose()
        {
            _pages.Dispose();
            _services.Dispose();
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CompositionHost, Lazy<Lifetime>> Bundles = new();
    internal static void EnsureDefaults() =>
        _ = Bundles.GetValue(CompositionHost.Current, host => new Lazy<Lifetime>(() => new Lifetime(host))).Value;

    internal static void Shutdown()
    {
        var host = CompositionHost.Current;
        if (!Bundles.TryGetValue(host, out var life)) return;
        Bundles.Remove(host);
        if (life.IsValueCreated) life.Value.Dispose();
    }

    private readonly CompositionHost _host;
    private readonly Window _window;
    private readonly Func<string> _current;
    private readonly Func<NativePageFactory, PageBase> _native;
    private readonly Action<string> _refresh, _openOriginal, _navigate;
    private readonly Dictionary<string, (IPageProvider Provider, PageBase Page)> _replacements = new();
    private string? _originalVisit;
    private bool _disposed;

    internal DesktopPages(Window window, Func<string> current, Func<NativePageFactory, PageBase> native,
        Action<string> refresh, Action<string> openOriginal, Action<string> navigate)
    {
        EnsureDefaults();
        _host = CompositionHost.Current;
        _window = window;
        _current = current;
        _native = native;
        _refresh = refresh;
        _openOriginal = openOriginal;
        _navigate = navigate;
        _host.Changed += Changed;
        window.Closed += (_, _) => Dispose();
    }

    internal PageBase? Resolve(string id, bool original = false)
    {
        if (_current() != _originalVisit) _originalVisit = null;
        var fallback = DesktopPageBundle.Find(id);
        if (fallback == null || _disposed) return null;
        if (original) return _native(fallback);
        string key = "page." + id;
        var selected = _host.Resolve<IPageProvider>(key);
        if (selected == null || ReferenceEquals(selected, fallback)) return _native(fallback);
        if (_replacements.TryGetValue(id, out var prior) && ReferenceEquals(selected, prior.Provider))
            return prior.Page;

        // Construct before detaching the current page. Unknown representations,
        // invalid descriptors and broken optional factories fail back to normal.
        PageBase? page = null;
        try
        {
            if (selected is NativePageFactory native && native.Id == id) page = native.Create();
            else if (selected is PagePresentation data && SafeRoute(id) && Valid(data))
            {
                bool Active() => !_disposed && page?.IsLoaded == true && _current() == id &&
                    ReferenceEquals(_host.Resolve<IPageProvider>(key), selected);
                page = new PresentationPage(id, data, _host.Provider(key) ?? "",
                    route => { if (Active()) _navigate(route); },
                    () =>
                    {
                        if (!Active()) return;
                        _openOriginal(id);
                        _originalVisit = id;
                    },
                    () => { if (Active()) _host.Select(key, null); });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("Page provider failed ({0}): {1}", id, ex.GetType().Name);
        }
        if (page == null) return _native(fallback);
        _replacements[id] = (selected, page);
        return page;
    }

    internal static bool SafeRoute(string route) => route is "launch" or "library" or "download"
        or "tasks" or "instance" or "multiplayer" or "ai";

    internal static bool Valid(PagePresentation data)
    {
        // No markup, command text, paths or URLs are interpreted here. Keep the
        // shell guard independent of the manifest parser for other data sources.
        static bool Plain(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value!.Length <= max &&
            !value.Any(c => char.IsControl(c) || c == '\u2028' || c == '\u2029' ||
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
        return Plain(data.Title, 64) && data.Cards.Count is >= 1 and <= 8 && data.Cards.All(card =>
            card != null && Plain(card.Title, 64) && Plain(card.Text, 320) &&
            (card.Route == null || SafeRoute(card.Route)));
    }

    private void Changed(string capability)
    {
        if (capability != AppearancePlan.Capability && !capability.StartsWith("page.", StringComparison.Ordinal)) return;
        void Apply()
        {
            if (_disposed) return;
            if (capability == AppearancePlan.Capability)
            {
#if NETFRAMEWORK
                SettingsPage.ApplyVisuals();
                TipCL.Services.Motion.RefreshPolicy();
#else
                ThemeService.Replay();
                FpsOverlay.Apply(FpsOverlay.Enabled);
#endif
                return;
            }
            string id = capability.Substring(5);
            if (_replacements.TryGetValue(id, out var prior)
                && !ReferenceEquals(_host.Resolve<IPageProvider>(capability), prior.Provider))
                _replacements.Remove(id);
            // Keep the explicit original view until the user leaves this route.
            if (_current() == id && _originalVisit != id) _refresh(id);
        }
#if NETFRAMEWORK
        _window.Dispatcher.BeginInvoke(new Action(Apply));
#else
        Dispatcher.UIThread.Post(Apply);
#endif
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _host.Changed -= Changed;
        _replacements.Clear();
    }
}
