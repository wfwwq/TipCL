using System;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;

namespace TipCL.Services;

public static partial class DynamicWallpaper
{
    internal static event Action? Changed;
    private static Task RefreshAsync()
    {
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    internal static string Selected => Py.S(Config.CONFIG.Get(KeyPack, ""));
    internal static string Slot => Py.S(Config.CONFIG.Get(KeySlot, DynamicWallpaperPack.AutoSlot));

    internal static void Select(string id, string slot = DynamicWallpaperPack.AutoSlot)
    {
        Config.CONFIG.Set(KeyPack, id);
        Config.CONFIG.Set(KeySlot, slot);
        Config.CONFIG.Save();
        Changed?.Invoke();
    }
}
