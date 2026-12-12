using System;
using System.Collections.Generic;
using System.IO;

namespace TipCL.Core.Launcher.Rollback;

/// <summary>完整世界快照的文件边界。运行锁和时光机自身的身份/日志不属于世界恢复内容。</summary>
public static class SnapshotCoverage
{
    public const int FullFormat = 3;

    public static bool IsPersistentPath(string? relative)
    {
        string rel = (relative ?? "").Replace('\\', '/');
        if (rel.Length == 0 || rel.StartsWith("/", StringComparison.Ordinal) || rel.IndexOf(':') >= 0) return false;
        string[] parts = rel.Split('/');
        foreach (string part in parts)
        {
            if (part.Length == 0 || part == "." || part == ".." || part.EndsWith(".", StringComparison.Ordinal)
                || part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        }
        return !parts[0].Equals("tipcl", StringComparison.OrdinalIgnoreCase)
            && !parts[0].Equals("session.lock", StringComparison.OrdinalIgnoreCase);
    }

    public static string? Resolve(string root, string? relative)
    {
        if (!IsPersistentPath(relative)) return null;
        try
        {
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string path = fullRoot;
            foreach (string part in relative!.Replace('\\', '/').Split('/'))
            {
                path = Path.Combine(path, part);
                if ((File.Exists(path) || Directory.Exists(path))
                    && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            }
            string full = Path.GetFullPath(path);
            StringComparison comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return full.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison) ? full : null;
        }
        catch (Exception) { return null; }
    }

    public static List<string> Enumerate(string world)
    {
        List<string> files = new List<string>();
        Visit(world, "", files);
        files.Sort(StringComparer.Ordinal);
        return files;
    }

    private static void Visit(string world, string sub, List<string> files)
    {
        string dir = sub.Length == 0 ? world : Path.Combine(world, sub.Replace('/', Path.DirectorySeparatorChar));
        foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
        {
            string rel = (sub.Length == 0 ? "" : sub + "/") + Path.GetFileName(entry);
            if (rel.Equals("tipcl", StringComparison.OrdinalIgnoreCase) || rel.Equals("session.lock", StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsPersistentPath(rel)) throw new IOException(I18nCore.Tr("世界含不支持的路径，无法建立完整快照：{path}").Replace("{path}", rel));
            FileAttributes attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(I18nCore.Tr("快照包含链接，不能保证完整恢复：{path}").Replace("{path}", rel));
            if ((attributes & FileAttributes.Directory) != 0) Visit(world, rel, files);
            else files.Add(rel);
        }
    }
}
