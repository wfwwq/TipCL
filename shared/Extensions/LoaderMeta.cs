using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using TipCL.Core.Plugins;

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

    // Keep the established bridge payload; only the native picker requests the extra recommendation bit.
    public static List<object> ListLoaderVersions(DownloadManager dm, object mc_version, object loader,
        bool includeRecommendation = false)
    {
        string family = loader == null ? "" : (loader as string)?.Trim().ToLowerInvariant();
        if (family is "" or "none" or "无") return new List<object>();
        if (family == null) throw new InstallError("无效的 Minecraft 版本或加载器");
        string mc = (mc_version as string)?.Trim();
        var plan = LoaderChoicePlan.Current(CompositionHost.Current);
        var (rows, recommended) = Catalog(dm, mc, family, plan, preview: true);
        return rows.Select(e =>
        {
            var row = e.Row();
            if (includeRecommendation) row["recommended"] = e.Id == recommended;
            return (object)row;
        }).ToList();
    }

    internal static (string Mc, string Family) AiQuery(PyDict args)
    {
        string mc = (args.Get("query") as string)?.Trim();
        string family = (args.Get("loader") as string)?.Trim().ToLowerInvariant();
        if (!IsVersionToken(mc) || !IsFamily(family))
            throw new ValueError("查加载器时需指定完整的 Minecraft 版本和已知的加载器。");
        return (mc, family);
    }

    internal static PyDict AiChoices(string mc, string family, object rows)
    {
        if (rows is not List<object> items) throw new InstallError("启动器未返回加载器版本列表。");
        var builds = items.Cast<PyDict>().ToList();
        return PyDict.Of("mc_version", mc, "loader", family, "status", builds.Count == 0 ? "unsupported" : "available",
            "recommended", builds.SingleOrDefault(row => row.Get("recommended") is true)?.Get("id"),
            "versions", builds.Select(row => row["id"]).ToList());
    }

    // Host admission precedes the selected rule; the rule never gets a URL or an unchecked artifact.
    private static (List<Entry> Rows, string Recommended) Catalog(DownloadManager dm, string mc,
        string family, LoaderChoicePlan plan, bool preview)
    {
        var rule = plan.For(family, mc);
        var (status, inventory) = Read(dm, mc, family, rule.Sources);
        plan.RequireCurrent();
        switch (status)
        {
            case Status.Unsupported: return (inventory, null);
            case Status.InvalidQuery: throw new InstallError("无效的 Minecraft 版本或加载器");
            case Status.Malformed: throw new InstallError("加载器版本列表格式错误");
            case Status.Unavailable: throw new InstallError("无法读取加载器版本列表");
        }
        var admitted = rule.Project(inventory);
        if (admitted.Count == 0) throw new InstallError("当前加载器规则没有匹配的构件，请调整规则。");
        int limit = family == "neoforge" ? Math.Min(rule.Preview, 80) : rule.Preview;
        var shown = admitted.Count > limit ? admitted.Take(limit).ToList() : admitted;
        return (preview ? shown : admitted, rule.Suggest(shown));
    }

    // The DevTools extension preflights before creating a test instance. This opaque ticket
    // carries the exact admitted row into the real installer, even beyond the preview limit.
    public static Selection Resolve(DownloadManager dm, string mc, string family, string requested = null)
        => Choose(dm ?? new DownloadManager(2L), mc, family?.Trim().ToLowerInvariant(), requested);

    public readonly struct Selection
    {
        public string Id => Build.Id;
        public string Install(Installer installer) => installer.InstallLoader(this);

        private readonly CompositionHost host;
        private readonly long epoch;
        internal readonly LoaderChoicePlan Plan;
        internal readonly string Mc, Family;
        internal readonly Entry Build;

        internal Selection(CompositionHost host, long epoch, LoaderChoicePlan plan, string mc, string family, Entry build)
        {
            this.host = host;
            this.epoch = epoch;
            (Plan, Mc, Family, Build) = (plan, mc, family, build);
        }

        internal void Check(DownloadManager dm)
        {
            if (dm.Token.IsCancellationRequested || dm.cancel()) throw new TaskCancelled();
            if (host != CompositionHost.Current || host.LoaderEpoch != epoch)
                throw new InstallError("加载器规则已变化，请重新确认版本。");
            Plan.RequireCurrent();
        }

        internal void Commit(DownloadManager dm, string staged, string destination)
        {
            Check(dm);
            host.CommitIfCurrent(Plan, epoch, dm.Token, staged, destination);
        }
    }

    // Locks are matched against the full admitted set, never the preview. A short Forge version
    // is meaningful only if it has a single branch for this exact Minecraft version.
    internal static Selection Choose(DownloadManager dm, string mc, string family, string requested = null,
        string type = null, string patch = null, LoaderChoicePlan plan = null)
    {
        var host = CompositionHost.Current;
        long epoch = host.LoaderEpoch;
        plan ??= LoaderChoicePlan.Current(host);
        mc = mc?.Trim();
        requested = requested?.Trim();
        var (rows, recommendation) = Catalog(dm, mc, family, plan, preview: false);
        if (rows.Count == 0) throw new InstallError("此 Minecraft 版本没有可用的加载器构件。");
        if (string.IsNullOrEmpty(requested) && string.IsNullOrEmpty(type) && string.IsNullOrEmpty(patch))
            requested = recommendation ?? throw new InstallError("请手动选择加载器版本。");

        bool Matches(Entry row)
        {
            if (family == "optifine")
                return (string.IsNullOrEmpty(type) || type == row.Type) &&
                    (string.IsNullOrEmpty(patch) || patch == row.Patch) &&
                    (string.IsNullOrEmpty(requested) || requested == row.Id || requested == row.Type + " " + row.Patch);
            if (row.Id == requested) return true;
            string full = mc + "-" + requested;
            return family switch
            {
                "forge" => row.Id == full || row.Id.StartsWith(full + "-", StringComparison.Ordinal),
                "neoforge" => row.Id == full,
                _ => false
            };
        }

        var matches = rows.Where(Matches).Take(2).ToList();
        if (matches.Count != 1) throw new InstallError("加载器版本不存在或匹配不唯一，请重新选择。");
        var selection = new Selection(host, epoch, plan, mc, family, matches[0]);
        selection.Check(dm);
        return selection;
    }

    private const int MaxRows = 16384;

    internal static bool IsFamily(string family) =>
        family is "fabric" or "quilt" or "forge" or "neoforge" or "optifine" or "liteloader";

    internal static int SourceCount(string family) => family switch { "forge" => 3, "liteloader" => 2, _ => 1 };

    public static bool IsVersionToken(string value) => value is { Length: > 0 and <= 128 }
        && value[0] is not ('.' or '-' or '+') && value[value.Length - 1] != '.' && !value.Contains("..")
        && value.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '-' or '+');

    private static string Required(object field) => field is string text && IsVersionToken(text)
        ? text : throw new InvalidDataException();

    internal static (Status State, List<Entry> Rows) Read(DownloadManager dm, object mcVersion, object loader, int budget = 3)
    {
        string family = loader == null ? "" : (loader as string)?.Trim().ToLowerInvariant();
        if (family is "" or "none" or "无") return (Status.Unsupported, new List<Entry>());
        string mc = (mcVersion as string)?.Trim();
        if (!IsVersionToken(mc) || !IsFamily(family))
            return (Status.InvalidQuery, new List<Entry>());

        dm ??= new DownloadManager(2L);
        string segment = Uri.EscapeDataString(mc);
        int sources = Math.Min(budget, SourceCount(family));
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
            if (versions.Any(pair => !IsVersionToken(pair.Key) || pair.Value is not PyDict)) throw new InvalidDataException();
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
