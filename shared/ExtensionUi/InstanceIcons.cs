using System;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using System.Windows.Controls;
#else
using Avalonia.Controls;
#endif

namespace TipCL.ExtensionUi;

internal interface IInstanceIcons
{
    IDisposable Bind(Border target, string name, string path);
    void AppendMenu(ContextMenu menu, string name, string path, Action<Func<Task>> run, Action changed);
}

/// <summary>The host owns only a live slot in each mounted row. No icon data or image
/// decoder is loaded without the matching, verified resource provider.</summary>
internal static class InstanceIcons
{
    private const string Id = ExtensionPacks.InstanceIcons;
    private static IDisposable? _registration;
    private static long _generation;
    internal static long Generation => Interlocked.Read(ref _generation);
    private static event Action<string?>? Changed;

    // One app-lifetime registration, even if no library is open at startup.
    internal static void EnsureRegistered() =>
        _registration ??= ExtensionPacks.RegisterRefresh(Id, Refresh);

    private static IInstanceIcons? Provider() => PlayerPack.Open<IInstanceIcons>(Id, "InstanceIconsFeature");

    internal static void Refresh()
    {
        if (ExtensionPacks.IsEnabled(Id) && Provider() == null)
            throw new InvalidOperationException(I18nCore.Tr("实例图标扩展不可用。"));
        Interlocked.Increment(ref _generation);
        Changed?.Invoke(null);
    }

    internal static void Bind(Border target, string name, string path)
    {
        IDisposable? current = null;
        void Update(string? affected)
        {
            if (affected != null && affected != name) return;
            current?.Dispose();
            current = Provider()?.Bind(target, name, path);
        }
        void Attach()
        {
            Changed -= Update;
            Changed += Update;
            Update(null);
        }
        void Detach()
        {
            Changed -= Update;
            current?.Dispose();
            current = null;
        }
#if NETFRAMEWORK
        target.Loaded += (_, _) => Attach();
        target.Unloaded += (_, _) => Detach();
#else
        target.AttachedToVisualTree += (_, _) => Attach();
        target.DetachedFromVisualTree += (_, _) => Detach();
#endif
    }

    internal static void AppendMenu(ContextMenu menu, string name, string path, Action<Func<Task>> run) =>
        Provider()?.AppendMenu(menu, name, path, run, () => Changed?.Invoke(name));
}
