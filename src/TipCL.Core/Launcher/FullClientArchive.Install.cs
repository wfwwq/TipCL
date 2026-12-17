using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

public static partial class FullClientArchive
{
    private static readonly HashSet<string> GameFolders = new HashSet<string>(Names) {
        "mods", "config", "defaultconfigs", "saves", "resourcepacks", "shaderpacks", "texturepacks",
        "datapacks", "kubejs", "scripts", "crafttweaker", "resources", "patchouli_books",
        "global_packs", "openloader", "fancymenu", "schematics", "blueprints"
    };
    private static readonly HashSet<string> GameFiles = new HashSet<string>(Names) {
        "options.txt", "optionsof.txt", "optionsshaders.txt", "servers.dat"
    };
    private static readonly Regex PrivateFile = new Regex(
        @"(?:^|[/_.-])(?:accounts?|launcher_accounts|credentials?|passwords?|authlib|tokens?|session|cookies?|secrets?|apikey|access_token|refresh_token|private_key|tipcl|pcl|hmcl)(?:[/_.-]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SkipExtensions = new HashSet<string>(Names) {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".sh", ".command", ".app", ".dll", ".so",
        ".dylib", ".lnk", ".desktop", ".url", ".msi", ".scr", ".reg", ".py", ".class", ".key", ".pfx", ".pem"
    };

