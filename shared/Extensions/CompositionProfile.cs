#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TipCL.Core.Plugins;

// A profile is data, never code. There are no module paths, assemblies, scripts,
// credentials, grants or package sources here. Only an owner may register a provider.
internal sealed class CompositionProfile
{
    private const int MaxBytes = 128 * 1024;
    private const int MaxLayers = 32;
    private const int MaxSelections = 512;
    private static readonly Regex Name = new Regex(@"\A[a-z][a-z0-9_-]*(?:\.[a-z0-9_-]+)*\z", RegexOptions.CultureInvariant);
    private static readonly Regex Exact = new Regex(
        @"\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
        RegexOptions.CultureInvariant);
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

    internal static string Id(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 128 || !Name.IsMatch(value))
            throw new InvalidDataException("Invalid composition id.");
        return value;
    }

    internal static string Version(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 80 || !Exact.IsMatch(value) || !SemVer.IsValid(value))
            throw new InvalidDataException("An exact provider version is required.");
        return value;
    }

    internal static string Reference(string text, out string? version)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 209) throw new InvalidDataException("Invalid provider reference.");
        int split = text.IndexOf('@');
        version = split < 0 ? null : Version(text.Substring(split + 1));
        return Id(split < 0 ? text : text.Substring(0, split));
    }

    private sealed class Layer
    {
        internal readonly string Id;
        internal readonly SortedDictionary<string, string?> Select = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        internal Layer(string id) { Id = id; }
    }
    private readonly List<Layer> _layers = new List<Layer>();

    internal Dictionary<string, string> Choices()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var layer in _layers)
            foreach (var pair in layer.Select)
                if (pair.Value == null) result.Remove(pair.Key);
                else result[pair.Key] = pair.Value;
        return result;
    }

    internal CompositionProfile With(string capability, string? provider)
    {
        Id(capability);
        if (provider != null) Reference(provider, out _);
        var copy = Parse(Export());
        var top = copy._layers.LastOrDefault();
        if (top?.Id != "user") copy._layers.Add(top = new Layer("user"));
        top.Select[capability] = provider;
        return Parse(copy.Export()); // same bounds for edits and imports
    }

    private static void StrictObject(JsonElement el, params string[] keys)
    {
        if (el.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected profile object.");
        var expected = new HashSet<string>(keys, StringComparer.Ordinal);
        foreach (var p in el.EnumerateObject())
            if (!expected.Remove(p.Name)) throw new InvalidDataException("Unexpected or repeated profile field.");
        if (expected.Count != 0) throw new InvalidDataException("Missing profile field.");
    }

    internal static CompositionProfile Parse(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxBytes || Utf8.GetByteCount(json) > MaxBytes)
            throw new InvalidDataException("Invalid profile size.");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 6 });
        var root = doc.RootElement;
        StrictObject(root, "schema", "layers");
        var schema = root.GetProperty("schema");
        var layers = root.GetProperty("layers");
        if (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out int n) || n != 1 ||
            layers.ValueKind != JsonValueKind.Array || layers.GetArrayLength() > MaxLayers)
            throw new InvalidDataException("Unsupported composition schema or layer count.");
        var result = new CompositionProfile();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (var item in layers.EnumerateArray())
        {
            StrictObject(item, "id", "select");
            var key = item.GetProperty("id");
            var select = item.GetProperty("select");
            if (key.ValueKind != JsonValueKind.String || select.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Invalid composition layer.");
            var layer = new Layer(Id(key.GetString()!));
            if (!ids.Add(layer.Id) || (layer.Id == "user" && ids.Count != layers.GetArrayLength()))
                throw new InvalidDataException("Duplicate layer or non-final user layer.");
            foreach (var p in select.EnumerateObject())
            {
                var cap = Id(p.Name);
                if (++count > MaxSelections || layer.Select.ContainsKey(cap) ||
                    (p.Value.ValueKind != JsonValueKind.Null && p.Value.ValueKind != JsonValueKind.String))
                    throw new InvalidDataException("Invalid or repeated provider selection.");
                var provider = p.Value.GetString();
                if (provider != null) Reference(provider, out _);
                layer.Select.Add(cap, provider);
            }
            result._layers.Add(layer);
        }
        return result;
    }

    internal string Export() => JsonSerializer.Serialize(new
    {
        schema = 1,
        layers = _layers.Select(x => new { id = x.Id, select = x.Select }).ToArray()
    });

    internal static string? Read(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked composition profiles are not allowed.");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > MaxBytes) throw new InvalidDataException("Profile too large.");
            var bytes = new byte[(int)file.Length];
            for (int i = 0; i < bytes.Length;)
            {
                int n = file.Read(bytes, i, bytes.Length - i);
                if (n == 0) throw new IOException("Composition profile changed while reading.");
                i += n;
            }
            if (file.ReadByte() != -1) throw new IOException("Composition profile changed while reading.");
            return Utf8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal static string Save(string path, string? previous, string next)
    {
        var bytes = Utf8.GetBytes(next);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Profile too large.");
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        // The CLI and desktop can edit the same profile. A stale client must not
        // overwrite a successful change or a damaged file behind the user's back.
        using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (Read(path) != previous) throw new IOException("The composition profile changed. Reload first.");
        var temp = Path.Combine(dir, ".composition-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(bytes, 0, bytes.Length);
                output.Flush(true);
            }
            if (previous == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
            return next;
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
