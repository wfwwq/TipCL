using System;

namespace TipCL.Core.Launcher;

public static class ModpackLink
{
    // Explicit link installation must never turn the supplied URL into a catalogue search.
    public static PyDict Install(DownloadManager dm, string url, Instance instance, Action<string, long, long> progress, Func<bool> cancel)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new ModpackError("整合包下载链接必须是 HTTP 或 HTTPS 地址");
        string[] path = uri.AbsolutePath.Trim('/').Split('/');
        bool Site(string host) => uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www." + host, StringComparison.OrdinalIgnoreCase);
        if (Site("modrinth.com") && path.Length >= 2 && path[0] == "modpack")
        {
            string slug = path[1];
            object version = null;
            if (path.Length >= 4 && path[2] == "version")
            {
                var release = dm.FetchJson(Mods.MODRINTH_API + "/project/" + slug + "/version/" + path[3], Mods.API_TIMEOUT);
                version = (release as PyDict)?.Get("id");
                if (!Py.Truthy(version)) throw new ModpackError("找不到整合包版本 " + Uri.UnescapeDataString(path[3]));
            }
            return Modpack.InstallMrpackBySlug(dm, slug, instance, progress, cancel, version_id: version);
        }
        if (Site("curseforge.com") && path.Length >= 3 && path[0] == "minecraft" && path[1] == "modpacks")
        {
            string slug = path[2];
            object project = Mods.CfBySlug(dm, slug, 4471L);
            object id = (project as PyDict)?.Get("id");
            if (!Py.Truthy(id)) throw new ModpackError("找不到 CurseForge 整合包 " + Uri.UnescapeDataString(slug));
            object selected = path.Length >= 5 && (path[3] == "files" || path[3] == "download")
                && long.TryParse(path[4], out long file) ? file : null;
            return Modpack.InstallCfModpack(dm, id, instance, on_progress: progress, cancel: cancel, cf_slug: slug, file_id: selected);
        }
        return Modpack.InstallAuto(dm, url, instance, progress, cancel);
    }
}
