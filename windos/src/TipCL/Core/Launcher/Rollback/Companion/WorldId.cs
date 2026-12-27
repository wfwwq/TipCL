// 世界的稳定 id：<世界>/tipcl/world-id。
// 时间线按 world-id 存，世界改名不丢；世界被整份复制到另一处时，给复制品换新 id，
// 以免两份世界的日志/时间线在同一个 id 上分叉。冲突说明写在 tipcl/world-id.conflict。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback.Companion;

public sealed class WorldIdConflict
{
    public string WorldDir = "";
    public string OldId = "";
    public string NewId = "";
    public string KeptPath = "";
    public string ConflictFile = "";
}

public static class WorldId
{
    public const string RelativePath = "tipcl/world-id";
    public const string ConflictName = "world-id.conflict";

    public static string FilePath(string worldDir) => Path.Combine(worldDir ?? "", "tipcl", "world-id");
    public static string ConflictPath(string worldDir) => Path.Combine(worldDir ?? "", "tipcl", ConflictName);

    /// <summary>全局登记表：world-id → 最近一次见到的世界路径。用来跨实例发现复制品。</summary>
    public static string RegistryPath => Path.Combine(Utils.ResolveRoot(), "timemachine", "world-ids.json");

    public static bool IsValid(string? id)
        => !string.IsNullOrWhiteSpace(id) && Guid.TryParse(id.Trim(), out _);

    /// <summary>读 world-id；没有 / 损坏返回 null（不创建文件）。</summary>
    public static string? TryRead(string worldDir)
    {
        try
        {
            string path = FilePath(worldDir);
            // Older versions staged at this fixed path. A read-only preview may use a
            // complete interrupted identity, but must not publish or remove the file.
            if (!File.Exists(path)) path += ".tmp";
            if (!File.Exists(path) || new FileInfo(path).Length > 1024) return null;
            string text = File.ReadAllText(path).Trim();
            return IsValid(text) ? text.ToLowerInvariant() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>读；没有就生成并写盘。世界目录不存在时只返回新 id，不写。</summary>
    public static string Ensure(string worldDir) => Ensure(worldDir, RegistryPath);

    /// <summary>同上，但用指定的登记表文件（测试用，避免并行用例共享全局状态）。</summary>
    public static string Ensure(string worldDir, string registryPath)
    {
        string? existing = TryRead(worldDir);
        if (existing != null)
        {
            if (!File.Exists(FilePath(worldDir)))
            {
                // Never replace an identity a different session published in the meantime.
                Publish(worldDir, existing, replace: false);
                existing = TryRead(worldDir) ?? existing;
            }
            // 先查复制品（登记表里同一个 id 是否属于另一个仍然存在的路径），再登记。
            WorldIdConflict? conflict = ResolveConflict(worldDir, registryPath);
            return conflict?.NewId ?? existing;
        }
        string id = Guid.NewGuid().ToString("D");
        if (string.IsNullOrWhiteSpace(worldDir) || !Directory.Exists(worldDir)) return id;
        if (!Write(worldDir, id)) return id;
        Register(id, worldDir, registryPath);
        return id;
    }

    /// <summary>写 world-id（覆盖）。返回是否写成功。</summary>
    public static bool Write(string worldDir, string id) => Publish(worldDir, id, replace: true);

    private static bool Publish(string worldDir, string id, bool replace)
    {
        if (!IsValid(id)) return false;
        string? owned = null;
        try
        {
            string path = FilePath(worldDir);
            string dir = Directory.CreateDirectory(Path.GetDirectoryName(path)!).FullName;
            owned = Utils.MkStemp("world-id.", ".tmp", dir);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(id.Trim().ToLowerInvariant() + "\n");
            using (var file = new FileStream(owned, FileMode.Truncate, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes, 0, bytes.Length);
                file.Flush(true);
            }
            if (replace) Files.MoveOverwrite(owned, path);
            else File.Move(owned, path);
            return true;
        }
        catch (Exception) { return false; }
        finally { try { if (owned != null && File.Exists(owned)) File.Delete(owned); } catch (IOException) { } }
    }

    /// <summary>
    /// 检查并解决「同一个 world-id 出现在两个路径」：保留先登记且仍存在的路径，
    /// 给当前世界换新 id 并写 <c>world-id.conflict</c>。
    /// </summary>
    public static WorldIdConflict? ResolveConflict(string worldDir) => ResolveConflict(worldDir, RegistryPath);

    public static WorldIdConflict? ResolveConflict(string worldDir, string registryPath)
    {
        string? id = TryRead(worldDir);
        if (id == null) return null;
        PyDict registry = LoadRegistry(registryPath) ?? new PyDict();
        string normalized = NormalizePath(worldDir);
        bool registeredHere = false;
        foreach (string key in registry.Keys)
        {
            if (!string.Equals(key, id, StringComparison.OrdinalIgnoreCase)) continue;
            if (registry[key] is not PyDict entry) continue;
            string keptPath = Py.Str(Py.Or(entry.Get("path"), ""));
            if (keptPath.Length == 0) continue;
            if (PathsEqual(keptPath, normalized))
            {
                registeredHere = true;
                break;
            }
            if (!Directory.Exists(keptPath) || !string.Equals(TryRead(keptPath), id, StringComparison.OrdinalIgnoreCase)) continue;

            // A mods-only instance exposes the same saves through a directory junction.
            if (string.Equals(VersionSettings.FinalDirectory(keptPath), VersionSettings.FinalDirectory(worldDir), StringComparison.Ordinal))
                return null;

            string newId = Guid.NewGuid().ToString("D");
            if (!Write(worldDir, newId) || TryRead(worldDir) != newId)
                throw new IOException("无法为新存档保存独立世界身份");
            string conflictPath = ConflictPath(worldDir);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(conflictPath)!);
                File.WriteAllText(conflictPath,
                    "world-id 冲突\r\n"
                    + "原 id: " + id + "\r\n"
                    + "保留路径: " + keptPath + "\r\n"
                    + "本路径: " + normalized + "\r\n"
                    + "新 id: " + newId + "\r\n"
                    + "时间: " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) + "\r\n"
                    + "原因: 检测到同一 world-id 出现在两个路径（世界被整份复制过）。\r\n"
                    + "本世界已改用新 id，旧路径的日志与时间线不受影响。\r\n");
            }
            catch (Exception)
            {
            }
            Register(newId, worldDir, registryPath);
            return new WorldIdConflict
            {
                WorldDir = normalized,
                OldId = id,
                NewId = newId,
                KeptPath = keptPath,
                ConflictFile = conflictPath,
            };
        }
        // With no live owner the first clicked sibling is not evidence of ownership.
        // Let the user recover the registry without writing either world's history.
        var parent = Directory.GetParent(normalized);
        if (!registeredHere && parent != null && string.Equals(parent.Name, "saves", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var sibling in Directory.EnumerateDirectories(parent.FullName))
            {
                if (PathsEqual(sibling, normalized) || !string.Equals(TryRead(sibling), id, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.Equals(VersionSettings.FinalDirectory(sibling), VersionSettings.FinalDirectory(normalized), StringComparison.Ordinal))
                    throw new IOException("无法确认重复存档的世界身份，未写入时间线");
            }
        }
        Register(id, worldDir, registryPath);
        return null;
    }

