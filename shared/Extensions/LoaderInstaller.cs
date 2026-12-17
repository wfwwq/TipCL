using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher;

public partial class Installer
{
    private LoaderMeta.Selection? _loaderSelection;

    public string InstallFabric(string mc_version, string loader_version = null, bool force = false) =>
        InstallLoader(LoaderMeta.Choose(dm, mc_version, "fabric", loader_version), force);

    public string InstallQuilt(string mc_version, string loader_version = null, bool force = false) =>
        InstallLoader(LoaderMeta.Choose(dm, mc_version, "quilt", loader_version), force);

    public string InstallForge(string mc_version, string forge_version = null, bool force = false) =>
        InstallLoader(LoaderMeta.Choose(dm, mc_version, "forge", forge_version), force);

    public string InstallNeoforge(string mc_version, string version = null, bool force = false) =>
        InstallLoader(LoaderMeta.Choose(dm, mc_version, "neoforge", version), force);

    internal string InstallLoader(LoaderMeta.Selection choice, bool force = false, bool installParent = false, string java = null)
    {
        using var lease = CompositionHost.Current.Acquire(LoaderChoicePlan.Capability);
        choice.Check(dm);
        _loaderSelection = choice;
        try
        {
            if (installParent && (force || !instance.IsVersionComplete(choice.Mc)))
            {
                InstallVersion(choice.Mc, force, java);
                choice.Check(dm);
            }
            return choice.Family switch
            {
                "fabric" or "quilt" => InstallKnot(choice, force),
                "forge" or "neoforge" => InstallMavenLoader(choice, force),
                "optifine" => Optifine.Install(this, choice, force),
                "liteloader" => Liteloader.Install(this, choice, force),
                _ => throw new InstallError("未知加载器。")
            };
        }
        finally { _loaderSelection = null; }
    }

    private void PublishVersion(string path, PyDict profile)
    {
        if (!_loaderSelection.HasValue)
        {
            Utils.WriteJson(path, profile);
            return;
        }
        string target = Utils.AbsPath(path);
        string staged = Utils.MkStemp(".loader-", ".tmp", Path.GetDirectoryName(target));
        try
        {
            File.WriteAllText(staged, PyJson.Dumps(profile, 2, ensureAscii: false));
            _loaderSelection.Value.Commit(dm, staged, target);
        }
        finally { File.Delete(staged); }
    }

    internal static string KnotProfileId(string family, string loader, string mc) => family + "-loader-" + loader + "-" + mc;

    // The legacy listings don't provide authenticated digests. Require the expected JAR
    // structure before replacing a working copy; this is not a publisher signature.
    internal static string RequireLoaderClass(string jar, params string[] entries)
    {
        try
        {
            using var zip = Utils.OpenZip(jar);
            foreach (string name in entries)
                if (zip.GetEntry(name) is { Length: > 0 }) return name;
        }
        catch (InvalidDataException ex) { throw new InstallError("加载器文件损坏：" + ex.Message); }
        throw new InstallError("加载器文件缺少入口类。");
    }

    internal string DownloadLoaderJar(LoaderMeta.Selection choice, string url, string destination, bool force,
        params string[] entries)
    {
        choice.Check(dm);
        string target = Utils.AbsPath(destination);
        if (!force && File.Exists(target)) return RequireLoaderClass(target, entries);
        string dir = Path.GetDirectoryName(target);
        Directory.CreateDirectory(dir);
        string staged = Utils.MkStemp(".loader-", ".jar", dir);
        try
        {
            dm.Download(url, staged, force: true);
            string entry = RequireLoaderClass(staged, entries);
            choice.Commit(dm, staged, target);
            return entry;
        }
        finally
        {
            File.Delete(staged);
            File.Delete(staged + ".part");
        }
    }

    private string InstallKnot(LoaderMeta.Selection choice, bool force)
    {
        bool fabric = choice.Family == "fabric";
        string meta = fabric ? "https://meta.fabricmc.net/v2" : "https://meta.quiltmc.org/v3";
        string loader = choice.Build.Id;
        string url = meta + "/versions/loader/" + Uri.EscapeDataString(choice.Mc) + "/" +
            Uri.EscapeDataString(loader) + "/profile/json";
        _note("下载 " + choice.Family + " Loader " + loader + " 版本 JSON", 0L, 1L);
        var profile = dm.FetchJson(url) as PyDict;
        string id = KnotProfileId(choice.Family, loader, choice.Mc);
        string coordinate = fabric ? "net.fabricmc:fabric-loader:" : "org.quiltmc:quilt-loader:";
        if (profile?.Get("id") as string != id || profile.Get("inheritsFrom") as string != choice.Mc
            || profile.Get("libraries") is not List<object> libs ||
            !libs.OfType<PyDict>().Select(r => r.Get("name") as string)
                .Where(n => n?.StartsWith(coordinate, StringComparison.Ordinal) == true)
                .SequenceEqual(new[] { coordinate + loader }))
            throw new InstallError("加载器配置与指定构件不一致。");
        choice.Check(dm);
        _install_json(id, profile, force);
        return id;
    }

