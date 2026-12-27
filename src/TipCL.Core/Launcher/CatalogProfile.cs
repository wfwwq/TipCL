using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher;

public static class CatalogProfile
{
    // The install destination may be a renamed profile. Read its actual Minecraft/loader
    // manifest chain, not the first sibling whose directory happens to say "forge".
    public static (string GameVersion, string Loader) ModTarget(Instance instance, object version)
    {
        string id = Py.S(version);
        if (id.Length == 0) return (null, null);
        var remaining = new HashSet<string>(instance.InstalledIds().Select(Py.S));
        if (!remaining.Remove(id) || !(instance.VersionJson(id) is PyDict profile)) return (null, null);
        string game = "", loader = "";
        while (true)
        {
            if (game.Length == 0) game = FullClientArchive.MinecraftOf(profile);
            if (loader.Length == 0) loader = FullClientArchive.LoaderOf(profile).ToLowerInvariant();
            string parent = Py.S(profile.Get("inheritsFrom"));
            if ((game.Length > 0 && loader.Length > 0) || !remaining.Remove(parent)
                || !(instance.VersionJson(parent) is PyDict next)) return (game, loader);
            profile = next;
        }
    }
}