    private static readonly Regex AssetObject = new Regex(
        @"^assets/objects/[a-f0-9]{2}/[a-f0-9]{40}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsGameData(string path)
    {
        if (GameFiles.Contains(path)) return true;
        int slash = path.IndexOf('/');
        if (slash < 1 || !GameFolders.Contains(path.Substring(0, slash))) return false;
        string ext = Path.GetExtension(path);
        if (SkipExtensions.Contains(ext) || PrivateFile.IsMatch(path)) return false;
        return !Names.Equals(ext, ".jar") || Names.Equals(path.Substring(0, slash), "mods");
    }

    // Archive classification is case-insensitive, but the game opens these
    // fixed names literally on case-sensitive filesystems. Leave user names alone.
    private static string CanonicalGameDataPath(string path)
    {
        int slash = path.IndexOf('/');
        return slash < 0 ? path :
            path.Substring(0, slash).ToLowerInvariant() + path.Substring(slash);
    }

    private static List<Choice> Dependencies(List<Choice> choices, Choice selected)
    {
        var chain = new List<Choice> { selected };
        while (chain.Last().Json.Get("inheritsFrom") is string id)
        {
            Choice? parent = choices.FirstOrDefault(c => Names.Equals(c.Root, selected.Root) && Names.Equals(c.Version, id));
            if (parent == null) throw new ModpackError(Text(
                "缺少或无法读取父版本，请把它的版本目录也放进同一个 ZIP：",
                "Missing or invalid parent. Include this version directory in the same ZIP: ") + id);
            if (chain.Contains(parent) || chain.Count >= 16) throw new ModpackError(Text(
                "版本继承循环或层级过多。", "Cyclic or overly deep version inheritance."));
            chain.Last().Json["inheritsFrom"] = parent.Version;
            chain.Add(parent);
        }
        return chain;
    }

    private static void CheckIndex(ZipArchiveEntry entry)
    {
        // Repair later uses both the object keys and hashes as paths.
        using var doc = ReadJson(entry, 16 << 20);
        if (!doc.RootElement.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException(entry.FullName);
        foreach (var item in objects.EnumerateObject())
        {
            ValidatePath(item.Name);
            if (!item.Value.TryGetProperty("hash", out var hash) || !Regex.IsMatch(hash.GetString() ?? "", @"^[a-fA-F0-9]{40}\z"))
                throw new InvalidDataException(entry.FullName);
        }
    }

    private static string ClientJar(string id) => "versions/" + id + "/" + id + ".jar";

    private static Dictionary<string, ZipArchiveEntry> Plan(ZipArchive zip, List<Choice> chain, Func<bool>? cancel)
    {
        Choice selected = chain[0];
        var jars = new Dictionary<string, string>(Names);
        var indexes = new Dictionary<string, string>(Names);
        foreach (var c in chain)
        {
            jars[ClientJar(c.Version)] = ClientJar(c.Version);
            if (c.Json["jar"] is string id) jars[ClientJar(id)] = ClientJar(id);
            if (c.Json["assetIndex"] is PyDict index)
            {
                string path = "assets/indexes/" + index["id"] + ".json";
                indexes[path] = path;
            }
        }
        long remaining = MaxOutput;
        var files = new Dictionary<string, ZipArchiveEntry>(Names);
        string versionPrefix = "versions/" + selected.Version + "/";
        var seen = new HashSet<string>(Names);
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            CheckCancel(cancel);
            string name = NameOf(e);
            if (!name.StartsWith(selected.Root, StringComparison.OrdinalIgnoreCase)
                || name.EndsWith("/", StringComparison.Ordinal)) continue;
            string rel = ValidatePath(name.Substring(selected.Root.Length));
            int kind = (e.ExternalAttributes >> 16) & 0xf000;
            if ((kind != 0 && kind != 0x8000) || (e.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(Text("不支持链接或特殊文件：", "Link or special entry: ") + rel);
            if (!seen.Add(rel.Normalize())) throw new InvalidDataException(Text("包内路径重复：", "Duplicate ZIP path: ") + rel);
            if (jars.TryGetValue(rel, out string jar)) rel = jar;
            else if (indexes.TryGetValue(rel, out string index))
            {
                CheckIndex(e);
                rel = index;
            }
            else if (rel.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string data = rel.Substring(versionPrefix.Length);
                if (!IsGameData(data)) continue;
                rel = versionPrefix + CanonicalGameDataPath(data);
            }
            else if (rel.StartsWith("libraries/", StringComparison.OrdinalIgnoreCase)
                && rel.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                rel = "libraries/" + rel.Substring("libraries/".Length);
            else if (AssetObject.IsMatch(rel))
                rel = "assets/objects/" + rel.Substring("assets/objects/".Length);
            else if (rel.StartsWith("assets/virtual/", StringComparison.OrdinalIgnoreCase))
            {
                if (SkipExtensions.Contains(Path.GetExtension(rel)) || PrivateFile.IsMatch(rel)) continue;
                rel = "assets/virtual/" + rel.Substring("assets/virtual/".Length);
            }
            else if (IsGameData(rel)) rel = CanonicalGameDataPath(rel);
            else continue;

            if (e.Length < 0 || e.Length > (2L << 30) || e.Length > remaining || e.CompressedLength > (2L << 30)) throw TooLarge();
            remaining -= e.Length;
            if (files.ContainsKey(rel)) throw new InvalidDataException(rel);
            files.Add(rel, e);
        }
        var gameJar = chain.Select(c => ClientJar(c.Version))
            .Concat(chain.Where(c => c.Json["jar"] != null).Select(c => ClientJar((string)c.Json["jar"])))
            .FirstOrDefault(j => files.TryGetValue(j, out var entry) && entry.Length > 0);
        if (gameJar == null || (files.TryGetValue(ClientJar(selected.Version), out var own) && own.Length == 0))
            throw new ModpackError(Text("包内缺少客户端 JAR，请连同原版或父版本 JAR 一起打包。",
                "Client JAR missing. Include the original or parent client JAR in the ZIP."));
        // The launcher searches only the direct parent. Name the actual JAR for deeper chains.
        if (!files.ContainsKey(ClientJar(selected.Version))) selected.Json["jar"] = gameJar.Split('/')[1];
        return files;
    }

    // Preserve root-only packs as shared *within this new instance*. In mixed packs,
    // never merge two mod sets: use isolated data when present, and seed only entire
    // missing categories from the root when the chosen mode won't link them.
    private static string PrepareIsolation(Dictionary<string, ZipArchiveEntry> files, string version)
    {
        var paths = files.Keys;
        string prefix = "versions/" + version + "/";
        var isolated = new HashSet<string>(paths.Where(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Substring(prefix.Length)).Where(IsGameData).Select(p => p.Split('/')[0]), Names);
        if (isolated.Count == 0) return "none";
        string mode = isolated.SetEquals(new[] { "saves" }) ? "saves" :
            !isolated.Contains("saves") && paths.Any(p => p.StartsWith("saves/", StringComparison.OrdinalIgnoreCase)) ? "mods" : "all";
        if (mode == "saves") isolated.UnionWith(VersionSettings.SHARED_LINKS);
        if (mode == "mods") isolated.UnionWith(new[] { "saves", "resourcepacks", "shaderpacks" });
        foreach (var path in paths.Where(IsGameData).ToArray())
        {
            if (!isolated.Contains(path.Split('/')[0])) files.Add(prefix + path, files[path]);
        }
        if (files.Count > MaxEntries || files.Values.Sum(e => e.Length) > MaxOutput) throw TooLarge();
        return mode;
    }

    private static void ValidateTargets(Dictionary<string, ZipArchiveEntry> files)
    {
        var names = files.Keys.ToArray();
        Array.Sort(names, Names);
        foreach (string file in names)
        {
            string prefix = file + "/";
            int child = Array.BinarySearch(names, prefix, Names);
            if (child < 0) child = ~child;
            if (child < names.Length && names[child].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(file);
        }
    }

    private static void Extract(Dictionary<string, ZipArchiveEntry> plan, string dest,
        Action<string, long, long>? progress, Func<bool>? cancel)
    {
        long done = 0, total = plan.Values.Sum(e => e.Length);
        int count = 0;
        byte[] buffer = new byte[81920];
        foreach (var pair in plan)
        {
            CheckCancel(cancel);
            string path = Path.GetFullPath(Path.Combine(dest, pair.Key.Replace('/', Path.DirectorySeparatorChar)));
            if (!path.StartsWith(dest + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new InvalidDataException(pair.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using Stream input = pair.Value.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long left = pair.Value.Length;
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                CheckCancel(cancel);
                if (n > left || done + n > MaxOutput) throw TooLarge();
                output.Write(buffer, 0, n);
                left -= n;
                done += n;
            }
            if (left != 0) throw new InvalidDataException(pair.Key);
            if (count++ % 128 == 0 || count == plan.Count) progress?.Invoke(Title, done, total);
        }
    }

    public static string SuggestName(string raw)
    {
        string name = Instances.SanitizeInstanceName(raw).Replace(';', '-');
        if (Instances._STANDARD_DIRS.Contains(name, Names) || Names.Equals(name, "assets")) name = "MC-" + name;
        return Instances.UniqueInstanceName(name);
    }

    private static PyDict Publish(ZipArchive zip, List<Choice> choices, Choice selected, string requested,
        Action<string, long, long>? progress, Func<bool>? cancel)
    {
        var chain = Dependencies(choices, selected);
        var plan = Plan(zip, chain, cancel);
        string name = Segment(SuggestName(string.IsNullOrWhiteSpace(requested) ? selected.Version : requested));
        string root = Path.GetFullPath(PPath.Abs(Instances.RootDir()));
        string target = Path.Combine(root, name);
        string stage = Path.Combine(root, ".tipcl-import-" + Guid.NewGuid().ToString("N"));
        // The temporary parent itself must never contain .instance.json. Even while
        // another window refreshes the Library only the final atomic move is visible.
        string dest = Path.Combine(stage, "client");
        var pack = PyDict.Of("source", "full-client", "name", name, "instance", name, "version_id", selected.Version,
            "mc_version", chain.Select(c => c.Minecraft).FirstOrDefault(x => x.Length > 0) ?? "",
            "loader", chain.Select(c => c.Loader).FirstOrDefault(x => x.Length > 0)?.ToLowerInvariant() ?? "");
        string mode = PrepareIsolation(plan, selected.Version);
        ValidateTargets(plan);
        try
        {
            Directory.CreateDirectory(dest);
            Extract(plan, dest, progress, cancel);
            foreach (var c in chain)
            {
                string dir = Path.Combine(dest, "versions", c.Version);
                Directory.CreateDirectory(dir);
                Utils.WriteJson(Path.Combine(dir, c.Version + ".json"), c.Json);
                Utils.WriteJson(Path.Combine(dir, VersionSettings.FILE_NAME),
                    PyDict.Of("isolation", c == selected ? mode : "all", "hidden", c != selected));
            }
            Utils.WriteJson(Path.Combine(dest, Instances.INSTANCE_META), PyDict.Of(
                "name", name, "modpack", pack, "private_client", true, "mc_version", selected.Version, "java", Instances.JAVA_AUTO));
            CheckCancel(cancel);
            Directory.Move(dest, target);
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Utils.log.Warning("Import cleanup failed: %s", ex.Message);
            }
        }
        return pack;
    }
}