    private string InstallMavenLoader(LoaderMeta.Selection choice, bool force)
    {
        string full = choice.Build.Id;
        string mc = choice.Mc;
        bool neo = choice.Family == "neoforge";
        string file = choice.Family + "-" + full + "-installer.jar";
        string root = neo ? "https://maven.neoforged.net/releases/net/neoforged/neoforge" : FORGE_MAVEN_MIRRORS[0];
        string url = root + "/" + full + "/" + file;
        string dest = PPath.Join(Utils.ROOT, "cache", file);
        // Mirrors may provide bytes but cannot choose the expected publisher digest.
        string digest;
        bool sha1 = false;
        try { digest = dm.FetchText(url + ".sha256", 30L, expand: false).Trim(); }
        catch (HTTPError ex) when (ex.StatusCode == 404)
        {
            // Older Maven publications have SHA-1 sidecars only.
            choice.Check(dm);
            digest = dm.FetchText(url + ".sha1", 30L, expand: false).Trim();
            sha1 = true;
        }
        if (digest.Length != (sha1 ? 40 : 64) || !digest.All(Uri.IsHexDigit))
            throw new InstallError("加载器校验摘要格式不正确。");
        choice.Check(dm);
        _note("下载 " + choice.Family + " 安装器 " + full, 0L, 1L);
        dm.Download(url, dest, sha1: sha1 ? digest : null, sha256: sha1 ? null : digest,
            force: force, urls: neo ? null : _forge_installer_urls(full, mc));
        choice.Check(dm);
        if (!IsForgeInstallerJar(dest)) throw new InstallError("加载器安装包无效。");
        if (!neo) return _run_forge_installer(dest, mc, full, force);
        var profile = _read_forge_install_profile(dest);
        if (profile != null && (Py.Truthy(profile.Get("processors")) || Py.Truthy(profile.Get("json"))))
            return _install_forge_modern(dest, profile, mc, force);
        string java = Java.JavaForInstaller("neoforge", dm, on_progress, InstallerJavaMajor(mc));
        return _install_forge_cli(dest, mc, full, java, "NeoForge");
    }

    private void CheckForgeOutput(string id, string parent, PyDict version)
    {
        var chosen = _loaderSelection.Value;
        string full = chosen.Build.Id;
        string mc = chosen.Mc;
        string shortId = full.StartsWith(mc + "-", StringComparison.Ordinal) ? full.Substring(mc.Length + 1) : full;
        bool neo = chosen.Family == "neoforge";
        bool matches = neo ? id == "neoforge-" + full || id == mc + "-neoforge-" + shortId :
            id == mc + "-forge-" + shortId || id == mc + "-forge-" + full ||
            id == mc + "-forge" + full || id == mc + "-Forge" + shortId;
        if (!matches || parent != mc || (version.Get("inheritsFrom") is object declared && declared as string != mc))
            throw new InstallError("安装器产物与已选加载器或 Minecraft 版本不一致。");
        chosen.Check(dm);
    }

    private (string Id, PyDict Version) CheckCliOutput(string versions, string mc)
    {
        if (!Directory.Exists(versions)) throw new InstallError("安装器没有生成版本目录。");
        string[] candidates = Directory.GetDirectories(versions).Select(Path.GetFileName).Where(id => id != mc).ToArray();
        if (candidates.Length != 1) throw new InstallError("安装器未生成唯一的加载器版本。");
        string id = candidates[0];
        string path = Path.Combine(versions, id, id + ".json");
        if (!LoaderMeta.IsVersionToken(id) || !File.Exists(path) || PyJson.Loads(File.ReadAllText(path)) is not PyDict profile ||
            profile.Get("id") as string != id)
            throw new InstallError("安装器没有生成匹配的版本描述。");
        CheckForgeOutput(id, mc, profile);
        return (id, profile);
    }
}
