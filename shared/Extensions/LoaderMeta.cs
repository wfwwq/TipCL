using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace TipCL.Core.Launcher;

/// <summary>Shared, read-only loader inventory. Only the host chooses the metadata URLs.</summary>
public static class LoaderMeta
{
    public static readonly PyDict NEOFORGE_MC_MAP = PyDict.Of("1.20.1", "47.1", "1.20.2", "20.2", "1.20.3", "20.3", "1.20.4", "20.4", "1.20.5", "20.5", "1.20.6", "20.6", "1.21", "21.0", "1.21.1", "21.1");

    internal static object G(object o, string k) => o is PyDict row ? row.Get(k)
        : throw new AttributeError("'" + Py.TypeName(o) + "' object has no attribute 'get'");

    internal enum Status { Available, Unsupported, Malformed, Unavailable, InvalidQuery }

    internal readonly struct Entry
    {
        internal readonly string Id, Type, Patch;
        internal readonly bool Stable;

        internal Entry(string id, bool stable, string type = null, string patch = null) =>
            (Id, Stable, Type, Patch) = (id, stable, type, patch);

        internal PyDict Row() => Type == null
            ? PyDict.Of("id", Id, "label", Id, "stable", Stable)
            : PyDict.Of("id", Id, "label", Type + " " + Patch, "stable", Stable, "type", Type, "patch", Patch);
    }

    // Do not reflect raw upstream bodies, URLs or transport exception text across the launcher bridge.
    public static List<object> ListLoaderVersions(DownloadManager dm, object mc_version, object loader)
    {
        var (status, rows) = Read(dm, mc_version, loader);
        switch (status)
        {
            case Status.Unsupported: return new List<object>();
            case Status.InvalidQuery: throw new InstallError("无效的 Minecraft 版本或加载器");
            case Status.Malformed: throw new InstallError("加载器版本列表格式错误");
            case Status.Unavailable: throw new InstallError("无法读取加载器版本列表");
        }
        // The bridge historically shows only the newest 80; a pinned install needs the full inventory.
        if (string.Equals((loader as string)?.Trim(), "neoforge", StringComparison.OrdinalIgnoreCase))
            rows = rows.Take(80).ToList();
        return rows.Select(e => (object)e.Row()).ToList();
    }

    private const int MaxRows = 16384;

    private static bool Atom(string value) => value is { Length: > 0 and <= 128 }
        && value[0] is not ('.' or '-' or '+') && value[value.Length - 1] != '.' && !value.Contains("..")
        && value.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-' or '+');

    private static string Required(object field) => field is string text && Atom(text)
        ? text : throw new InvalidDataException();

