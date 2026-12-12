using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using TipCL.Pages.Layout;
using TipCL.Pages;
using TipCL.Core.Launcher.Layout;

namespace TipCL.Extensions;

internal sealed partial class LayoutFeature : ILayoutFeature
{
    public void RegisterWidgets() => WidgetRegistry.EnsureRegistered();
    public ILayoutSurface Create(string pageId, IReadOnlyList<BlockSpec> specs, Thickness? contentMargin, PageLayoutV2? defaultPage, BlockNativeLayout? native)
        => new LayoutEditor(pageId, specs, contentMargin, defaultPage, native);
    public ILaunchZoneEditor LaunchEditor(LaunchPage page, Grid root, Grid host, StackPanel foot)
        => new LaunchZoneEditor(page, root, host, foot);
    public ILayoutSettings Settings(SettingsPage owner) => new LayoutSettings(owner);
    public int? KnownBlockCount(string id) => LayoutEditor.SpecCountOf(id);
    public string Hint => "";
}
