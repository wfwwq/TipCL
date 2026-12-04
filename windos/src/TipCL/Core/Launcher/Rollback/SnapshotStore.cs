// 快照仓库（§6）：内容寻址存放 region 文件，只复制变化过的文件。
// 布局：<实例>/backups/timemachine/<world-id>/（老数据在 <世界名>/，只读兼容）
//   objects/<sha 前两位>/<sha>.mca   内容块
//   sessions/<会话 id>.json          该会话的基线清单（相对路径 → sha256 + size + mtime）
//   states.idx                       方块状态 intern 表（时间线里存 id，必须跨进程稳定）
// 迁移规则：世界有 tipcl/world-id 后，新快照/时间线写 world-id 目录；
// 老的世界名目录继续被读取（清单、objects、timeline.json），第一次落到新目录时沿用老 states.idx。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace TipCL.Core.Launcher.Rollback;

public sealed class SnapshotFile
{
    public string Sha = "";
    public long Size;
    public long MTime;
}

public sealed class SnapshotManifest
{
    public string Id = "";
    public string WorldName = "";
    public string WorldPath = "";
    public string GameVersion = "";
    public int DataVersion;
    public long CreatedAt;

    /// <summary>
    /// 清单格式版本。0 = 旧版（只有 level.dat + region/*.mca），1 = 26.3 的实体与玩家数据也进快照。
    /// 旧快照缺文件时按空集处理，不拿新代码去猜「会话前没有实体/玩家数据」。
    /// </summary>
    public int FormatVersion;

    /// <summary>世界目录内的相对路径（正斜杠）→ 文件指纹。含 level.dat、各维度 region|entities/*.mca、playerdata|advancements|stats/*。</summary>
    public Dictionary<string, SnapshotFile> Files = new Dictionary<string, SnapshotFile>(StringComparer.Ordinal);

    public PyDict ToJson()
    {
        PyDict files = new PyDict();
        foreach (KeyValuePair<string, SnapshotFile> kv in Files)
        {
            files[kv.Key] = PyDict.Of("sha", kv.Value.Sha, "size", kv.Value.Size, "mtime", kv.Value.MTime);
        }
        return PyDict.Of(
            "id", Id,
            "world", WorldName,
            "world_path", WorldPath,
            "game_version", GameVersion,
            "data_version", (long)DataVersion,
            "created_at", CreatedAt,
            "format", (long)FormatVersion,
            "files", files);
    }

    public static SnapshotManifest FromJson(PyDict d)
    {
        SnapshotManifest m = new SnapshotManifest
        {
            Id = Py.Str(Py.Or(d.Get("id"), "")),
            WorldName = Py.Str(Py.Or(d.Get("world"), "")),
            WorldPath = Py.Str(Py.Or(d.Get("world_path"), "")),
            GameVersion = Py.Str(Py.Or(d.Get("game_version"), "")),
            DataVersion = (int)Py.Int(Py.Or(d.Get("data_version"), 0L)),
            CreatedAt = Py.Int(Py.Or(d.Get("created_at"), 0L)),
            FormatVersion = (int)Py.Int(Py.Or(d.Get("format"), 0L)),
        };
        if (d.Get("files") is PyDict files)
        {
            foreach (string key in files.Keys)
            {
                if (files[key] is not PyDict f) continue;
                m.Files[key] = new SnapshotFile
                {
                    Sha = Py.Str(Py.Or(f.Get("sha"), "")),
                    Size = Py.Int(Py.Or(f.Get("size"), 0L)),
                    MTime = Py.Int(Py.Or(f.Get("mtime"), 0L)),
                };
            }
        }
        return m;
    }
}

public sealed class SnapshotStore
{
    public string Root { get; }
    public string ObjectsDir => Path.Combine(Root, "objects");
    public string SessionsDir => Path.Combine(Root, "sessions");
    public string ChangesDir => Path.Combine(Root, "changes");
    public string StatesPath => Path.Combine(Root, "states.idx");
    public string WorldName { get; }
    public string WorldPath { get; }

    /// <summary>世界稳定 id（没有就是空串：这时仍按世界名存，和旧版完全一致）。</summary>
    public string WorldId { get; }

    /// <summary>老的按世界名目录；新数据写 world-id 目录时，这里提供只读回退。</summary>
    public string? LegacyRoot { get; }