    internal static (Status State, List<Entry> Rows) Read(DownloadManager dm, object mcVersion, object loader)
    {
        string family = loader == null ? "" : (loader as string)?.Trim().ToLowerInvariant();
        if (family is "" or "none" or "无") return (Status.Unsupported, new List<Entry>());
        string mc = (mcVersion as string)?.Trim();
        if (!Atom(mc) || family is not ("fabric" or "quilt" or "forge" or "neoforge" or "optifine" or "liteloader"))
            return (Status.InvalidQuery, new List<Entry>());

        dm ??= new DownloadManager(2L);
        string segment = Uri.EscapeDataString(mc);
        int sources = family switch { "forge" => 3, "liteloader" => 2, _ => 1 };
        var failure = Status.Unavailable;
        for (int source = 0; source < sources; source++)
        {
            if (dm.Token.IsCancellationRequested || dm.cancel()) throw new TaskCancelled();
            try
            {
                object data = family switch
                {
                    "fabric" => dm.FetchJson("https://meta.fabricmc.net/v2/versions/loader/" + segment, 30L),
                    "quilt" => dm.FetchJson("https://meta.quiltmc.org/v3/versions/loader/" + segment, 30L),
                    "optifine" => dm.FetchJson(Optifine.BMCL + "/optifine/" + segment, 30L),
                    "liteloader" => dm.FetchJson(source == 0 ? Liteloader.BMCL + "/liteloader/list" : Liteloader.OFFICIAL, 20L),
                    "forge" when source == 0 => dm.FetchJson("https://bmclapi2.bangbang93.com/forge/minecraft/" + segment, 30L),
                    "forge" when source == 1 => dm.FetchText("https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/maven-metadata.xml", 40L),
                    "forge" => dm.FetchText("https://maven.minecraftforge.net/net/minecraftforge/forge/maven-metadata.xml", 40L, expand: false),
                    _ => dm.FetchText("https://maven.neoforged.net/releases/net/neoforged/neoforge/maven-metadata.xml", 30L, expand: false)
                };
                if (dm.Token.IsCancellationRequested || dm.cancel()) throw new TaskCancelled();
                var rows = Normalize(family, mc, source, data);
                if (rows.Count > 0) return (Status.Available, rows);
                // A valid empty catalogue is authoritative, except for Forge's established mirror chain.
                if (family != "forge" || source == sources - 1) return (Status.Unsupported, rows);
            }
            catch (Exception ex) when (ex is not TaskCancelled &&
                (dm.Token.IsCancellationRequested || dm.cancel() || Downloader.IsCancel(ex)))
            {
                throw new TaskCancelled();
            }
            catch (Exception ex) when (ex is JSONDecodeError or XmlException or InvalidDataException)
            {
                failure = Status.Malformed;
            }
            catch (Exception ex) when (ex is NetError or HTTPError or DownloadError or OperationCanceledException or IOException)
            {
                // Try only the remaining existing metadata sources for this family and MC.
            }
        }
        return (failure, new List<Entry>());
    }

    private static List<Entry> Normalize(string family, string mc, int source, object data)
    {
        var rows = new List<Entry>();
        var seen = new Dictionary<string, Entry>(StringComparer.Ordinal);
        void Add(Entry entry)
        {
            if (seen.TryGetValue(entry.Id, out var previous))
            {
                if (previous.Type != entry.Type || previous.Patch != entry.Patch || previous.Stable != entry.Stable)
                    throw new InvalidDataException();
                return;
            }
            if (rows.Count == MaxRows) throw new InvalidDataException();
            seen.Add(entry.Id, entry);
            rows.Add(entry);
        }

        if (family == "neoforge" || (family == "forge" && source != 0))
        {
            var versions = MavenVersions((string)data);
            if (family == "neoforge")
            {
                foreach (string version in NeoVersions(versions, mc))
                    Add(new Entry(version, version.IndexOf("beta", StringComparison.OrdinalIgnoreCase) < 0));
            }
            else
            {
                foreach (string version in versions.Where(v => v.StartsWith(mc + "-", StringComparison.Ordinal)))
                    Add(ForgeEntry(version, mc));
            }
        }
        else if (family == "liteloader")
        {
            if (data is not PyDict root) throw new InvalidDataException();
            var versions = root.ContainsKey("versions") || source == 1 ? root.Get("versions") as PyDict : root;
            if (versions == null || versions.Count > MaxRows) throw new InvalidDataException();
            if (versions.Any(pair => !Atom(pair.Key) || pair.Value is not PyDict)) throw new InvalidDataException();
            if (!versions.ContainsKey(mc)) return rows;
            if (versions.Get(mc) is not PyDict builds) throw new InvalidDataException();
            foreach (string key in new[] { "repo", "artefacts", "snapshots" })
            {
                if (builds.Get(key) is not PyDict section) continue;
                var artifacts = section.Get("com.mumfrey:liteloader") as PyDict ?? section;
                if (artifacts.Count > MaxRows) throw new InvalidDataException();
                foreach (var pair in artifacts)
                {
                    if (pair.Value is not PyDict artifact) continue;
                    var id = artifact.Get("version") ?? (pair.Key.StartsWith(mc + "-", StringComparison.Ordinal) ? pair.Key : null);
                    if (id == null) continue;
                    string version = Required(id);
                    if (version.StartsWith(mc + "-", StringComparison.Ordinal))
                        Add(new Entry(version, !version.EndsWith("-SNAPSHOT", StringComparison.OrdinalIgnoreCase)));
                }
            }
            if (rows.Count == 0) throw new InvalidDataException();
        }
        else
        {
            if (data is not List<object> items || items.Count > MaxRows) throw new InvalidDataException();
            foreach (object item in items)
            {
                if (item is not PyDict row) throw new InvalidDataException();
                if (family is "fabric" or "quilt")
                {
                    if (row.Get("loader") is not PyDict loader) throw new InvalidDataException();
                    Add(new Entry(Required(loader.Get("version")), loader.Get("stable") is true));
                    continue;
                }
                if (row.Get("mcversion") is object match && Required(match) != mc) throw new InvalidDataException();
                if (family == "optifine")
                {
                    string type = Required(row.Get("type")), patch = Required(row.Get("patch"));
                    Add(new Entry(Required(type + "_" + patch), true, type, patch));
                    continue;
                }
                string version = Required(row.Get("version"));
                string branch = row.Get("branch") is null or "" ? "" : "-" + Required(row.Get("branch"));
                if (!version.StartsWith(mc + "-", StringComparison.Ordinal))
                {
                    if (version == mc || version.Contains("-") || row.Get("mcversion") == null) throw new InvalidDataException();
                    version = Required(mc + "-" + version + branch);
                }
                else if (branch != "" && !version.EndsWith(branch, StringComparison.Ordinal))
                    throw new InvalidDataException();
                Add(ForgeEntry(version, mc));
            }
        }
        if (family == "forge")
            return rows.OrderByDescending(e => e.Id, Comparer<string>.Create((a, b) => Installer.ForgeSortCompare(a, b, mc))).ToList();
        return rows;
    }

