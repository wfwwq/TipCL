using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;
using Microsoft.Win32;

namespace TipCL.Core.Launcher;

public sealed class LauncherCandidate
{
    public string Launcher = "Minecraft";
    public string Root = "";
    public string Version = "";
    public string GameDirectory = "";
    public string Explanation = "";
    public string Warning = "";
    public string MinecraftVersion = "";
    public string Loader = "";
    public bool NeedsConfirmation;
    public List<string> Mods = new List<string>();
    public List<string> Worlds = new List<string>();
    public override string ToString() => Launcher + " · " + Version + " — " + Root;
}

public sealed class LauncherScanResult
{
    public List<LauncherCandidate> Candidates = new List<LauncherCandidate>();
    public List<string> Warnings = new List<string>();
    public int Visited;
    public bool Limited;
}

/// <summary>只读、有界扫描。启动器标记用于辨认，versions/id/id.json 才是有效版本证据。</summary>
public static class LauncherDiscovery
{
    public static readonly StringComparer PathComparer = Utils.IS_WINDOWS ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "$RECYCLE.BIN", "System Volume Information", "Windows",
        "libraries", "assets", "mods", "saves", "logs", "cache", "caches", "runtime", ".gradle",
        "resourcepacks", "shaderpacks", "screenshots"
    };
    private static readonly string[] LauncherFolders =
    {
        ".minecraft", "Minecraft", "minecraft", "MC", "PCL", "PCL2", "Plain Craft Launcher",
        "HMCL", "Hello Minecraft Launcher", I18nCore.Tr("我的世界")
    };

    public static string FullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new IOException(I18nCore.Tr("目录不能为空"));
        // Paths from directory entries must remain literal (they can contain '%' or quotes).
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            throw new IOException(I18nCore.Tr("只支持本地游戏目录"));
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full);
        return full.Length > root.Length ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
    }

    public static bool SamePath(string a, string b)
    {
        try { return PathComparer.Equals(FullPath(a), FullPath(b)); }
        catch (Exception) { return false; }
    }

    public static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    internal static void NoLinks(string path)
    {
        for (string p = FullPath(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            // /var and /tmp themselves are OS-managed aliases on macOS.
            if (OperatingSystem.IsMacOS() && (p == "/var" || p == "/tmp")) continue;
            SaveSafety.RejectLink(p);
        }
    }

    private sealed class SourceContext
    {
        public string Launcher;
        public string Workspace;
        public string ConfigDirectory;
        public PyDict Profile;
    }

    public static List<string> DefaultPaths()
    {
        var paths = new List<string>();
        void Add(string p) { if (!string.IsNullOrWhiteSpace(p)) paths.Add(p); }
        void Common(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            // The quick scan only enters named game folders, never the entire Desktop/Documents.
            foreach (string folder in LauncherFolders) Add(Path.Combine(p, folder));
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (string workspace in new[] { AppDomain.CurrentDomain.BaseDirectory, Environment.CurrentDirectory })
        {
            Common(workspace);
            if (Directory.Exists(Path.Combine(workspace, "versions")) || File.Exists(Path.Combine(workspace, "hmcl.json"))
                || File.Exists(Path.Combine(workspace, ".hmcl.json")) || File.Exists(Path.Combine(workspace, "PCL", "Setup.ini")))
                Add(workspace);
        }
        Common(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Common(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        if (home.Length > 0)
        {
            Common(Path.Combine(home, "Downloads"));
            Common(Path.Combine(home, "Games"));
            Add(Path.Combine(home, ".minecraft"));
            Add(Path.Combine(home, ".hmcl"));
            Add(Path.Combine(home, ".config", "hmcl"));
            Add(Path.Combine(home, ".local", "share", "hmcl"));
            Add(Path.Combine(home, "Library", "Application Support", "minecraft"));
            Add(Path.Combine(home, "Library", "Application Support", "hmcl"));
        }
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (appData.Length > 0)
        {
            Add(Path.Combine(appData, ".minecraft"));
            Add(Path.Combine(appData, "hmcl"));
            Add(Path.Combine(appData, ".hmcl"));
        }
        Add(Config.CONFIG.instances_dir);
        Add(Environment.GetEnvironmentVariable("HMCL_HOME"));
        Add(Environment.GetEnvironmentVariable("HMCL_LOCAL_HOME"));
        string xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg)) Add(Path.Combine(xdg, "hmcl"));
        Add(Environment.GetEnvironmentVariable("HMCL_USER_HOME"));
        foreach (string name in ExternalInstances.Names())
        {
            var r = ExternalInstances.Find(name);
            if (r != null) Add(Py.S(r.Get("root")));
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                    string root = drive.RootDirectory.FullName;
                    foreach (string folder in LauncherFolders) Add(Path.Combine(root, folder));
                    foreach (string folder in new[] { "Games", "Game", I18nCore.Tr("游戏"), I18nCore.Tr("启动器") }) Common(Path.Combine(root, folder));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            foreach (string key in new[] { @"Software\PCL", @"Software\PCL2" })
            {
                try
                {
                    using (RegistryKey reg = Registry.CurrentUser.OpenSubKey(key))
                        foreach (string p in ParsePclFolders(reg?.GetValue("LaunchFolders") as string, AppDomain.CurrentDomain.BaseDirectory))
                            Add(p);
                }
                catch (System.Security.SecurityException) { }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
        }
        return paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p =>
        {
            try { return FullPath(p); } catch (Exception) { return ""; }
        }).Where(p => p.Length > 0).Distinct(PathComparer).ToList();
    }

    public static LauncherScanResult Scan(IEnumerable<string> locations, bool deep = false,
        CancellationToken cancellation = default, IProgress<string> progress = null)
    {
        var result = new LauncherScanResult();
        var seen = new HashSet<string>(PathComparer);
        var found = new HashSet<string>(PathComparer);
        var queue = new Queue<Tuple<string, int>>();
        var scheduled = new HashSet<string>(PathComparer);
        var contexts = new Dictionary<string, List<SourceContext>>(PathComparer);
        var gameRoots = new List<string>();
        int limit = deep ? 100000 : 12000;
        int depth = deep ? 24 : 3;
        void Enqueue(string path, int level)
        {
            if (string.IsNullOrEmpty(path) || scheduled.Contains(path)) return;
            if (scheduled.Count >= limit) { result.Limited = true; return; }
            scheduled.Add(path);
            queue.Enqueue(Tuple.Create(path, level));
        }
        foreach (string p in locations)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                string path = FullPath(p);
                if (File.Exists(path)) path = Path.GetDirectoryName(path);
                NoLinks(path);
                // 手选版本目录/versions 目录也能找回资源根目录。
                if (Path.GetFileName(path) == "versions") path = Path.GetDirectoryName(path);
                else if (Path.GetFileName(Path.GetDirectoryName(path)) == "versions") path = Path.GetDirectoryName(Path.GetDirectoryName(path));
                Enqueue(path, 0);
            }
            catch (Exception ex) { if (result.Warnings.Count < 100) result.Warnings.Add(p + I18nCore.Tr("：") + ex.Message); }
        }
        while (queue.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var current = queue.Dequeue();
            string dir = current.Item1;
            if (!seen.Add(dir) || !Directory.Exists(dir)) continue;
            if (++result.Visited > limit) { result.Limited = true; break; }
            if (result.Visited % 40 == 1) progress?.Report(I18nCore.Tr("正在识别：") + dir);
            try
            {
                if (current.Item2 == 0) NoLinks(dir);
                if (IsLink(dir)) continue; // 不遍历重解析点，防环和扫描越界。
                foreach (string extra in ConfiguredRoots(dir, result.Warnings, contexts))
                    if (Directory.Exists(extra)) Enqueue(extra, 0);
                if (Directory.Exists(Path.Combine(dir, "versions")))
                {
                    gameRoots.Add(dir);
                    // 根下模组/存档不会再递归，但允许根旁边存在其他便携启动器。
                }
                if (current.Item2 >= depth) continue;
                foreach (string child in Directory.EnumerateDirectories(dir))
                {
                    cancellation.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(child);
                    if (name == "versions" || Skip.Contains(name)) continue;
                    Enqueue(child, current.Item2 + 1);
                    if (scheduled.Count >= limit) { result.Limited = true; break; }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                if (result.Warnings.Count < 100) result.Warnings.Add(dir + I18nCore.Tr("：") + ex.Message);
            }
        }
        // 先收集配置来源，再解析版本：游戏根不一定在启动器旁边，不能丢掉配置上下文。
        foreach (string root in gameRoots)
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Report(I18nCore.Tr("正在解析实例：") + root);
            try
            {
                contexts.TryGetValue(root, out var sources);
                foreach (var candidate in InspectRoot(root, cancellation, sources))
                {
                    if (result.Candidates.Count >= 512) { result.Limited = true; break; }
                    if (found.Add(candidate.Root + "\n" + candidate.Version)) result.Candidates.Add(candidate);
                }
                if (result.Limited && result.Candidates.Count >= 512) break;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (result.Warnings.Count < 100) result.Warnings.Add(root + I18nCore.Tr("：") + ex.Message);
            }
        }
        result.Candidates = result.Candidates.OrderBy(c => c.Launcher).ThenBy(c => c.Root, PathComparer).ThenBy(c => c.Version).ToList();
        return result;
    }

    private static PyDict Json(string path)
    {
        if (!File.Exists(path)) return new PyDict();
        NoLinks(path);
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException(I18nCore.Tr("配置文件过大：") + path);
        string text = File.ReadAllText(path);
        using var document = JsonDocument.Parse(text);
        return PyJson.Loads(text) as PyDict ?? new PyDict();
    }

    private static Dictionary<string, string> Ini(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;
        NoLinks(path);
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException(I18nCore.Tr("配置文件过大：") + path);
        foreach (string line in File.ReadAllLines(path))
        {
            int split = line.IndexOf(':');
            int eq = line.IndexOf('=');
            if (split < 0 || (eq >= 0 && eq < split)) split = eq;
            if (split > 0) result[line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
        }
        return result;
    }

    private static IEnumerable<string> ParsePclFolders(string value, string relativeTo)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;
        foreach (string item in value.Split(new[] { '|', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string path = item.Substring(item.LastIndexOf('>') + 1).Trim();
            string resolved = ResolvePath(path, relativeTo);
            if (resolved.Length > 0) yield return resolved;
        }
    }

    private static string ResolvePath(string path, string relativeTo)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            path = path.Trim().Trim('"');
            foreach (string key in new[] { "APPDATA", "LOCALAPPDATA", "USERPROFILE", "HOME" })
                if (Environment.GetEnvironmentVariable(key) is string value)
                    path = path.Replace("%" + key + "%", value, StringComparison.OrdinalIgnoreCase);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return "";
            if (path.StartsWith("~/") || path.StartsWith("~\\"))
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Substring(2));
            return FullPath(Path.IsPathRooted(path) ? path : Path.Combine(relativeTo, path));
        }
        catch (Exception) { return ""; }
    }

    private static IEnumerable<string> ConfiguredRoots(string dir, List<string> warnings,
        Dictionary<string, List<SourceContext>> contexts)
    {
        var roots = new List<string>();
        void Add(string root, SourceContext context)
        {
            if (root.Length == 0 || roots.Count >= 512) return;
            roots.Add(root);
            if (!contexts.TryGetValue(root, out var list)) contexts[root] = list = new List<SourceContext>();
            if (!list.Any(c => c.Launcher == context.Launcher && SamePath(c.Workspace, context.Workspace)
                && PyJson.Dumps(c.Profile) == PyJson.Dumps(context.Profile))) list.Add(context);
        }
        foreach (string ini in new[] { Path.Combine(dir, "PCL", "Setup.ini"), Path.Combine(dir, "Setup.ini") })
        {
            try
            {
                var data = Ini(ini);
                string workspace = Path.GetFileName(dir).Equals("PCL", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(dir) : dir;
                var context = new SourceContext { Launcher = "PCL", Workspace = workspace };
                if (data.TryGetValue("LaunchFolders", out string folders))
                    foreach (string path in ParsePclFolders(folders, workspace)) Add(path, context);
                if (data.TryGetValue("LaunchFolderSelect", out string selected)) Add(ResolvePath(selected, workspace), context);
            }
            catch (Exception ex) { if (warnings.Count < 100) warnings.Add(ini + I18nCore.Tr("：") + ex.Message); }
        }
        foreach (string file in new[] { "hmcl.json", ".hmcl.json", "settings.json", "config.json",
            "config/game-directories.json", "config/user-game-directories.json",
            ".hmcl/config/game-directories.json", ".hmcl/config/user-game-directories.json" })
        {
            string full = Path.Combine(dir, file.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) continue;
            if ((file == "config.json" || file == "settings.json") &&
                !Path.GetFileName(dir).TrimStart('.').Equals("hmcl", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                PyDict data = Json(full);
                string workspace = Path.GetFileName(dir) == ".hmcl" ? Path.GetDirectoryName(dir) : dir;
                var profiles = data.Get("configurations") as PyDict ?? data.Get("profiles") as PyDict;
                if (profiles != null)
                    foreach (var pair in profiles)
                        if (pair.Value is PyDict profile)
                        {
                            string value = profile.Get("gameDir") as string;
                            if (string.IsNullOrWhiteSpace(value) && pair.Key == "Default") value = ".minecraft";
                            if (string.IsNullOrWhiteSpace(value)) continue;
                            Add(ResolvePath(value, workspace), new SourceContext
                            { Launcher = "HMCL", Workspace = workspace, Profile = profile });
                        }
                foreach (object item in Py.ListOr(data.Get("directories")))
                    if (item is PyDict entry && entry.Get("path") is string path)
                        Add(ResolvePath(path, workspace), new SourceContext
                        { Launcher = "HMCL", Workspace = workspace, ConfigDirectory = Path.GetDirectoryName(full) });
            }
            catch (Exception ex) { if (warnings.Count < 100) warnings.Add(full + I18nCore.Tr("：") + ex.Message); }
        }
        return roots;
    }

    private static PyDict HmclParent(PyDict local, IEnumerable<string> configDirectories)
    {
        foreach (string config in configDirectories.Where(p => !string.IsNullOrEmpty(p)).Distinct(PathComparer))
        {
            string path = Path.Combine(config, "game-settings.json");
            if (!File.Exists(path)) continue;
            var presets = Py.ListOr(Json(path).Get("presets")).OfType<PyDict>().ToList();
            string id = Py.S(local.Get("parent"));
            var preset = presets.FirstOrDefault(p => Py.S(p.Get("id")) == id && id.Length > 0);
            if (preset != null) return preset;
            string defaultId = Py.S(Json(Path.Combine(config, "launcher-settings.json")).Get("defaultGameSettingsPreset"));
            preset = presets.FirstOrDefault(p => Py.S(p.Get("id")) == defaultId && defaultId.Length > 0);
            if (preset != null) return preset;
        }
        return null;
    }

    public static List<LauncherCandidate> InspectRoot(string root, CancellationToken cancellation = default)
        => InspectRoot(root, cancellation, null);

    private static List<LauncherCandidate> InspectRoot(string root, CancellationToken cancellation, List<SourceContext> sources)
    {
        root = FullPath(root);
        if (sources == null)
        {
            var contexts = new Dictionary<string, List<SourceContext>>(PathComparer);
            foreach (string dir in new[] { root, Path.GetDirectoryName(root) })
                if (!string.IsNullOrEmpty(dir)) ConfiguredRoots(dir, new List<string>(), contexts).ToList();
            contexts.TryGetValue(root, out sources);
        }
        sources = sources ?? new List<SourceContext>();
        var results = new List<LauncherCandidate>();
        string versions = Path.Combine(root, "versions");
        if (!Directory.Exists(versions)) return results;
        NoLinks(versions);
        foreach (string versionDir in Directory.EnumerateDirectories(versions).Take(4096))
        {
            cancellation.ThrowIfCancellationRequested();
            if (results.Count >= 512) break;
            if (IsLink(versionDir)) continue;
            string version = Path.GetFileName(versionDir);
            string manifest = Path.Combine(versionDir, version + ".json");
            if (!File.Exists(manifest)) continue;
            var c = new LauncherCandidate { Root = root, Version = version, GameDirectory = root };
            try
            {
                PyDict json = VersionJson(root, version);
                var identity = Identity(root, version);
                c.MinecraftVersion = identity.Item1;
                c.Loader = identity.Item2;
                string pclFile = Path.Combine(versionDir, "PCL", "Setup.ini");
                string hmclFile = Path.Combine(versionDir, "hmclversion.cfg");
                string modpackFile = Path.Combine(versionDir, "modpack.cfg");
                string modernFile = Path.Combine(versionDir, ".hmcl", "config", "instance-game-settings.json");
                string parent = Path.GetDirectoryName(root) ?? root;
                var source = sources.Count == 1 ? sources[0] : null;
                string workspace = source?.Workspace ?? parent;
                bool pcl = sources.Any(x => x.Launcher == "PCL") || File.Exists(pclFile) || Directory.Exists(Path.Combine(root, "PCL")) || Directory.Exists(Path.Combine(parent, "PCL"));
                bool hmcl = sources.Any(x => x.Launcher == "HMCL") || File.Exists(modpackFile) || File.Exists(hmclFile) || File.Exists(modernFile)
                    || File.Exists(Path.Combine(parent, "hmcl.json")) || File.Exists(Path.Combine(parent, ".hmcl.json"));
                if (pcl && hmcl)
                {
                    c.Launcher = "PCL / HMCL";
                    c.NeedsConfirmation = true;
                    c.Explanation = I18nCore.Tr("存在两种启动器设置，请确认实际运行目录");
                    c.GameDirectory = HasContent(versionDir) ? versionDir : root;
                }
                else if (pcl)
                {
                    c.Launcher = "PCL";
                    var ini = Ini(pclFile);
                    if (ini.TryGetValue("VersionArgumentIndieV2", out string value))
                    {
                        if (!bool.TryParse(value, out bool enabled)) throw new IOException(I18nCore.Tr("无法识别 PCL 隔离设置：") + value);
                        c.GameDirectory = enabled ? versionDir : root;
                        c.Explanation = I18nCore.Tr("PCL 逐版本隔离设置");
                    }
                    else if (ini.TryGetValue("VersionArgumentIndie", out value) && (value == "1" || value == "2"))
                    {
                        c.GameDirectory = value == "1" ? versionDir : root;
                        c.Explanation = I18nCore.Tr("PCL 旧版逐版本隔离设置");
                    }
                    else if (HasContent(versionDir))
                    {
                        c.GameDirectory = versionDir;
                        c.Explanation = I18nCore.Tr("PCL 自动隔离：版本内已有模组或世界");
                    }
                    else
                    {
                        var global = Ini(Path.Combine(workspace, "PCL", "Setup.ini"));
                        if (global.Count == 0) global = Ini(Path.Combine(root, "PCL", "Setup.ini"));
                        if (global.TryGetValue("LaunchArgumentIndieV2", out value) && int.TryParse(value, out int mode))
                        {
                            bool nonRelease = Py.S(json.Get("type")) != "release";
                            bool modded = c.Loader != "vanilla";
                            bool isolated = mode == 1 ? modded : mode == 2 ? nonRelease : mode == 3 ? nonRelease || modded : mode != 0;
                            c.GameDirectory = isolated ? versionDir : root;
                            c.Explanation = I18nCore.Tr("PCL 全局默认隔离设置");
                        }
                        else
                        {
                            c.GameDirectory = versionDir;
                            c.NeedsConfirmation = true;
                            c.Explanation = I18nCore.Tr("未取得 PCL 全局设置；按当前 PCL 默认隔离预选，请核对");
                        }
                    }
                }
                else if (hmcl)
                {
                    c.Launcher = "HMCL";
                    PyDict settings = File.Exists(modpackFile) ? new PyDict() : Json(File.Exists(modernFile) ? modernFile : hmclFile);
                    // HMCL 整合包固定在版本目录运行，优先级高于全局/自定义目录设置。
                    if (File.Exists(modpackFile))
                    {
                        c.GameDirectory = versionDir;
                        c.Explanation = I18nCore.Tr("HMCL 整合包目录（modpack.cfg）");
                    }
                    else if (File.Exists(modernFile))
                    {
                        string custom = Py.S(settings.Get("runningDirectory"));
                        var overrides = Py.ListOr(settings.Get("overrideProperties")).Select(Py.S).ToList();
                        if (custom.Length > 0)
                        {
                            c.GameDirectory = ResolvePath(custom, workspace);
                            c.Explanation = I18nCore.Tr("HMCL 自定义运行目录");
                            if (!Path.IsPathRooted(custom)) c.NeedsConfirmation = true;
                        }
                        else if (overrides.Contains("runningDirectory"))
                        {
                            c.GameDirectory = versionDir;
                            c.Explanation = I18nCore.Tr("HMCL 实例隔离目录");
                        }
                        else
                        {
                            PyDict preset = HmclParent(settings, new[] { source?.ConfigDirectory,
                                Path.Combine(workspace, ".hmcl", "config"), Path.Combine(workspace, "config") });
                            if (preset != null)
                            {
                                string inherited = Py.S(preset.Get("runningDirectory"));
                                c.GameDirectory = inherited.Length == 0 ? root : ResolvePath(inherited, workspace);
                                c.NeedsConfirmation = inherited.Length > 0 && !Path.IsPathRooted(inherited);
                                c.Explanation = I18nCore.Tr("HMCL 继承的运行目录预设");
                            }
                            else
                            {
                                c.NeedsConfirmation = true;
                                c.GameDirectory = HasContent(versionDir) ? versionDir : root;
                                c.Explanation = I18nCore.Tr("HMCL 预设未找到；需确认实际运行目录");
                            }
                        }
                    }
                    else
                    {
                        if (Py.Truthy(settings.Get("usesGlobal")))
                        {
                            var matches = sources.Where(x => x.Launcher == "HMCL" && x.Profile != null).ToList();
                            if (matches.Count == 1 && matches[0].Profile.Get("global") is PyDict inherited) settings = inherited;
                            else { settings = new PyDict(); c.NeedsConfirmation = true; }
                        }
                        string type = Py.Str(settings.Get("gameDirType") ?? "").ToUpperInvariant();
                        if (type == "1" || type == "VERSION_FOLDER") c.GameDirectory = versionDir;
                        else if (type == "2" || type == "CUSTOM")
                        {
                            string custom = Py.S(settings.Get("gameDir"));
                            c.GameDirectory = ResolvePath(custom, workspace);
                            if (!Path.IsPathRooted(custom)) c.NeedsConfirmation = true;
                        }
                        else if (type == "0" || type == "ROOT_FOLDER") c.GameDirectory = root;
                        else
                        {
                            c.GameDirectory = HasContent(versionDir) ? versionDir : root;
                            c.NeedsConfirmation = true;
                        }
                        c.Explanation = c.NeedsConfirmation ? I18nCore.Tr("HMCL 设置继承或目录不明确，请核对") : I18nCore.Tr("HMCL 版本运行目录设置");
                    }
                }
                else
                {
                    c.GameDirectory = HasContent(versionDir) ? versionDir : root;
                    c.Explanation = I18nCore.Tr("通用 Minecraft 目录；请确认隔离方式");
                    c.NeedsConfirmation = true;
                }
                if (sources.Count > 1)
                {
                    c.NeedsConfirmation = true;
                    c.Explanation += I18nCore.Tr("；多个启动器配置引用同一目录，请核对");
                }
                RefreshContents(c, cancellation);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                c.NeedsConfirmation = true;
                c.Warning = ex.Message;
                if (c.Loader.Length == 0) continue; // An invalid version manifest is not a game.
            }
            results.Add(c);
        }
        return results;
    }

    private static bool HasContent(string dir) =>
        Directory.Exists(Path.Combine(dir, "mods")) && !IsLink(Path.Combine(dir, "mods")) && Directory.EnumerateFiles(Path.Combine(dir, "mods")).Any()
        || Directory.Exists(Path.Combine(dir, "saves")) && !IsLink(Path.Combine(dir, "saves")) && Directory.EnumerateDirectories(Path.Combine(dir, "saves")).Any();

    public static void RefreshContents(LauncherCandidate c, CancellationToken cancellation = default)
    {
        c.Mods.Clear();
        c.Worlds.Clear();
        if (string.IsNullOrEmpty(c.GameDirectory) || !Directory.Exists(c.GameDirectory))
        {
            c.Warning = I18nCore.Tr("运行目录不存在，请选择正确目录");
            c.NeedsConfirmation = true;
            return;
        }
        NoLinks(c.GameDirectory);
        string mods = Path.Combine(c.GameDirectory, "mods");
        if (Directory.Exists(mods))
        {
            NoLinks(mods);
            foreach (string file in Directory.EnumerateFiles(mods).Take(16384))
            {
                cancellation.ThrowIfCancellationRequested();
                if (IsMod(file) && !IsLink(file)) c.Mods.Add(Path.GetFileName(file));
            }
            c.Mods.Sort(PathComparer);
        }
        string saves = Path.Combine(c.GameDirectory, "saves");
        if (Directory.Exists(saves))
        {
            NoLinks(saves);
            foreach (string world in Directory.EnumerateDirectories(saves).Take(2048))
            {
                cancellation.ThrowIfCancellationRequested();
                string level = Path.Combine(world, "level.dat");
                if (!IsLink(world) && File.Exists(level) && !IsLink(level) && !BedrockWorlds.IsBedrockDirectory(world))
                    c.Worlds.Add(Path.GetFileName(world));
            }
            c.Worlds.Sort(PathComparer);
        }
    }

    internal static bool IsMod(string file) => file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);

    internal static PyDict VersionJson(string root, string version)
    {
        if (version != Utils.SafeVersionId(version) || version.Any(char.IsControl))
            throw new IOException(I18nCore.Tr("非法版本标识"));
        var json = Json(Path.Combine(root, "versions", version, version + ".json"));
        if (json.Get("id") is not string id || string.IsNullOrWhiteSpace(id))
            throw new IOException(I18nCore.Tr("来源版本清单无效，请先在原启动器中修复"));
        foreach (var key in new[] { "id", "jar", "inheritsFrom" })
            if (json.Get(key) is object value && (value is not string leaf || leaf != Utils.SafeVersionId(leaf)))
                throw new IOException(I18nCore.Tr("非法版本标识"));
        return json;
    }

    public static Tuple<string, string> Identity(string root, string version)
    {
        string loader = "vanilla", mc = "";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string id = version;
        while (id.Length > 0)
        {
            if (!seen.Add(id) || seen.Count > 32) throw new IOException(I18nCore.Tr("版本继承关系无效"));
            PyDict json = VersionJson(root, id);
            string content = PyJson.Dumps(json).ToLowerInvariant();
            if (content.Contains("net.neoforged")) loader = "neoforge";
            else if (loader == "vanilla" && content.Contains("net.minecraftforge")) loader = "forge";
            else if (loader == "vanilla" && content.Contains("quilt-loader")) loader = "quilt";
            else if (loader == "vanilla" && content.Contains("fabric-loader")) loader = "fabric";
            else if (loader == "vanilla" && content.Contains("optifine")) loader = "optifine";
            string parent = Py.S(json.Get("inheritsFrom"));
            string known = Py.S(json.Get("clientVersion"));
            if (known.Length > 0) mc = known;
            if (parent.Length == 0 && mc.Length == 0) mc = Py.S(json.Get("id"));
            id = parent;
        }
        return Tuple.Create(mc, loader);
    }
}
