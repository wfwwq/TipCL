using TipCL.Core.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;

namespace TipCL.Pages.Plugins;

internal interface IDeveloperPanel
{
    UIElement View { get; }
    Task ReloadAsync();
}

public sealed partial class PluginsPage
{
    private IDeveloperPanel? _developerPanel;
    private UIElement _devView = null!;

    private void BuildDev()
    {
        _developerPanel = AdvancedExtensions.Create<IDeveloperPanel>(ExtensionPacks.DevTools, "TipCL.Pages.Plugins.DeveloperPanel", this);
        _devView = _developerPanel?.View ?? new Border();
    }

    private Task LoadDevAsync() => _developerPanel?.ReloadAsync() ?? Task.CompletedTask;

    internal IReadOnlyList<PluginInfo> InstalledForDev => _installed;
    internal Task EnsureInstalledForDevAsync() => _installed.Count == 0 ? LoadInstalledAsync() : Task.CompletedTask;
    internal Task InstallForDevAsync(string path, bool dev, FrameworkElement source) => InstallLocalAsync(path, dev, source);
}
