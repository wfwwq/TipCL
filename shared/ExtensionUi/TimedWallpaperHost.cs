using System;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using Element = System.Windows.FrameworkElement;
namespace TipCL.Services;
#else
using Avalonia.Controls;
using Element = Avalonia.Controls.Control;
namespace TipCL.App.Common;
#endif

internal interface ITimedWallpaper
{
    Element Background(Action<bool> visibility);
    Element Settings();
    void ValidateRefresh();
    void Stop();
}

/// <summary>Host-owned slots. No feature code is referenced or run until the pack is verified and enabled.</summary>
internal static class TimedWallpaper
{
    private static IDisposable? _registration;
    private static event Action? Mounted;
#if !NETFRAMEWORK
    private static IDisposable? _dynamicRegistration;
    private static event Action? DynamicMounted;
#endif

    internal static void EnsureRegistered()
    {
        _registration ??= ExtensionPacks.RegisterRefresh(ExtensionPacks.TimedWallpaper, Refresh, validate: Validate);
#if !NETFRAMEWORK
        _dynamicRegistration ??= ExtensionPacks.RegisterRefresh(ExtensionPacks.Wallpaper, RefreshDynamic, validate: ValidateDynamic);
#endif
    }

    internal static ITimedWallpaper? Open() =>
        PlayerPack.Open<ITimedWallpaper>(ExtensionPacks.TimedWallpaper, "TimedWallpaperFeature");

    private static void Validate()
    {
        // Validate an existing layer before any mutation. Initial activation can still open
        // the editor with a bad schedule, paused, so the player can repair it.
        if (ExtensionPacks.IsEnabled(ExtensionPacks.TimedWallpaper))
            (Open() ?? throw new InvalidOperationException()).ValidateRefresh();
    }

    internal static void Refresh()
    {
        if (ExtensionPacks.IsEnabled(ExtensionPacks.TimedWallpaper) && Open() == null)
            throw new InvalidOperationException();
        Mounted?.Invoke();
    }

    internal static Element Settings() => Slot(null);
    internal static Element Background(Action<bool> visibility) => Slot(visibility);

    private static Border Slot(Action<bool>? visibility)
    {
        var slot = new Border { IsHitTestVisible = visibility == null };
        ITimedWallpaper? current = null;
        void Update()
        {
            var feature = Open();
            Element? child = visibility == null ? feature?.Settings() : feature?.Background(visibility);
            current?.Stop();
            current = feature;
            slot.Child = child;
#if NETFRAMEWORK
            slot.Visibility = child == null ? Visibility.Collapsed : Visibility.Visible;
#else
            slot.IsVisible = child != null;
#endif
        }
        void Mount()
        {
            EnsureRegistered();
            Mounted -= Update;
            Mounted += Update;
            Update();
        }
        void Unmount()
        {
            Mounted -= Update;
            current?.Stop();
            current = null;
            slot.Child = null;
        }
#if NETFRAMEWORK
        slot.Loaded += (_, _) => Mount();
        slot.Unloaded += (_, _) => Unmount();
#else
        slot.AttachedToVisualTree += (_, _) => Mount();
        slot.DetachedFromVisualTree += (_, _) => Unmount();
#endif
        return slot;
    }

#if !NETFRAMEWORK
    private static void ValidateDynamic()
    {
        if (ExtensionPacks.IsEnabled(ExtensionPacks.Wallpaper))
            (WallpaperExtension.Open() ?? throw new InvalidOperationException()).ValidateRefresh();
    }

    internal static void RefreshDynamic()
    {
        if (ExtensionPacks.IsEnabled(ExtensionPacks.Wallpaper) && WallpaperExtension.Open() == null)
            throw new InvalidOperationException();
        DynamicMounted?.Invoke();
    }

    internal static Border Dynamic(bool background)
    {
        var slot = new Border { IsHitTestVisible = !background };
        void Update()
        {
            var feature = WallpaperExtension.Open();
            slot.Child = background ? feature?.Background() : feature?.Settings();
            slot.IsVisible = slot.Child != null;
        }
        slot.AttachedToVisualTree += (_, _) =>
        {
            EnsureRegistered();
            DynamicMounted -= Update;
            DynamicMounted += Update;
            Update();
        };
        slot.DetachedFromVisualTree += (_, _) =>
        {
            DynamicMounted -= Update;
            slot.Child = null;
        };
        return slot;
    }
#endif
}
