using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core.Plugins;
#if NETFRAMEWORK
using TipCL.Pages;
using TipCL.Pages.Plugins;
using TipCL.Services;
#else
using TipCL.App.Common;
using TipCL.App.Pages;
using TipCL.App.Pages.Launch;
using TipCL.App.Pages.Library;
using TipCL.App.Pages.Version;
using TipCL.App.Pages.Download;
using TipCL.App.Pages.Settings;
using TipCL.App.Pages.Plugins;
using TipCL.App.Pages.Ai;
using TipCL.Core.Launcher;
#endif

namespace TipCL.Presentation;

// The native factory adapter is internal to the desktop assembly. The external
// manifest reader can supply PagePresentation data, never a constructor.
internal sealed class NativePageFactory : IPageProvider
{
    internal readonly string Id, Label, Glyph;
    private readonly Func<PageBase> _create;

    internal NativePageFactory(string id, string label, string glyph, Func<PageBase> create)
    {
        Id = id; Label = label; Glyph = glyph; _create = create;
    }

    internal PageBase Create()
    {
        var page = _create();
#if NETFRAMEWORK
        page.Id = Id;
#else
        if (page.PageId != Id) throw new InvalidOperationException("Mismatched native route.");
#endif
        return page;
    }
}

/// <summary>One registration lifetime per registry, not per window. Makes no
/// controls until a user visits a route; safe for command-line inventory.</summary>
internal sealed class DesktopPageBundle : IDisposable
{
    private readonly Stack<IDisposable> _registrations = new();

    internal static readonly NativePageFactory[] Defaults =
    {
        new("launch", "启动", "\ue7c1", () => new LaunchPage()),
        new("library", "实例库", "\ue80a", () => new LibraryPage()),
        new("instance", "版本管理", "\ue80a", () => new VersionManagePage()),
        new("account", "账号", "\ue77b", () => new AccountPage()),
        new("ai", "AI 助手", "\ue99a", () => new AiPage()),
        new("multiplayer", "联机", "\ue701", () => new MultiplayerPage()),
        new("settings", "设置", "\ue713", () => new SettingsPage()),
        new("tasks", "下载任务", "\ue9d5", () => new TasksPage()),
        new("download", "下载", "\ue896", () => new DownloadPage()),
        new("plugins", "扩展", "\uea86", () => new PluginsPage())
    };

    internal static NativePageFactory? Find(string id) => Defaults.FirstOrDefault(entry => entry.Id == id);

    internal static string Tr(string text) =>
#if NETFRAMEWORK
        I18n.L(text);
#else
        I18nCore.Tr(text);
#endif

    public DesktopPageBundle(CompositionHost host)
    {
        try
        {
            foreach (var entry in Defaults)
                _registrations.Push(host.RegisterDefault<IPageProvider>("page." + entry.Id, "tipcl." + entry.Id, entry));
            _registrations.Push(host.RegisterDefault<IPageProvider>("slot.launch.news", "tipcl.launch.news", NativeSlot.News));
            _registrations.Push(host.RegisterDefault<IPageProvider>("slot.download.sources", "tipcl.download.sources", NativeSlot.Sources));

            // Explicit, offline examples. Registration does not select a provider.
            _registrations.Push(host.Register<IPageProvider>("page.launch", "tipcl.launch.quick",
                new PagePresentation(Tr("快速开始"), new[]
                {
                    new PageCard(Tr("实例库"), Tr("选择已安装的版本或导入整合包"), "library"),
                    new PageCard(Tr("下载"), Tr("安装游戏、模组和资源包"), "download"),
                    new PageCard(Tr("下载任务"), Tr("查看进度和日志"), "tasks")
                })));
            _registrations.Push(host.Register<IPageProvider>("slot.download.sources", "tipcl.download.guide",
                NativeSlot.Guide));
            _registrations.Push(host.Register<IPageProvider>("slot.launch.news", "tipcl.launch.digest",
                new PagePresentation(Tr("游戏速览"), new[]
                {
                    new PageCard(Tr("实例库"), Tr("从现有实例中选择"), "library"),
                    new PageCard(Tr("下载任务"), Tr("查看进度和日志"), "tasks")
                })));
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        while (_registrations.Count > 0) _registrations.Pop().Dispose();
    }
}