    // A rename moves the original identity, not a copy. Never take the registration
    // away from some third world that already owns this ID.
    internal static void Moved(string previous, string current)
    {
        string? id = TryRead(current);
        if (id == null) return;
        var registry = LoadRegistry(RegistryPath);
        if (registry?.Get(id) is PyDict entry && PathsEqual(Py.Str(entry.Get("path")), previous))
            Register(id, current, RegistryPath);
    }

    /// <summary>给一批世界登记 / 解决冲突；返回实际改过 id 的复制品。</summary>
    public static List<WorldIdConflict> ResolveConflicts(IEnumerable<string> worldDirs)
    {
        List<WorldIdConflict> conflicts = new List<WorldIdConflict>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in worldDirs ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            if (!seen.Add(NormalizePath(dir))) continue;
            try
            {
                WorldIdConflict? conflict = ResolveConflict(dir);
                if (conflict != null) conflicts.Add(conflict);
            }
            catch (Exception)
            {
            }
        }
        return conflicts;
    }

    // —— 登记表 ——

    private static PyDict? LoadRegistry(string path) => ReadRegistryFile(path)?.Get("ids") as PyDict;

    private static PyDict? ReadRegistryFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) return null;
            return Utils.ReadJson(path) is PyDict root && root.Get("ids") is PyDict ? root : null;
        }
        catch (FileNotFoundException) { return PyDict.Of("ids", new PyDict()); }
        catch (DirectoryNotFoundException) { return PyDict.Of("ids", new PyDict()); }
        catch (Exception) { return null; }
    }

    private static void Register(string id, string worldDir, string registryPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(worldDir) || !Directory.Exists(worldDir)) return;
            lock (Utils.JsonFileLock(registryPath))
            {
                // Only a genuinely missing registry is empty. Keep unreadable, corrupt or
                // unfamiliar records available for recovery, including any future fields.
                var root = ReadRegistryFile(registryPath);
                if (!(root?.Get("ids") is PyDict ids)) return;
                ids[id.ToLowerInvariant()] = PyDict.Of(
                    "path", NormalizePath(worldDir),
                    "name", Path.GetFileName(worldDir),
                    "seen", (long)Py.Time());
                Utils.WriteJson(registryPath, root);
            }
        }
        catch (Exception)
        {
            // 登记失败不影响游戏启动与世界 id 本身。
        }
    }

    private static string NormalizePath(string path)
    {
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception) { return path ?? ""; }
    }

    private static bool PathsEqual(string a, string b)
        => string.Equals(NormalizePath(a), NormalizePath(b),
            Utils.IS_WINDOWS ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