    public SnapshotStore(string instanceDir, string worldName, string worldPath)
    {
        WorldName = worldName;
        WorldPath = worldPath;
        WorldId = Companion.WorldId.TryRead(worldPath) ?? "";
        string legacy = Path.Combine(instanceDir, "backups", "timemachine", SafeName(worldName));
        if (WorldId.Length > 0)
        {
            Root = Path.Combine(instanceDir, "backups", "timemachine", SafeName(WorldId));
            LegacyRoot = string.Equals(SafeName(WorldId), SafeName(worldName), StringComparison.OrdinalIgnoreCase) ? null : legacy;
        }
        else
        {
            Root = legacy;
            LegacyRoot = null;
        }
        Directory.CreateDirectory(ObjectsDir);
        Directory.CreateDirectory(SessionsDir);
        Directory.CreateDirectory(ChangesDir);
        MigrateStates();
    }

    /// <summary>首次落到 world-id 目录时，沿用老 states.idx（方块状态 id 跨进程、跨版本必须稳定）。</summary>
    private void MigrateStates()
    {
        try
        {
            if (LegacyRoot == null || File.Exists(StatesPath)) return;
            string old = Path.Combine(LegacyRoot, "states.idx");
            if (File.Exists(old)) File.Copy(old, StatesPath, overwrite: false);
        }
        catch (Exception)
        {
        }
    }

    private static string SafeName(string name)
    {
        char[] bad = Path.GetInvalidFileNameChars();
        System.Text.StringBuilder sb = new System.Text.StringBuilder(name.Length);
        foreach (char c in name) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
        string s = sb.ToString().Trim();
        return s.Length == 0 ? "world" : s;
    }

    public string ObjectPath(string sha) => ObjectPathAt(ObjectsDir, sha);

    private static string ObjectPathAt(string objectsDir, string sha)
    {
        if (string.IsNullOrEmpty(sha) || sha.Length < 2) return Path.Combine(objectsDir, "invalid");
        return Path.Combine(objectsDir, sha.Substring(0, 2), sha + ".mca");
    }

    /// <summary>读路径：新目录优先，没有再回退老的世界名目录。</summary>
    public string ResolveObjectPath(string sha)
    {
        string path = ObjectPath(sha);
        if (File.Exists(path) || LegacyRoot == null) return path;
        string legacy = ObjectPathAt(Path.Combine(LegacyRoot, "objects"), sha);
        return File.Exists(legacy) ? legacy : path;
    }

    /// <summary>当前清单格式版本；改动文件集时递增。</summary>
    public const int CurrentFormat = 1;

