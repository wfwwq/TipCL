using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using TipCL.App.Pages.Layout;
using TipCL.App.Ui;
using TipCL.Core.Launcher;
using TipCL.App.Common;
using TipCL.App.Common.Plugins;
using TipCL.Core;
using TipCL.Core.Plugins;

namespace TipCL.App.Pages.Plugins;

internal interface IDeveloperPanel
{
    Control View { get; }
    Task ReloadAsync();
}

public sealed partial class PluginsPage
{
    private IDeveloperPanel? _developerPanel;

    private void BuildDev()
    {
        _developerPanel = AdvancedExtensions.Create<IDeveloperPanel>(ExtensionPacks.DevTools, "TipCL.App.Pages.Plugins.DeveloperPanel", this);
        _devView = _developerPanel?.View ?? new Border();
    }

    private Task LoadDevAsync() => _developerPanel?.ReloadAsync() ?? Task.CompletedTask;

    internal IReadOnlyList<PluginInfo> InstalledForDev => _installed;
    internal Task EnsureInstalledForDevAsync() => _installed.Count == 0 ? LoadInstalledAsync() : Task.CompletedTask;
    internal Task InstallForDevAsync(string path, bool dev) => InstallLocalAsync(path, dev);
    internal void OpenForDev(string path) => OpenFolder(path);
    internal PluginDirs DirsForDev => _dirs;
    internal PluginStateStore StoreForDev => _store;

    internal static async Task<string> ReadLogAsync(string id, int lines = 400)
    {
        var dirs = new PluginDirs();
        string file = dirs.LogFile(id);
        try
        {
            if (!File.Exists(file)) return I18nCore.Tr("(日志是空的)");
            var all = await Task.Run(() => File.ReadLines(file).ToList());
            return string.Join("\n", all.Skip(Math.Max(0, all.Count - lines)));
        }
        catch (Exception ex)
        {
            return I18nCore.Tr("读不到日志:") + ex.Message;
        }
    }

    private async Task ShowLogAsync(string id, string title)
    {
        var box = U.LogBox();
        box.Height = 380;
        box.MinWidth = 640;
        box.Text = await ReadLogAsync(id);
        var dlg = new Window
        {
            Title = string.Format(I18nCore.Tr("{0} · 日志"), title),
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = true,
            Width = 860,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Content = new Border { Padding = new Thickness(16), Child = box },
        };
        dlg.Show();
    }
}
