#nullable enable
using System;
using System.Collections.Generic;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows;
using System.Windows.Controls;
using Element = System.Windows.FrameworkElement;
#else
using Avalonia.Controls;
using Element = Avalonia.Controls.Control;
#endif

namespace TipCL.ExtensionUi;

// Both launchers cache Settings and AI. Remount only the affected contribution:
// do not recreate a page, lose unrelated edits or stop a service to refresh a badge.
internal sealed class ServiceSlot : Border
{
    private static readonly List<WeakReference<ServiceSlot>> Views = new List<WeakReference<ServiceSlot>>();
    private static IDisposable? _mcp;
    private static IDisposable? _phone;
    private readonly string _id;
    private readonly Func<Element?> _build;

    internal static void EnsureRegistered()
    {
        _mcp ??= ExtensionPacks.RegisterRefresh(ExtensionPacks.Mcp, () => Rebind(ExtensionPacks.Mcp));
        _phone ??= ExtensionPacks.RegisterRefresh(ExtensionPacks.PhoneSync, () => Rebind(ExtensionPacks.PhoneSync));
    }

    internal ServiceSlot(string id, Func<Element?> build)
    {
        _id = id;
        _build = build;
        // Weak handles also cover an off-screen cached settings page without retaining
        // old windows or their control trees after closing.
        Views.RemoveAll(weak => !weak.TryGetTarget(out _));
        Views.Add(new WeakReference<ServiceSlot>(this));
        Update();
    }

    private static void Rebind(string id)
    {
        foreach (var weak in Views.ToArray())
            if (weak.TryGetTarget(out var slot) && slot._id == id) slot.Update();
    }

    internal void Update()
    {
        var content = ExtensionPacks.IsEnabled(_id) ? _build() : null;
        Child = content;
#if NETFRAMEWORK
        Visibility = content == null ? Visibility.Collapsed : Visibility.Visible;
#else
        IsVisible = content != null;
#endif
    }
}
