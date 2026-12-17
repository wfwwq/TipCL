// Shared safety primitives for save operations (net48 / net8).
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TipCL.Core.Launcher.Rollback;

namespace TipCL.Core.Launcher;

internal static class SaveSafety
{
    internal static StringComparison PathComparison => Environment.OSVersion.Platform == PlatformID.Win32NT
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // A saves directory may itself be a launcher-created junction. World children and
    // files inside them must not be links: recursive copy/delete must never escape it.
    internal static string Child(string parent, string name, bool checkLink = true)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || name.StartsWith(".", StringComparison.Ordinal)
            || name.EndsWith(".", StringComparison.Ordinal) || name.Trim() != name
            || name.Any(c => c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0)
            || Path.IsPathRooted(name)) throw new SaveError("非法存档或备份名: " + name);
        string stem = name.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new SaveError("非法存档或备份名: " + name);
        string full = Path.GetFullPath(Path.Combine(parent, name));
        if (checkLink) RejectLink(full);
        return full;
    }

    internal static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("存档操作不允许符号链接或目录联接: " + path);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal static List<string> Files(string root, Action<string>? visitDirectory = null)
    {
        RejectLink(root);
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
            {
                RejectLink(entry);
                if (Directory.Exists(entry))
                {
                    visitDirectory?.Invoke(entry);
                    pending.Push(entry);
                }
                else files.Add(entry);
            }
        }
        return files;
    }

    // Lightweight change detection, not a content hash. Exclude live process markers.
    internal static (string Path, long Length, DateTime Changed)[] WorldFiles(string root, Action<string>? visitDirectory = null) =>
        Files(root, visitDirectory)
            .Where(path => !Transient(path.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path =>
            {
                var file = new FileInfo(path);
                return (path, file.Length, file.LastWriteTimeUtc);
            }).ToArray();

    internal static bool Inside(string root, string path)
    {
        string a = WorldLocks.Key(root), b = WorldLocks.Key(path);
        return string.Equals(a, b, PathComparison) || b.StartsWith(a + Path.DirectorySeparatorChar, PathComparison);
    }

    internal static IDisposable Lock(string purpose, params string[] paths)
    {
        var handles = new List<IDisposable>();
        try
        {
            foreach (string path in paths.Select(WorldLocks.Key).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                handles.Add(WorldLocks.Acquire(path, purpose, SaveManager.BusyTimeout));
            return WorldLocks.Combine(handles);
        }
        catch
        {
            for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
            throw;
        }
    }

    internal static bool Transient(string relative)
    {
        string p = relative.Replace('\\', '/');
        return string.Equals(p, "session.lock", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "tipcl/tm.lock", StringComparison.OrdinalIgnoreCase)
            || string.Equals(p, "tipcl/tm.busy", StringComparison.OrdinalIgnoreCase);
    }

    internal static string EntryName(ZipArchiveEntry entry)
    {
        string name = entry.FullName.Replace('\\', '/');
        if (name.Length > 4096) throw new InvalidDataException("压缩包内路径过长");
        string[] parts = name.TrimEnd('/').Split('/');
        int mode = (entry.ExternalAttributes >> 16) & 0xF000;
        if (name.Length == 0 || name.StartsWith("/", StringComparison.Ordinal) || (mode != 0 && mode != 0x8000 && mode != 0x4000)
            || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0
            || parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.EndsWith(".", StringComparison.Ordinal)
                || p.Trim() != p || p.Any(c => c < 32 || "<>:\"\\|?*".IndexOf(c) >= 0)))
            throw new InvalidDataException("压缩包包含非法路径: " + entry.FullName);
        foreach (string part in parts)
        {
            // Archive directories such as .minecraft are allowed; traversal is not.
            string check = part.StartsWith(".", StringComparison.Ordinal) ? "x" + part : part;
            try { Child(Path.GetTempPath(), check, checkLink: false); }
            catch (SaveError ex) { throw new InvalidDataException("压缩包包含非法路径: " + entry.FullName, ex); }
        }
        return name;
    }

    internal static void ValidateArchive(ZipArchive archive)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const long MaximumBytes = 128L * 1024 * 1024 * 1024;
        if (archive.Entries.Count > 250000) throw new InvalidDataException("存档内文件过多");
        long total = 0;
        foreach (ZipArchiveEntry e in archive.Entries)
        {
            if (e.Length < 0 || e.Length > MaximumBytes - total) throw new InvalidDataException("存档解压后过大");
            total += e.Length;
            string name = EntryName(e), path = name.TrimEnd('/');
            bool directory = name.EndsWith("/", StringComparison.Ordinal);
            if (files.Contains(path) || (!directory && dirs.Contains(path)) || (!directory && !files.Add(path)))
                throw new InvalidDataException("压缩包包含重复或冲突路径: " + name);
            if (directory) dirs.Add(path);
            for (int i = path.LastIndexOf('/'); i >= 0; i = path.LastIndexOf('/', i - 1))
            {
                string parent = path.Substring(0, i);
                if (files.Contains(parent)) throw new InvalidDataException("压缩包包含冲突路径: " + name);
                dirs.Add(parent);
                if (i == 0) break;
            }
        }
    }

    // Do not trust a ZIP entry's declared size alone (especially on .NET Framework).
    internal static void CopyExactly(Stream input, Stream output, long remaining, byte[] buffer, Func<bool>? cancel = null)
    {
        while (true)
        {
            if (cancel?.Invoke() == true) throw new TaskCancelled();
            int read = input.Read(buffer, 0, buffer.Length);
            if (read > remaining || (read == 0 && remaining != 0)) throw new InvalidDataException("存档文件大小与声明不符");
            if (read == 0) return;
            output.Write(buffer, 0, read);
            remaining -= read;
        }
    }

    internal static void WriteDurable(string path, byte[] bytes)
    {
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
    }

    internal static void Publish(string temporary, string target)
    {
        if (File.Exists(target)) File.Replace(temporary, target, null);
        else File.Move(temporary, target);
    }
}