    /// <summary>
    /// 世界目录里要参与快照的文件，返回相对路径：
    /// level.dat、各维度 region|entities/*.mca、世界根的 playerdata/*.dat、advancements|stats/*.json。
    /// 旧快照没有这些文件就是空集，读取方按「当时不存在」处理。
    /// </summary>
    public static List<string> EnumerateWorldFiles(string worldDir)
    {
        List<string> list = new List<string>();
        string level = Path.Combine(worldDir, "level.dat");
        if (File.Exists(level)) list.Add("level.dat");
        foreach (string parent in new[] { "region", "entities" })
        {
            foreach (string dir in RegionDirs(worldDir, parent))
            {
                if (!Directory.Exists(dir)) continue;
                string rel = Rel(worldDir, dir).Replace('\\', '/');
                AddMca(list, dir, rel);
            }
        }
        AddGlob(list, worldDir, "playerdata", "*.dat");
        AddGlob(list, worldDir, "advancements", "*.json");
        AddGlob(list, worldDir, "stats", "*.json");
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static void AddMca(List<string> list, string dir, string rel)
    {
        // tipcl/ 里是日志和 world-id：绝不能打进快照（路线 B §6.1）。
        if (rel.Equals("tipcl", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("tipcl/", StringComparison.OrdinalIgnoreCase)) return;
        foreach (string f in Directory.EnumerateFiles(dir, "*.mca"))
        {
            string name = Path.GetFileName(f);
            list.Add((rel.Length == 0 ? "" : rel + "/") + name);
        }
    }

    private static void AddGlob(List<string> list, string worldDir, string sub, string pattern)
    {
        string dir = Path.Combine(worldDir, sub);
        if (!Directory.Exists(dir)) return;
        foreach (string f in Directory.EnumerateFiles(dir, pattern))
        {
            list.Add(sub + "/" + Path.GetFileName(f));
        }
    }

    /// <summary>玩家数据路径（level.dat 与三个世界根子目录）。</summary>
    public static bool IsPlayerDataPath(string rel)
    {
        if (string.IsNullOrEmpty(rel)) return false;
        if (rel.Equals("level.dat", StringComparison.OrdinalIgnoreCase)) return true;
        return rel.StartsWith("playerdata/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("advancements/", StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("stats/", StringComparison.OrdinalIgnoreCase);
    }

    internal static IEnumerable<string> RegionDirs(string worldDir) => RegionDirs(worldDir, "region");

    /// <summary>各维度的 region/ 或 entities/ 目录（26.3 的 dimensions/&lt;ns&gt;/&lt;name&gt;/ 也包含）。</summary>
    internal static IEnumerable<string> RegionDirs(string worldDir, string leaf)
    {
        yield return Path.Combine(worldDir, leaf);
        yield return Path.Combine(worldDir, "DIM-1", leaf);
        yield return Path.Combine(worldDir, "DIM1", leaf);
        string dims = Path.Combine(worldDir, "dimensions");
        if (Directory.Exists(dims))
        {
            foreach (string ns in Directory.EnumerateDirectories(dims))
            {
                foreach (string name in Directory.EnumerateDirectories(ns))
                {
                    yield return Path.Combine(name, leaf);
                }
            }
        }
    }

    private static string Rel(string root, string path)
    {
        string r = Path.GetFullPath(root);
        string p = Path.GetFullPath(path);
        if (!r.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)) r += Path.DirectorySeparatorChar;
        return p.StartsWith(r, StringComparison.OrdinalIgnoreCase) ? p.Substring(r.Length) : p;
    }

    public static string Sha256File(string path)
    {
        using FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        using SHA256 sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(fs);
        return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>
    /// 拍一次基线快照。上一份清单里 size+mtime 相同的文件直接沿用 sha（§6.4 加速）。
    /// <paramref name="forceRehash"/> 为 true 时不看 size+mtime，全部重算 sha —— 回滚的「写回前」快照要它：
    /// mtime 只到秒，同一秒内改了同样大小的 region（测试 / 自动化）会被误当成没变，撤销会话就记错了内容。
    /// 内容寻址的对象没变就不复制，代价只是重算一遍哈希（回滚本来就要整档打 zip）。
    /// </summary>
    public SnapshotManifest TakeSnapshot(string worldDir, string id, SnapshotManifest? previous, Action<string, long, long>? onProgress = null,
        bool forceRehash = false)
    {
        SnapshotManifest m = new SnapshotManifest
        {
            Id = id,
            WorldName = WorldName,
            WorldPath = worldDir,
            CreatedAt = (long)Py.Time(),
            FormatVersion = CurrentFormat,
        };
        SnapshotSync.ReadLevelDat(worldDir, out int dataVersion, out string gameVersion);
        m.DataVersion = dataVersion;
        m.GameVersion = gameVersion;

        List<string> files = EnumerateWorldFiles(worldDir);
        long done = 0;
        foreach (string rel in files)
        {
            string abs = Path.Combine(worldDir, rel.Replace('/', Path.DirectorySeparatorChar));
            FileInfo fi = new FileInfo(abs);
            long mtime = fi.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerSecond;
            SnapshotFile sf = new SnapshotFile { Size = fi.Length, MTime = mtime };
            bool reused = !forceRehash && previous != null
                && previous.Files.TryGetValue(rel, out SnapshotFile? old)
                && old != null && old.Size == sf.Size && old.MTime == sf.MTime && old.Sha.Length > 0
                && File.Exists(ObjectPath(old.Sha));
            sf.Sha = reused ? previous!.Files[rel].Sha : Sha256File(abs);
            string obj = ObjectPath(sf.Sha);
            if (!File.Exists(obj))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(obj)!);
                string tmp = obj + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                File.Copy(abs, tmp, overwrite: true);
                try { Files.MoveOverwrite(tmp, obj); }
                catch (IOException) { if (File.Exists(tmp)) File.Delete(tmp); }
            }
            m.Files[rel] = sf;
            onProgress?.Invoke(rel, ++done, files.Count);
        }
        SaveManifest(m);
        return m;
    }

    public void SaveManifest(SnapshotManifest m)
    {
        Directory.CreateDirectory(SessionsDir);
        string path = Path.Combine(SessionsDir, m.Id + ".json");
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, PyJson.DumpsU(m.ToJson(), 1));
        Files.MoveOverwrite(tmp, path);
    }

