using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using TipCL.Core.Launcher;

namespace TipCL.Core.Plugins;

/// <summary>Trusted, inert metadata. The release embeds a description and a pin, never a pack's code.</summary>
public sealed class ExtensionPack
{
    public string Id { get; }
    public string Name { get; }
    public string NameEn { get; }
    public string Description { get; }
    public string DescriptionEn { get; }
    public string Version { get; }
    public string AssemblyName { get; }
    public string Engine { get; }
    public int HostApi { get; }
    public IReadOnlyList<string> Platforms { get; }
    public IReadOnlyList<string> Capabilities { get; }
    public IReadOnlyList<string> EntryPoints { get; }
    public string Sha256 { get; }
    public string FileName => Id + "-" + Version + "-" + Target + ".tipclx";
    public bool Compatible => HostApi == 1 && Platforms.Contains(Platform) && SemVer.Satisfies(AppInfo.APP_VERSION, Engine);
#if NETFRAMEWORK
    public const string Target = "wpf";
    public const string Platform = "windows";
#else
    public const string Target = "avalonia";
    public static string Platform => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos"
        : OperatingSystem.IsLinux() ? "linux" : "unsupported";
#endif

    internal ExtensionPack(JsonElement m, IReadOnlyDictionary<string, string> pins)
    {
        Id = m.GetProperty("id").GetString();
        Name = m.GetProperty("name").GetString();
        NameEn = m.GetProperty("nameEn").GetString();
        Description = m.GetProperty("description").GetString();
        DescriptionEn = m.GetProperty("descriptionEn").GetString();
        AssemblyName = m.GetProperty("assembly").GetString();
        Version = m.GetProperty("version").GetString();
        Engine = m.GetProperty("engines").GetProperty("tipcl").GetString();
        HostApi = m.GetProperty("hostApi").GetInt32();
        Platforms = Array.AsReadOnly(m.GetProperty("platforms").EnumerateArray().Select(x => x.GetString()).ToArray());
        Capabilities = Array.AsReadOnly(m.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()).ToArray());
        EntryPoints = Array.AsReadOnly(m.GetProperty("entryPoints").GetProperty(Target)
            .EnumerateArray().Select(x => x.GetString()).ToArray());
        Sha256 = pins.TryGetValue(Id, out var pin) ? pin : "";
        if (EntryPoints.Count == 0 || !PluginManifest.IsValidId(Id) || !SemVer.IsValid(Version) || !SemVer.IsValidRange(Engine))
            throw new InvalidDataException("Invalid extension manifest: " + Id);
    }

    internal static IReadOnlyList<ExtensionPack> Catalog()
    {
        var host = typeof(ExtensionPack).Assembly;
        using var pinsFile = host.GetManifestResourceStream("TipCL.Extensions.pins.json");
        var pins = pinsFile == null ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(pinsFile);
        var catalog = new List<ExtensionPack>();
        foreach (string name in host.GetManifestResourceNames().OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!name.StartsWith("TipCL.Extensions.", StringComparison.Ordinal) ||
                !name.EndsWith("manifest.json", StringComparison.Ordinal)) continue;
            using var stream = host.GetManifestResourceStream(name);
            using var document = JsonDocument.Parse(stream);
            catalog.Add(new ExtensionPack(document.RootElement, pins));
        }
        return catalog.AsReadOnly();
    }
}

/// <summary>Exactly the bytes whose SHA-256 matched a pin in the running launcher.</summary>
internal sealed class VerifiedPack
{
    public ExtensionPack Manifest { get; }
    internal const int MaxBytes = 64 * 1024 * 1024;
    private readonly byte[] _bytes;

    private VerifiedPack(ExtensionPack manifest, byte[] bytes)
    {
        Manifest = manifest;
        _bytes = bytes;
        using var zip = Open();
        using var entry = (zip.GetEntry("manifest.json") ?? throw new InvalidDataException("Missing manifest")).Open();
        using var doc = JsonDocument.Parse(entry);
        var m = doc.RootElement;
        if (!manifest.Compatible || m.GetProperty("id").GetString() != manifest.Id ||
            m.GetProperty("version").GetString() != manifest.Version ||
            m.GetProperty("assembly").GetString() != manifest.AssemblyName ||
            m.GetProperty("hostApi").GetInt32() != manifest.HostApi ||
            m.GetProperty("target").GetString() != ExtensionPack.Target ||
            zip.GetEntry(manifest.AssemblyName + ".dll") == null)
            throw new InvalidDataException(I18nCore.Tr("扩展包与当前启动器不兼容。"));
    }

    private ZipArchive Open() => new ZipArchive(new MemoryStream(_bytes, writable: false), ZipArchiveMode.Read);

    internal static string Hash(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    internal static VerifiedPack Read(string path, IReadOnlyList<ExtensionPack> catalog, string? expectedId = null)
        => Check(ReadBounded(path), catalog, expectedId);

    internal static byte[] ReadBounded(string path)
    {
        // Bound input before allocating. Never parse an unrecognized zip, resolve a user-supplied
        // assembly path, or re-open the archive after validation (including on process restart).
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(I18nCore.Tr("扩展包不能是链接。"));
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException(I18nCore.Tr("扩展包超过 64 MiB。"));
        using var reader = new BinaryReader(stream);
        return reader.ReadBytes((int)stream.Length);
    }

    internal static VerifiedPack Check(byte[] bytes, IReadOnlyList<ExtensionPack> catalog, string? expectedId)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException(I18nCore.Tr("扩展包超过 64 MiB。"));
        string hash = Hash(bytes);
        var manifest = catalog.FirstOrDefault(x => x.Sha256 == hash && (expectedId == null || expectedId == x.Id));
        if (manifest == null)
            throw new InvalidDataException(I18nCore.Tr("校验失败。请使用与此启动器同一次构建的官方扩展包。"));
        return new VerifiedPack(manifest, bytes);
    }

    public void Save(string path) => ExtensionPackStore.WriteAtomic(path, _bytes);

    public Assembly Load()
    {
        using var zip = Open();
        using var stream = zip.GetEntry(Manifest.AssemblyName + ".dll").Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
#if NETFRAMEWORK
        var assembly = Assembly.Load(buffer.ToArray());
#else
        buffer.Position = 0;
        var assembly = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(buffer);
#endif
        if (assembly.GetName().Name != Manifest.AssemblyName) throw new InvalidDataException("Wrong extension assembly");
        foreach (string type in Manifest.EntryPoints) assembly.GetType(type, throwOnError: true);
        return assembly;
    }

    public byte[]? Asset(string relative)
    {
        if (!PluginManifest.IsSafeRelPath(relative) || relative.Contains("\\") ||
            relative.Split('/').Any(x => x.Length == 0 || x == ".")) return null;
        using var zip = Open();
        var entry = zip.GetEntry("assets/" + relative);
        if (entry == null) return null;
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
