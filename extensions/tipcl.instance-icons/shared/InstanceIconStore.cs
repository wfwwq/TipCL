using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;

namespace TipCL.Extensions;

/// <summary>Managed instances carry an opaque ID, never a selected path or image. It follows
/// directory renames even while the pack is disabled. External links already have an ID and
/// remain entirely read-only. Only fixed-size, checksummed pixels live in launcher data.</summary>
internal sealed class InstanceIconStore
{
    internal const int Side = 96;
    internal const int PixelBytes = Side * Side * 4;
    internal const string MarkerName = ".tipcl-instance-icon-id";
    private const string Magic = "tipcl-icon:1:";
    private static readonly object Gate = new object();
    private readonly string _root;
    private readonly string _directory;
    private readonly Guid? _external;
    private readonly string _storage;
    private string Marker => Path.Combine(_directory, MarkerName);

    private InstanceIconStore(string root, string directory, Guid? external)
    {
        _root = root;
        _directory = directory;
        _external = external;
        _storage = Path.Combine(Utils.ROOT, "instance-icons");
    }

    internal static InstanceIconStore For(string name, string displayedPath)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." ||
            name.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 || !Path.IsPathRooted(displayedPath))
            throw new InvalidDataException();
        var instance = new Instance(name);
        if (instance.name != name || !Same(instance.path, displayedPath)) throw new InvalidDataException();
        string root = Path.GetFullPath(Instances.RootDir());
#if !NETFRAMEWORK
        if (instance.IsExternal)
        {
            if (!Guid.TryParseExact(instance.ExternalId, "N", out var id) || id == Guid.Empty)
                throw new InvalidDataException();
            return new InstanceIconStore(root, instance.path, id);
        }
#endif
        string expected = instance.is_root ? root : Path.Combine(root, name);
        if (!Same(expected, instance.path)) throw new InvalidDataException();
        CheckLocal(expected);
        if (!instance.is_root)
        {
            string meta = Path.Combine(expected, ".instance.json");
            CheckLocal(meta);
            if (!File.Exists(meta)) throw new InvalidDataException();
        }
        return new InstanceIconStore(root, expected, null);
    }

    private static bool Same(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // Reject shell/URL, device, UNC, relative and NTFS stream paths; cover reparse points
    // in both existing leaves and parents before reading or atomically replacing a file.
    internal static void CheckLocal(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
            (Path.DirectorySeparatorChar == '\\' && (path.Length < 3 || path[1] != ':' ||
                path[2] != '\\' && path[2] != '/' || path.IndexOf(':', 2) >= 0)))
            throw new InvalidDataException();
        if (path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }).Any(part => part == ".."))
            throw new InvalidDataException();
        string? current = Path.GetFullPath(path);
        while (!string.IsNullOrEmpty(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
#if !NETFRAMEWORK
                    // Standard macOS roots are aliases to /private; do not reject TMPDIR.
                    if (OperatingSystem.IsMacOS() && (current == "/tmp" || current == "/var") &&
                        Directory.ResolveLinkTarget(current, true)?.FullName == "/private" + current)
                        break;
#endif
                    throw new InvalidDataException();
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            current = Path.GetDirectoryName(current);
        }
    }

    internal static byte[] ReadBounded(string file, int limit, bool exact = false)
    {
        CheckLocal(file);
        // Refuse empty files and special files such as FIFOs before a potentially blocking open.
        long advertised = new FileInfo(file).Length;
        if (advertised < 1 || advertised > limit || exact && advertised != limit) throw new InvalidDataException();
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long length = stream.Length;
        if (length < 1 || length > limit || exact && length != limit) throw new InvalidDataException();
        var bytes = new byte[(int)length];
        int pos = 0;
        while (pos < bytes.Length)
        {
            int n = stream.Read(bytes, pos, bytes.Length - pos);
            if (n <= 0) throw new InvalidDataException();
            pos += n;
        }
        if (stream.ReadByte() != -1) throw new InvalidDataException();
        return bytes;
    }

    private static Guid? ReadMarker(string file)
    {
        CheckLocal(file);
        if (!File.Exists(file)) return null;
        string text = Encoding.ASCII.GetString(ReadBounded(file, Magic.Length + 32, true));
        if (!text.StartsWith(Magic, StringComparison.Ordinal) ||
            !Guid.TryParseExact(text.Substring(Magic.Length), "N", out Guid id) || id == Guid.Empty)
            throw new InvalidDataException();
        return id;
    }

    private string Blob(Guid id)
    {
        string file = Path.Combine(_storage, (_external.HasValue ? "e-" : "m-") + id.ToString("N") + ".icon");
        CheckLocal(file);
        return file;
    }

    private static byte[] Digest(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(bytes, 0, PixelBytes);
    }

    internal byte[]? Read()
    {
        Guid? id = _external ?? ReadMarker(Marker);
        if (!id.HasValue) return null;
        string path = Blob(id.Value);
        if (!File.Exists(path)) return null;
        byte[] bytes = ReadBounded(path, PixelBytes + 32, true);
        if (!Digest(bytes).SequenceEqual(bytes.Skip(PixelBytes))) return null;
        Array.Resize(ref bytes, PixelBytes);
        return bytes;
    }

    // A copied managed directory can have a duplicate marker. Split it only on edit;
    // don't replace or remove another library row's image. Never traverse sibling links.
    private bool Shared(Guid id)
    {
        if (_external.HasValue) return false;
        foreach (string dir in Directory.EnumerateDirectories(_root).Prepend(_root))
        {
            if (Same(dir, _directory) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            string other = Path.Combine(dir, MarkerName);
            if (!File.Exists(other)) continue;
            try { if (ReadMarker(other) == id) return true; }
            catch (InvalidDataException) { continue; }
        }
        return false;
    }

    internal void Write(byte[] pixels)
    {
        if (pixels.Length != PixelBytes) throw new InvalidDataException();
        lock (Gate)
        {
            if (!_external.HasValue && !Same(_directory, _root) &&
                !File.Exists(Path.Combine(_directory, ".instance.json"))) throw new InvalidDataException();
            Guid? before = _external ?? ReadMarker(Marker);
            Guid id = before.HasValue && !Shared(before.Value) ? before.Value : Guid.NewGuid();
            var bytes = new byte[PixelBytes + 32];
            pixels.CopyTo(bytes, 0);
            Digest(bytes).CopyTo(bytes, PixelBytes);
            string file = Blob(id);
            ExtensionPackStore.WriteAtomic(file, bytes);
            if (id == before) return;
            try
            {
                CheckLocal(Marker);
                ExtensionPackStore.WriteAtomic(Marker, Encoding.ASCII.GetBytes(Magic + id.ToString("N")));
            }
            catch
            {
                File.Delete(file);
                throw;
            }
        }
    }

    internal void Reset()
    {
        lock (Gate)
        {
            Guid? id = _external ?? ReadMarker(Marker);
            if (!id.HasValue) return;
            if (Shared(id.Value)) File.Delete(Marker);
            else File.Delete(Blob(id.Value));
        }
    }
}
