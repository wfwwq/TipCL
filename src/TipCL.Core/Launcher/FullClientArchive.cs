using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TipCL.Core.Launcher;

/// <summary>
/// Local, already-installed Java Edition clients. Shared by Avalonia and WPF.
/// This is deliberately separate from installing distribution manifests: no network,
/// loader installation, processors, launch hooks or writes to the current instance.
/// </summary>
public static partial class FullClientArchive
{
    private const int MaxEntries = 200_000;
    private const long MaxOutput = 8L << 30;
    private const int MaxVersionBytes = 2 << 20;
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex VersionPath = new Regex(
        @"(?:^|/)versions/([^/]+)/([^/]+)\.json\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Text(string zh, string en) => I18nCore.CurrentLanguage() == "en" ? en : zh;
    public static string Title => Text("导入完整客户端", "Import complete client");
    public static string Warning => Text(
        "会新建独立实例，不更改当前游戏。客户端、模组和模组脚本可在启动游戏时运行代码。只导入可信来源的包；导入不会启动游戏。",
        "Creates a separate instance without changing your current game. The client, mods and mod scripts can run code when you launch it. Only import a trusted ZIP. Import will not launch the game.");
    public static string Changed => Text("压缩包内容已变更，请重新选择。", "The ZIP changed. Please select it again.");

    public static string Summary(PyDict pack) => Text("已新建实例：", "New instance: ") + pack["instance"] +
        " / " + pack["version_id"] + Text("。如缺少当前平台的依赖或资源，请在版本管理中选择「修复」。",
            ". If dependencies or assets are missing on this platform, select Repair in version management.");

    public sealed class Choice
    {
        public string Root { get; internal set; } = "";
        public string Version { get; internal set; } = "";
        public string Member { get; internal set; } = "";
        public string Minecraft { get; internal set; } = "";
        public string Loader { get; internal set; } = "";
        public string Label => string.Join(" · ", new[] { Version, Loader,
            Minecraft == Version ? "" : Minecraft, Root.Length == 0 ? "/" : Root }.Where(x => x.Length > 0));
        internal PyDict Json;
    }

    // ZipArchive materializes the central directory before Entries.Count is available.
    // Bound its reads too, including ZIP64, not just the extracted file stream.
    internal sealed class ArchiveFile : FileStream
    {
        private long remaining = 64L << 20;
        public ArchiveFile(string path) : base(path, FileMode.Open, FileAccess.Read, FileShare.Read) { }
        public void DirectoryRead() => remaining = long.MaxValue;
        private int Charge(int n)
        {
            if (n > 0 && (remaining -= n) < 0) throw TooLarge();
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => Charge(base.Read(buffer, offset, count));
#if NET8_0_OR_GREATER
        public override int Read(Span<byte> buffer) => Charge(base.Read(buffer));
#endif
        public override int ReadByte()
        {
            Charge(1);
            return base.ReadByte();
        }
    }

    private static ModpackError TooLarge() => new ModpackError(Text(
        "压缩包超过安全限制。请只打包要导入的客户端和依赖，解压后不超过 8 GiB。",
        "ZIP exceeds import limits. Include only the desired client and its dependencies (up to 8 GiB extracted)."));

    private static void CheckCancel(Func<bool>? cancel)
    {
        if (cancel?.Invoke() == true) throw new OperationCanceledException(Text("用户取消", "Cancelled"));
    }

    private static string NameOf(ZipArchiveEntry entry)
    {
        string name = entry.FullName.Replace('\\', '/');
        int start = 0;
        while (start + 1 < name.Length && name[start] == '.' && name[start + 1] == '/') start += 2;
        return start == 0 ? name : name.Substring(start);
    }

    private static byte[] ReadBytes(ZipArchiveEntry entry, int limit)
    {
        if (entry.Length < 0 || entry.Length > limit) throw TooLarge();
        using Stream input = entry.Open();
        byte[] data = new byte[(int)entry.Length];
        int read = 0;
        while (read < data.Length)
        {
            int n = input.Read(data, read, data.Length - read);
            if (n == 0) throw new InvalidDataException(entry.FullName);
            read += n;
        }
        if (input.ReadByte() != -1) throw TooLarge();
        return data;
    }

    private static JsonDocument ReadJson(ZipArchiveEntry entry, int limit)
    {
        byte[] data = ReadBytes(entry, limit);
        int skip = data.Length >= 3 && data[0] == 239 && data[1] == 187 && data[2] == 191 ? 3 : 0;
        return JsonDocument.Parse(new ReadOnlyMemory<byte>(data, skip, data.Length - skip),
            new JsonDocumentOptions { MaxDepth = 32 });
    }

    private static bool IsStandard(ZipArchiveEntry e)
    {
        string name = NameOf(e);
        if (name.Count(c => c == '/') > 4) return false;
        string leaf = name.Substring(name.LastIndexOf('/') + 1);
        if (Names.Equals(leaf, "modrinth.index.json")) return true;
        if (!Names.Equals(leaf, "manifest.json")) return false;
        try
        {
            // A config directory may contain unrelated manifest.json files.
            using var doc = ReadJson(e, MaxVersionBytes);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("minecraft", out var mc)
                && mc.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    private static List<Choice> Scan(ZipArchive zip, ArchiveFile file, Func<bool>? cancel)
    {
        var entries = zip.Entries;
        file.DirectoryRead();
        if (entries.Count > MaxEntries) throw TooLarge();
        var versions = new List<(ZipArchiveEntry Entry, Choice Choice)>();
        int budget = 16 << 20;
        foreach (var entry in entries)
        {
            CheckCancel(cancel);
            string name = NameOf(entry);
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            Match m = VersionPath.Match(name);
            if (!m.Success || !Names.Equals(m.Groups[1].Value, m.Groups[2].Value)) continue;
            if (versions.Count >= 256) throw TooLarge();
            versions.Add((entry, new Choice {
                Root = m.Index == 0 ? "" : name.Substring(0, m.Index + 1),
                Version = m.Groups[1].Value,
                Member = name
            }));
        }
        if (versions.Count == 0) return new List<Choice>();
        foreach (var e in entries.Where(e => e.FullName.EndsWith("manifest.json", StringComparison.OrdinalIgnoreCase)
            || e.FullName.EndsWith("modrinth.index.json", StringComparison.OrdinalIgnoreCase)))
        {
            if (e.Length > budget || (budget -= (int)e.Length) < 0) throw TooLarge();
            if (IsStandard(e)) return new List<Choice>();
        }

        // A matched version tree must never fall through to the legacy "plain" copier
        // on invalid JSON. Keep valid siblings selectable if an old version is corrupt.
        var choices = new List<Choice>();
        string? invalid = null;
        foreach (var pair in versions)
        {
            CheckCancel(cancel);
            Choice c = pair.Choice;
            if (pair.Entry.Length > MaxVersionBytes || (budget -= (int)pair.Entry.Length) < 0) throw TooLarge();
            try
            {
                ValidatePath(c.Member);
                using var doc = ReadJson(pair.Entry, MaxVersionBytes);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
                var raw = (PyDict)PyJson.Loads(doc.RootElement.GetRawText());
                c.Json = CleanVersion(raw, c.Version);
                c.Minecraft = MinecraftOf(c.Json);
                if (c.Minecraft.Length == 0 && Manifest.LooksLikeMinecraftVersion(raw["id"])) c.Minecraft = Py.S(raw["id"]);
                c.Loader = LoaderOf(c.Json);
                choices.Add(c);
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidDataException || ex is PyException)
            {
                invalid ??= c.Member + ": " + ex.Message;
            }
        }
        if (choices.Count == 0) throw new ModpackError(
            Text("找到了版本目录，但版本 JSON 不可用：", "No usable version JSON: ") + invalid);
        return choices.OrderByDescending(c => c.Loader.Length > 0).ThenBy(c => c.Member, Names).ToList();
    }

    /// <summary>Returns no choices for ordinary packs, folders, and non-ZIP files.</summary>
    public static IReadOnlyList<Choice> Probe(string path)
    {
        if (!File.Exists(path)) return Array.Empty<Choice>();
        try
        {
            using var file = new ArchiveFile(path);
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            return Scan(zip, file, null);
        }
        catch (InvalidDataException) { return Array.Empty<Choice>(); }
    }

    /// <summary>
    /// For the UI, a non-empty member identifies the exact choice confirmed by the user;
    /// an empty string means they confirmed a standard pack. A direct InstallAuto caller
    /// can omit the member when there is only one possible version.
    /// </summary>
    internal static PyDict? TryImport(string path, string? member, object instanceName,
        Action<string, long, long>? progress, Func<bool>? cancel)
    {
        CheckCancel(cancel);
        using var file = new ArchiveFile(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var choices = Scan(zip, file, cancel);
        if (choices.Count == 0)
        {
            if (!string.IsNullOrEmpty(member)) throw new ModpackError(Changed);
            return null;
        }
        if (member == null && choices.Count != 1) throw new ModpackError(Text(
            "包内有多个版本。请在「版本库 → 导入整合包」中选择要导入的目录和版本。",
            "Several versions found. Choose a folder and version in Library → Import modpack."));
        Choice selected = member == null ? choices[0] : choices.FirstOrDefault(c => c.Member == member)
            ?? throw new ModpackError(Changed);
        return Publish(zip, choices, selected, Py.S(instanceName), progress, cancel);
    }
}
