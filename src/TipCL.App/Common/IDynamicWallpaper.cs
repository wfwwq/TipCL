using Avalonia.Controls;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

namespace TipCL.App.Common;

internal interface IDynamicWallpaper
{
    Control Background();
    Control Settings();
    void ValidateRefresh();
}

internal static class WallpaperExtension
{
    internal static IDynamicWallpaper? Open() =>
        PlayerPack.Open<IDynamicWallpaper>(ExtensionPacks.Wallpaper, "WallpaperFeature");
}
