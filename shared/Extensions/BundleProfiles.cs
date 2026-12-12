#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TipCL.Core.Plugins;

/// <summary>
/// The launcher ships inert, host-specific profile resources. No extension archive, URL,
/// assembly path, installation state or community permission is read from a preset.
/// </summary>
internal static class BundleProfiles
{
    private static readonly string[] Names = { "default", "minimal", "replacement" };
    private static readonly Lazy<Bundle[]> Shipped = new Lazy<Bundle[]>(ReadShipped);
    internal static IReadOnlyList<Bundle> All => Array.AsReadOnly(Shipped.Value);

    internal sealed class Bundle
    {
        internal string Id { get; }
        internal string Json { get; }
        internal string Sha256 { get; }
        internal IReadOnlyDictionary<string, string> Choices { get; }

        internal Bundle(string id, byte[] bytes, string sha256)
        {
            if (!string.Equals(VerifiedPack.Hash(bytes), sha256, StringComparison.Ordinal))
                throw new InvalidDataException("Composition bundle checksum mismatch.");
            Id = id;
            Json = new UTF8Encoding(false, true).GetString(bytes);
            Sha256 = sha256;
            Choices = CompositionProfile.Parse(Json).Choices();
            if (Choices.Values.Any(v => !v.StartsWith("tipcl.", StringComparison.Ordinal) || !v.Contains("@")))
                throw new InvalidDataException("Unpinned built-in provider.");
        }

        internal bool Matches(IReadOnlyDictionary<string, string> selected)
            => Choices.All(p => selected.TryGetValue(p.Key, out string? value) && value == p.Value);
    }

    private static byte[] Resource(string name)
    {
        using var input = typeof(BundleProfiles).Assembly.GetManifestResourceStream("TipCL.Composition." + name + ".json")
            ?? throw new InvalidDataException("Missing embedded composition bundle.");
        using var reader = new BinaryReader(input);
        var bytes = reader.ReadBytes(128 * 1024 + 1);
        if (bytes.Length > 128 * 1024) throw new InvalidDataException("Oversized composition bundle.");
        return bytes;
    }

    private static Bundle[] ReadShipped()
    {
        using var doc = JsonDocument.Parse(Resource("lock"));
        var root = doc.RootElement;
        var hashes = root.GetProperty("profiles");
        if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("target").GetString() != ExtensionPack.Target ||
            !root.GetProperty("platforms").EnumerateArray().Any(x => x.GetString() == ExtensionPack.Platform) ||
            hashes.EnumerateObject().Count() != Names.Length)
            throw new InvalidDataException("Incompatible composition bundle catalog.");
        var bundles = Names.Select(id => new Bundle(id, Resource(id), hashes.GetProperty(id).GetString()!)).ToArray();
        var keys = bundles[0].Choices.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        if (keys.Length == 0 || bundles.Any(b => !keys.SequenceEqual(b.Choices.Keys.OrderBy(x => x, StringComparer.Ordinal))))
            throw new InvalidDataException("Incomplete composition bundle.");
        return bundles;
    }

    internal static Bundle Get(string id) =>
        All.SingleOrDefault(p => p.Id == id) ?? throw new ArgumentException("Unknown composition bundle.");

    // Compare effective selections, not a stale preset name. A later manual edit or a
    // temporarily missing provider must never be displayed as an intact shipped preset.
    internal static string Active(CompositionHost host)
    {
        if (host.SafeMode) return "safe";
        if (host.Pending.Count > 0) return "pending";
        var selected = host.Describe().Where(x => x.Selected)
            .ToDictionary(x => x.Capability, x => x.Provider + "@" + x.Version, StringComparer.Ordinal);
        return All.FirstOrDefault(x => x.Matches(selected))?.Id ?? "custom";
    }

    internal static void Apply(CompositionHost host, string id)
    {
        if (host.SafeMode) throw new InvalidOperationException("Composition is read-only in safe mode.");
        host.ApplyJson(Get(id).Json);
    }

    // Pre-composition clients had no provider bindings. Seed a baseline only when
    // explicitly requested. In particular, ui_prefs.simple_layout is NOT a route
    // selection, and community_source is a mirror, not a project search provider.
    internal static bool Migrate(CompositionHost host)
    {
        if (host.SafeMode) throw new InvalidOperationException("Composition is read-only in safe mode.");
        if (host.HasProfile) return false;
        Apply(host, "default");
        return true;
    }

    internal static void Import(CompositionHost host, string file)
    {
        if (host.SafeMode) throw new InvalidOperationException("Composition is read-only in safe mode.");
        if (!string.Equals(Path.GetExtension(file), ".json", StringComparison.OrdinalIgnoreCase)
            || file.StartsWith(@"\\", StringComparison.Ordinal) || file.StartsWith("//", StringComparison.Ordinal)
            || file.Contains("://") || (Path.DirectorySeparatorChar == '\\' && file.IndexOf(':', 2) >= 0))
            throw new InvalidDataException("Expected a local JSON profile.");
        string path = Path.GetFullPath(file);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            new FileInfo(path).Length == 0)
            throw new InvalidDataException("Expected a regular JSON file.");
        // Reuse the bounded, strict UTF-8 reader, schema checks and atomic graph transaction.
        host.ApplyJson(CompositionProfile.Read(path) ?? throw new FileNotFoundException());
    }
}
