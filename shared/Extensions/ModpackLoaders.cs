using System;
using System.Linq;

namespace TipCL.Core.Launcher;

public static partial class Modpack
{
    // Full-client archives choose a new instance inside TryImport. Never let a stale
    // archive member silently fall through to an online install into the default game.
    public static Instance CaptureTarget(object requested, object member)
    {
        if (member is not (null or string)) throw new ModpackError(FullClientArchive.Changed);
        return member is string { Length: > 0 } ? new Instance("") : GameInstall.InstallTarget(requested);
    }

    // A locked pack is a request for an exact combination, not permission to install
    // another pack release, a different loader or an unmodded Minecraft version.
    private sealed class LoaderPinError : InstallError
    {
        internal LoaderPinError(string message) : base(message) { }
    }

    private static LoaderMeta.Selection PackChoice(DownloadManager dm, object name, object pin, object minecraft)
    {
        string family = (name as string)?.ToLowerInvariant() switch
        {
            "fabric-loader" or "fabric" => "fabric",
            "quilt-loader" or "quilt" => "quilt",
            "forge" => "forge",
            "neoforge" => "neoforge",
            _ => throw new LoaderPinError("整合包未声明受支持的加载器。")
        };
        if (minecraft is not string mc || !LoaderMeta.IsVersionToken(mc) || pin is not string version || !LoaderMeta.IsVersionToken(version))
            throw new LoaderPinError("整合包必须声明确切的 Minecraft 和加载器版本。");
        try { return LoaderMeta.Choose(dm, mc, family, version); }
        catch (InstallError ex)
        {
            throw new LoaderPinError($"{family} {version} (Minecraft {mc}): {ex.Message}");
        }
    }

    private static (string Name, LoaderMeta.Selection? Choice) MrpackChoice(DownloadManager dm, PyDict dependencies)
    {
        var keys = dependencies.Keys.Where(k => k != "minecraft").ToList();
        if (keys.Count == 0) return (null, null);
        if (keys.Count != 1) throw new LoaderPinError("整合包声明了多个加载器，请重新选择。");
        string loader = keys[0];
        return (loader, PackChoice(dm, loader, dependencies[loader], dependencies.Get("minecraft")));
    }

    private static (string Id, LoaderMeta.Selection Choice) CurseChoice(DownloadManager dm, PyDict manifest)
    {
        var loaders = CfManifestLoaders(manifest);
        var primary = loaders.OfType<PyDict>().Where(row => row.Get("primary") is true).ToList();
        var selected = primary.Count == 1 ? primary[0] : loaders.Count == 1 ? loaders[0] as PyDict : null;
        string id = selected?.Get("id") as string;
        if (id == null || id.IndexOf('-') <= 0) throw new LoaderPinError("整合包未声明唯一的主加载器及版本。");
        int split = id.IndexOf('-');
        if (id.StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase) ||
            id.StartsWith("quilt-loader-", StringComparison.OrdinalIgnoreCase)) split += "-loader".Length;
        return (id, PackChoice(dm, id.Substring(0, split), id.Substring(split + 1),
            (manifest.Get("minecraft") as PyDict)?.Get("version")));
    }

    private static string InstallPinned(Installer installer, LoaderMeta.Selection selection, bool force, string java)
    {
        try { return installer.InstallLoader(selection, force, installParent: true, java: java); }
        catch (Exception ex) when (ex is InstallError or VersionNotFound)
        {
            throw new LoaderPinError($"整合包指定的 {selection.Family} {selection.Build.Id} 安装失败: {ex.Message}");
        }
    }

    public static string InstallLoader(Installer installer, object loader0, object version0, string mc_version, bool force = false)
    {
        var selection = PackChoice(installer.dm, loader0, version0, mc_version);
        return installer.InstallLoader(selection, force);
    }
}
