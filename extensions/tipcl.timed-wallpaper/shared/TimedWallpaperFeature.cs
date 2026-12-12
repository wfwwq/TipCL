using System;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using TipCL.Services;
using Element = System.Windows.FrameworkElement;
using Picture = System.Windows.Media.Imaging.BitmapImage;
#else
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using TipCL.App.Common;
using Element = Avalonia.Controls.Control;
using Picture = Avalonia.Media.Imaging.Bitmap;
#endif

namespace TipCL.Extensions;

/// <summary>One dispatcher timer per mounted launch page. No services are started by loading the assembly.</summary>
internal sealed partial class TimedWallpaperFeature : ITimedWallpaper
{
    private readonly TimedFiles _files;
    private readonly Func<DateTime> _now;
    private readonly Func<bool> _granted;
    private static event Action? Changed;
    private readonly DispatcherTimer _timer = new();
    private bool _mounted;
    private bool? _showingDay;
    private TimedSchedule _schedule = TimedSchedule.Default;
    private Picture? _image;
    private readonly Grid _surface = new() { IsHitTestVisible = false, ClipToBounds = true };
    private Action<bool>? _visibility;
    private Window? _window;

    public TimedWallpaperFeature() : this(new TimedFiles(new PluginDirs().Home), () => DateTime.Now,
        () => ExtensionPacks.Store.EnabledForNextStart(ExtensionPacks.TimedWallpaper)) { }

    internal TimedWallpaperFeature(TimedFiles files, Func<DateTime> now, Func<bool> granted)
    {
        _files = files;
        _now = now;
        _granted = granted;
        _timer.Tick += Tick;
    }

    public void ValidateRefresh()
    {
        // A rejected refresh does not remove the last working layer or rearm its timer.
        _files.Read();
        foreach (bool day in new[] { true, false })
            if (_files.ReadPicture(day) is { } bytes) TimedScene.Release(TimedScene.Decode(bytes));
    }

    public Element Background(Action<bool> visibility)
    {
        _visibility = visibility;
#if NETFRAMEWORK
        _surface.Loaded += (_, _) => Mount(Window.GetWindow(_surface));
        _surface.Unloaded += (_, _) => Stop();
#else
        _surface.AttachedToVisualTree += (_, _) => Mount(TopLevel.GetTopLevel(_surface) as Window);
        _surface.DetachedFromVisualTree += (_, _) => Stop();
#endif
        return _surface;
    }

    private void Mount(Window? window)
    {
        if (_mounted) return;
        _mounted = true;
        _window = window;
        if (_window != null) _window.Activated += Tick;
        Changed += Reload;
        Reload();
    }

    private void Clear()
    {
        _timer.Stop();
        _surface.Children.Clear();
        TimedScene.Release(_image);
        _image = null;
        _showingDay = null;
        _visibility?.Invoke(false);
    }

    public void Stop()
    {
        ++_editGeneration;
        if (!_mounted) return;
        _mounted = false;
        Changed -= Reload;
        if (_window != null) _window.Activated -= Tick;
        _window = null;
        Clear();
    }

    private void Reload()
    {
        if (!_mounted) return;
        try { _schedule = _files.Read(); }
        catch (Exception) { _schedule = TimedSchedule.Default; }
        _showingDay = null;
        Tick(null, EventArgs.Empty);
    }

    internal bool Running => _timer.IsEnabled;
    internal bool? ShowingDay => _showingDay;

    internal void Tick(object? sender, EventArgs args)
    {
        if (!_mounted) return;
        if (!_schedule.Enabled) { Clear(); return; }
        if (!_granted()) { Stop(); return; }
        DateTime now = _now();
        // Realign on every wake, including DST, manual time changes and sleep across midnight.
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Min(30000, 60000 - now.Second * 1000 - now.Millisecond));
        _timer.Start();
        bool day = _schedule.IsDay(now);
        if (_showingDay == day) return;
        Picture? picture = null;
        try
        {
            if (_files.ReadPicture(day) is { } bytes) picture = TimedScene.Decode(bytes);
        }
        catch (Exception) { /* Damaged or missing user image: show the built-in scene for this slot. */ }
        _surface.Children.Clear();
        TimedScene.Release(_image);
        _image = picture;
        _surface.Children.Add(TimedScene.Landscape(day));
        if (picture != null)
            _surface.Children.Add(new Image { Source = picture, Stretch = Stretch.UniformToFill, IsHitTestVisible = false });
        _showingDay = day;
        _visibility?.Invoke(true);
    }
}