    public SnapshotManifest? LoadManifest(string id)
    {
        SnapshotManifest? found = LoadManifestAt(Root, id);
        if (found != null || LegacyRoot == null) return found;
        return LoadManifestAt(LegacyRoot, id);
    }

    private static SnapshotManifest? LoadManifestAt(string root, string id)
    {
        string path = Path.Combine(root, "sessions", id + ".json");
        if (!File.Exists(path)) return null;
        try
        {
            return Py.Or(Utils.ReadJson(path), null) is PyDict d ? SnapshotManifest.FromJson(d) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>按创建时间倒序的清单（新的在前）。</summary>
    public List<SnapshotManifest> ListManifests()
    {
        List<SnapshotManifest> list = new List<SnapshotManifest>();
        Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.Ordinal);
        AddManifests(Root, list, seen);
        if (LegacyRoot != null) AddManifests(LegacyRoot, list, seen);
        list.Sort((a, b) => b.CreatedAt.CompareTo(a.CreatedAt));
        return list;
    }

    private static void AddManifests(string root, List<SnapshotManifest> list, Dictionary<string, bool> seen)
    {
        string sessions = Path.Combine(root, "sessions");
        if (!Directory.Exists(sessions)) return;
        foreach (string f in Directory.EnumerateFiles(sessions, "*.json"))
        {
            try
            {
                if (Utils.ReadJson(f) is not PyDict d) continue;
                SnapshotManifest m = SnapshotManifest.FromJson(d);
                if (m.Id.Length == 0 || seen.ContainsKey(m.Id)) continue;
                seen[m.Id] = true;
                list.Add(m);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>最近一份（拍新快照时用来复用哈希）。</summary>
    public SnapshotManifest? Latest()
    {
        List<SnapshotManifest> all = ListManifests();
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>引用计数回收：只留被任何清单引用的对象（§6.3）。</summary>
    public long CollectGarbage(ISet<string> keepManifests)
    {
        HashSet<string> referenced = new HashSet<string>(StringComparer.Ordinal);
        long freed = 0;
        foreach (SnapshotManifest m in ListManifests())
        {
            if (keepManifests.Count > 0 && !keepManifests.Contains(m.Id)) continue;
            foreach (SnapshotFile f in m.Files.Values) referenced.Add(f.Sha);
        }
        if (!Directory.Exists(ObjectsDir)) return 0;
        foreach (string dir in Directory.EnumerateDirectories(ObjectsDir))
        {
            foreach (string f in Directory.EnumerateFiles(dir, "*.mca"))
            {
                string sha = Path.GetFileNameWithoutExtension(f);
                if (referenced.Contains(sha)) continue;
                try { freed += new FileInfo(f).Length; File.Delete(f); }
                catch (Exception) { }
            }
        }
        return freed;
    }

    /// <summary>磁盘占用（对象 + 清单）。</summary>
    public long DiskUsage()
    {
        long total = 0;
        try
        {
            foreach (string f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(f).Length; } catch (Exception) { }
            }
        }
        catch (Exception)
        {
        }
        return total;
    }
}

internal static class SnapshotSync
{
    /// <summary>读 level.dat 的 DataVersion / Version.Name（失败给 0 / 空）。</summary>
    public static void ReadLevelDat(string worldDir, out int dataVersion, out string gameVersion)
    {
        dataVersion = 0;
        gameVersion = "";
        string path = Path.Combine(worldDir, "level.dat");
        if (!File.Exists(path)) return;
        try
        {
            Sync.LevelDat ld = Sync.LevelDat.ReadFile(path);
            if (ld == null) return;
            dataVersion = ld.DataVersion;
            gameVersion = ld.VersionName ?? "";
        }
        catch (Exception)
        {
        }
    }
}
