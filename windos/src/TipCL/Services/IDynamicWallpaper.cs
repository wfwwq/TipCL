using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Pages;

namespace TipCL.Services;

internal interface IDynamicWallpaper
{
    bool Active { get; }
    Task<bool> ReloadAsync();
    void Stop();
    FrameworkElement Settings(TextBlock info);
    FrameworkElement Button(LaunchPage page);
    FrameworkElement Section(LaunchPage page);
    void Refresh(LaunchPage page);
}
