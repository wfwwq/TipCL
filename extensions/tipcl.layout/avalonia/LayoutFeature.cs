using System.Collections.Generic;
using Avalonia;
using TipCL.App.Pages.Layout;
using TipCL.App.Pages.Settings;
using TipCL.Core.Launcher.Layout;

namespace TipCL.Extensions;

internal sealed partial class LayoutFeature : ILayoutFeature
{
    public void RegisterWidgets()
    {
        WidgetRegistry.EnsureRegistered();
        WireDialogs();
    }
    public ILayoutSurface Create(string pageId, IReadOnlyList<BlockSpec> specs, Thickness? contentMargin, PageLayoutV2? defaultPage)
        => new LayoutEditor(pageId, specs, contentMargin, defaultPage);
    public ILayoutSettings Settings(SettingsPage owner) => new LayoutSettings(owner);
    public int? KnownBlockCount(string id) => LayoutEditor.KnownBlockCount(id);
    public string Hint => LayoutEditor.FullHint();
}
