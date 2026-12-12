#nullable enable
using System;

namespace TipCL.Core.Plugins;

/// <summary>Only the verified official module for an enabled pack can supply a host control/service.
/// Do not fall back to assembly probing or the user's plugin path if a component is missing.</summary>
internal static class AdvancedExtensions
{
    internal static string DevToolsRequired => Launcher.I18nCore.CurrentLanguage() == "en"
        ? "Enable Developer tools and restart before linking a development directory."
        : "请先启用开发工具扩展并重启，再链接开发目录。";

    internal static void RequireDevTools()
    {
        if (!ExtensionPacks.IsEnabled(ExtensionPacks.DevTools))
            throw new ValueError(DevToolsRequired);
    }

    internal static T? Create<T>(string id, string entryPoint, params object[] args) where T : class
    {
        try
        {
            var type = ExtensionPacks.ResolveType(id, entryPoint);
            if (type == null || !typeof(T).IsAssignableFrom(type)) return null;
            return Activator.CreateInstance(type, args) as T;
        }
        catch (Exception error)
        {
            // A failed optional control must not prevent Settings or the AI page from opening.
            ExtensionPacks.Store.RecordFailure(id, error.GetBaseException().GetType().Name);
            return null;
        }
    }
}