    private static Entry ForgeEntry(string version, string mc)
    {
        if (version.Length <= mc.Length + 1) throw new InvalidDataException();
        return new Entry(version, version.IndexOf("-pre", StringComparison.OrdinalIgnoreCase) < 0);
    }

    private static List<string> MavenVersions(string text)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 };
        using var reader = XmlReader.Create(new StringReader(text), settings);
        var xml = new XmlDocument { XmlResolver = null };
        xml.Load(reader);
        var sections = xml.SelectNodes("/metadata/versioning/versions");
        if (sections.Count != 1) throw new InvalidDataException();
        var versions = sections[0];
        var result = new List<string>();
        foreach (XmlNode node in versions.ChildNodes)
        {
            if (node.NodeType == XmlNodeType.Comment) continue;
            if (node.Name != "version" || node.SelectSingleNode("*") != null || result.Count == MaxRows)
                throw new InvalidDataException();
            result.Add(Required(node.InnerText.Trim()));
        }
        return result;
    }

    public static string NeoforgePrefix(string mc_version)
    {
        string text = Py.Strip(mc_version ?? "");
        if (text.Length == 0) return "";
        if (NEOFORGE_MC_MAP.Get(text) is string prefix) return prefix;
        string calver = Installer.NeoforgeCalverPrefix(text);
        if (calver != null) return calver;
        var parts = Installer._mc_tuple(text);
        return parts[0] == 1 && (parts[1] > 20 || parts[1] == 20 && parts[2] >= 2)
            ? string.Join(".", text.Split('.').Skip(1)) : "";
    }

    private static IEnumerable<string> NeoVersions(List<string> versions, string mc)
    {
        string prefix = NeoforgePrefix(mc);
        string boundary = prefix.Length > 0 && versions.Any(v => v.StartsWith(prefix + ".", StringComparison.Ordinal))
            ? prefix + "." : mc + "-";
        return versions.Where(v => v.StartsWith(boundary, StringComparison.Ordinal) && v.Length > boundary.Length)
            .Distinct(StringComparer.Ordinal).Reverse();
    }

    public static List<string> FilterNeoforgeVersions(IEnumerable<object> versions, string mc_version)
    {
        string mc = Py.Strip(mc_version ?? "");
        if (mc.Length == 0 || versions == null) return new List<string>();
        return NeoVersions(versions.Select(v => Py.Strip(Py.Str(v))).ToList(), mc).Take(80).ToList();
    }
}
