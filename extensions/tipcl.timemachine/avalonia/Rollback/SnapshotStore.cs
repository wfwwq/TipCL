// 快照仓库（§6）：内容寻址存放 region 文件，只复制变化过的文件。
// 布局：<真实游戏目录>/backups/timemachine/<world-id>/（老数据在 <世界名>/，只读兼容）
//   objects/<sha 前两位>/<sha>.mca   内容块
//   sessions/<快照 id>.json          一份快照清单（相对路径 → sha256 + size + mtime）
//   states.idx                       方块状态 intern 表（时间线里存 id，必须跨进程稳定）
// 定位规则（RollbackService.TimeMachineRootForWorld）：按「世界目录的真实路径」找仓库 ——
// 真实世界目录在 .../saves/<世界> 下时，仓库根 = 那个 saves 的父目录/backups/timemachine。
// 版本隔离=mods 时 versions/<id>/saves 是指向实例 saves 的 junction，从哪个版本启动都落到同一个仓库。
// 迁移规则（只读回退，不搬数据）：
//   · 世界有 tipcl/world-id 后，新快照/时间线写 world-id 目录；老的世界名目录继续被读取；
//   · 旧版按「启动时的游戏目录」定位仓库（versions/<id>/backups/timemachine），这些旧位置同样只读回退；
//   · 读：清单、objects、timeline、changes 都是新目录优先、再按 ReadRoots 顺序回退；
//   · states.idx：新目录还没有时从回退目录的 states.idx 接着编号（BlockStateTable.RegisterSeeds），
//     回退目录里 changes 用的编号与新表不一致时，TimelineStore 读明细时按名字翻译；
//   · GC 只清理主目录和按 world-id 命名的回退目录（世界名目录可能被同名的另一个世界复用，不碰）。
// 构造函数不碰磁盘（只读查看不建目录），写入时才建。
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
    public long MTimeTicks;
}

public sealed class SnapshotManifest
{
    public string Id = "";
    public string WorldName = "";
    public string WorldPath = "";
    public string GameVersion = "";
    public int DataVersion;
    public long CreatedAt;
    public string Name = "";
    public string Note = "";
    public bool Pinned;
    public bool FullCoverage;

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
            files[kv.Key] = PyDict.Of("sha", kv.Value.Sha, "size", kv.Value.Size, "mtime", kv.Value.MTime, "mtime_ticks", kv.Value.MTimeTicks);
        }
        return PyDict.Of(
            "id", Id,
            "world", WorldName,
            "world_path", WorldPath,
            "game_version", GameVersion,
            "data_version", (long)DataVersion,
            "created_at", CreatedAt,
            "format", (long)FormatVersion,
            "name", Name, "note", Note, "pinned", Pinned, "full_coverage", FullCoverage,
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
            Name = Py.Str(Py.Or(d.Get("name"), "")),
            Note = Py.Str(Py.Or(d.Get("note"), "")),
            Pinned = Py.Truthy(d.Get("pinned")),
            FullCoverage = Py.Truthy(d.Get("full_coverage")),
        };
        if (!SnapshotStore.IsSafeId(m.Id) || d.Get("files") is not PyDict)
            throw new IOException("Invalid snapshot manifest");
        if (d.Get("files") is PyDict files)
        {
            foreach (string key in files.Keys)
            {
                if (files[key] is not PyDict f || !SnapshotCoverage.IsPersistentPath(key)
                    || !SnapshotStore.IsSha(Py.Str(f.Get("sha"))) || f.Get("size") == null || Py.Int(f.Get("size")) < 0)
                    throw new IOException("Invalid snapshot entry: " + key);
                m.Files[key] = new SnapshotFile
                {
                    Sha = Py.Str(Py.Or(f.Get("sha"), "")),
                    Size = Py.Int(Py.Or(f.Get("size"), 0L)),
                    MTime = Py.Int(Py.Or(f.Get("mtime"), 0L)),
                    MTimeTicks = Py.Int(Py.Or(f.Get("mtime_ticks"), 0L)),
                };
            }
        }
        return m;
    }
}

public sealed partial class SnapshotStore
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

    /// <summary>第一个只读回退目录（兼容旧调用方）；完整列表见 <see cref="ReadRoots"/>。</summary>
    public string? LegacyRoot { get; }

    /// <summary>所有要读的仓库目录：主目录在前，然后是只读回退目录（世界名目录、旧游戏目录下的仓库）。</summary>
    public IReadOnlyList<string> ReadRoots => _readRoots;

    /// <summary>只读回退目录（不含主目录）。</summary>
    public IReadOnlyList<string> FallbackRoots => _fallbacks;

    private readonly List<string> _readRoots = new List<string>();
    private readonly List<string> _fallbacks = new List<string>();

    /// <summary>GC 可以清理的目录：主目录 + 按 world-id 命名的回退目录。</summary>
    private readonly List<string> _gcRoots = new List<string>();

    public SnapshotStore(string instanceDir, string worldName, string worldPath)
    {
        WorldName = worldName ?? "";
        WorldPath = worldPath ?? "";
        WorldId = Companion.WorldId.TryRead(WorldPath) ?? "";
        string tmRoot = RollbackService.TimeMachineRootForWorld(WorldPath, instanceDir);
        string oldRoot = RollbackService.TimeMachineRoot(instanceDir ?? "");
        bool sameBase = SamePath(tmRoot, oldRoot);
        string nameDir = SafeName(WorldName);
        string? idDir = WorldId.Length > 0 ? SafeName(WorldId) : null;
        Root = Path.Combine(tmRoot, idDir ?? nameDir);
        _readRoots.Add(Root);
        _gcRoots.Add(Root);
        if (!sameBase && idDir != null) AddFallback(Path.Combine(oldRoot, idDir), gc: true);
        if (idDir != null) AddFallback(Path.Combine(tmRoot, nameDir), gc: false);
        if (!sameBase) AddFallback(Path.Combine(oldRoot, nameDir), gc: false);
        // RC-20：旧版按启动目录定位仓库，隔离版本（versions/<id>/saves 指向实例 saves）的历史在 versions/<id>/backups/timemachine 下。
        // 以前只认「这次启动的那个目录」，从实例根打开就看不到任何版本目录下的旧历史：对同一真实 saves，把所有版本目录下的旧仓库都读进来。
        foreach (string versionRoot in VersionTimeMachineRoots(tmRoot))
        {
            if (idDir != null) AddFallback(Path.Combine(versionRoot, idDir), gc: false);
            AddFallback(Path.Combine(versionRoot, nameDir), gc: false);
        }
        LegacyRoot = _fallbacks.Count > 0 ? _fallbacks[0] : null;
        if (_fallbacks.Count > 0)
        {
            Anvil.BlockStateTable.RegisterSeeds(StatesPath, _fallbacks.Select(r => Path.Combine(r, "states.idx")));
        }
    }

    /// <summary>
    /// 仓库根 &lt;游戏目录&gt;/backups/timemachine 对应的游戏目录下，versions/&lt;id&gt;/saves 与本游戏目录的 saves 是同一个真实目录
    /// （版本隔离=mods 的 junction）的那些版本的旧仓库根（只返回存在的）。
    /// </summary>
    private static List<string> VersionTimeMachineRoots(string tmRoot)
    {
        List<string> list = new List<string>();
        try
        {
            string? backups = Path.GetDirectoryName(tmRoot);
            string? game = string.IsNullOrEmpty(backups) ? null : Path.GetDirectoryName(backups);
            if (string.IsNullOrEmpty(game)) return list;
            string versions = Path.Combine(game!, "versions");
            if (!Directory.Exists(versions)) return list;
            string saves = Path.Combine(game!, "saves");
            foreach (string v in Directory.EnumerateDirectories(versions))
            {
                string root = RollbackService.TimeMachineRoot(v);
                if (!Directory.Exists(root)) continue;
                string vSaves = Path.Combine(v, "saves");
                if (!Directory.Exists(vSaves) || !SamePath(vSaves, saves)) continue;
                list.Add(root);
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
        }
        return list;
    }

    private void AddFallback(string root, bool gc)
    {
        foreach (string r in _readRoots)
        {
            if (SamePath(r, root)) return;
        }
        _readRoots.Add(root);
        _fallbacks.Add(root);
        if (gc) _gcRoots.Add(root);
    }

    internal static bool SamePath(string a, string b)
        => string.Equals(WorldLocks.Key(a), WorldLocks.Key(b),
            Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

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
        // sha 可能来自时间线 JSON（玩家数据的 BeforeSha）：只认十六进制，防止拼出 objects 外的路径
        if (!IsSha(sha)) return Path.Combine(objectsDir, "invalid");
        return Path.Combine(objectsDir, sha.Substring(0, 2), sha + ".mca");
    }

    internal static bool IsSha(string? sha)
    {
        if (string.IsNullOrEmpty(sha) || sha!.Length < 2 || sha.Length > 128) return false;
        foreach (char c in sha)
        {
            bool hex = c >= '0' && c <= '9' || c >= 'a' && c <= 'f' || c >= 'A' && c <= 'F';
            if (!hex) return false;
        }
        return true;
    }

    /// <summary>读路径：新目录优先，没有再按 <see cref="ReadRoots"/> 顺序回退。</summary>
    public string ResolveObjectPath(string sha)
    {
        string path = ObjectPath(sha);
        if (File.Exists(path)) return path;
        if (File.Exists(path + ".parts")) return Materialize(path + ".parts", sha);
        foreach (string root in _fallbacks)
        {
            string legacy = ObjectPathAt(Path.Combine(root, "objects"), sha);
            if (File.Exists(legacy)) return legacy;
            if (File.Exists(legacy + ".parts")) return Materialize(legacy + ".parts", sha);
        }
        return path;
    }

    /// <summary>
    /// 当前清单格式版本；改动文件集时递增。1 = 实体与玩家数据进快照；2 = 外置区块 c.*.mcc 也进快照（RC-03：
    /// 整体还原按它判断 .mcc 是否在快照范围里，&lt;2 的快照不删也不动现有的 .mcc）。
    /// </summary>
    public const int CurrentFormat = 3;

    /// <summary>从这个格式版本起，快照收了外置区块 c.*.mcc。</summary>
    public const int MccFormat = 2;

    /// <summary>
    /// 世界目录里要参与快照的文件，返回相对路径：
    /// level.dat、各维度 region|entities/*.mca（及外置区块 c.*.mcc）、世界根的 playerdata/*.dat、advancements|stats/*.json。
    /// 旧快照没有这些文件就是空集，读取方按「当时不存在」处理。
    /// </summary>
    public static List<string> EnumerateWorldFiles(string worldDir)
        => SnapshotCoverage.Enumerate(worldDir);

    internal static List<string> EnumerateLegacyFiles(string worldDir)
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
        // 超过 255 扇区的区块外置在同目录的 c.<x>.<z>.mcc：不收进快照，基线里这些区块就读不出来，
        // 整档恢复时 .mca 与 .mcc 也会对不上。打开快照里的 region 用 RegionFile.OpenSnapshot。
        foreach (string f in Directory.EnumerateFiles(dir, "c.*.mcc"))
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
        // 1.12 Forge mod dimensions: DIM<n>/ at the world root (n may be negative).
        List<string> legacy = new List<string>();
        try
        {
            if (Directory.Exists(worldDir))
            {
                foreach (string d in Directory.EnumerateDirectories(worldDir, "DIM*"))
                {
                    string name = Path.GetFileName(d);
                    if (name == "DIM-1" || name == "DIM1") continue;
                    if (Dimensions.IsLegacyDimDir(name, out _)) legacy.Add(d);
                }
            }
        }
        catch (Exception)
        {
        }
        legacy.Sort(StringComparer.Ordinal);
        foreach (string d in legacy) yield return Path.Combine(d, leaf);

        // dimensions/<ns>/<path...>/<leaf>: the path may be nested (e.g. dimensions/mymod/sky/islands/region).
        string dims = Path.Combine(worldDir, "dimensions");
        if (Directory.Exists(dims))
        {
            List<string> found = new List<string>();
            try
            {
                foreach (string ns in Directory.EnumerateDirectories(dims))
                {
                    foreach (string sub in Directory.EnumerateDirectories(ns)) CollectDimensionDirs(sub, leaf, found, 1);
                }
            }
            catch (Exception)
            {
            }
            found.Sort(StringComparer.Ordinal);
            foreach (string d in found) yield return d;
        }
    }

    /// <summary>Data folders inside a dimension directory: never dimension paths themselves.</summary>
    private static readonly HashSet<string> DimensionDataDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "region", "entities", "poi", "data", "playerdata", "advancements", "stats", "datapacks",
    };

    private static void CollectDimensionDirs(string dir, string leaf, List<string> found, int depth)
    {
        string candidate = Path.Combine(dir, leaf);
        // Without the leaf directory we still yield the classic one-level path, matching the previous behaviour
        // (callers check Directory.Exists).
        if (Directory.Exists(candidate) || depth == 1) found.Add(candidate);
        if (depth >= 8) return;
        foreach (string sub in Directory.EnumerateDirectories(dir))
        {
            if (DimensionDataDirs.Contains(Path.GetFileName(sub))) continue;
            CollectDimensionDirs(sub, leaf, found, depth + 1);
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
        // 和 GC / 整理时间线串行（可重入：调用方通常已经拿着这把锁）
        using IDisposable worldLock = WorldLocks.Acquire(worldDir, I18nCore.Tr("拍快照"));
        if (!IsSafeId(id)) throw new ArgumentException("bad snapshot id: " + id); // i18n:ignore(内部错误)
        SnapshotManifest m = new SnapshotManifest
        {
            Id = id,
            WorldName = WorldName,
            WorldPath = worldDir,
            CreatedAt = (long)Py.Time(),
            FormatVersion = CurrentFormat,
            FullCoverage = true,
        };
        SnapshotSync.ReadLevelDat(worldDir, out int dataVersion, out string gameVersion);
        m.DataVersion = dataVersion;
        m.GameVersion = gameVersion;

        List<string> files = EnumerateWorldFiles(worldDir);
        long done = 0;
        foreach (string rel in files)
        {
            string abs = SnapshotCoverage.Resolve(worldDir, rel) ?? throw new IOException("Invalid snapshot path: " + rel);
            SnapshotFile? sf = null;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    sf = SnapshotOne(abs, rel, previous, forceRehash);
                    break;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && !(ex is FileNotFoundException) && attempt < 2)
                {
                    // 杀软 / 同步盘短暂占用：稍等重试；仍失败就整份快照失败（不能留一个缺对象的清单）
                    System.Threading.Thread.Sleep(200 * (attempt + 1));
                }
            }
            if (sf == null) throw new IOException("File disappeared while taking snapshot: " + rel);
            m.Files[rel] = sf;
            onProgress?.Invoke(rel, ++done, files.Count);
        }
        SaveManifest(m);
        return m;
    }

    /// <summary>一个文件进快照：能复用上一份的 sha 就复用；否则算 sha，对象库没有就复制（以复制出来的内容为准）。文件已不存在返回 null。</summary>
    private SnapshotFile? SnapshotOne(string abs, string rel, SnapshotManifest? previous, bool forceRehash)
    {
        FileInfo fi = new FileInfo(abs);
        if (!fi.Exists) return null; // 枚举之后被删了（极少见）：按「拍的时候不存在」处理
        long mtime = fi.LastWriteTimeUtc.Ticks / TimeSpan.TicksPerSecond;
        SnapshotFile sf = new SnapshotFile { Size = fi.Length, MTime = mtime, MTimeTicks = fi.LastWriteTimeUtc.Ticks };
        bool reused = !forceRehash && previous != null
            && previous.Files.TryGetValue(rel, out SnapshotFile? old)
            && old != null && old.Size == sf.Size && old.MTimeTicks == sf.MTimeTicks && old.MTimeTicks > 0 && IsSha(old.Sha)
            && HasStoredObject(old.Sha);
        if (reused)
        {
            sf.Sha = previous!.Files[rel].Sha;
            return sf;
        }
        string sha = Sha256File(abs);
        if (!HasStoredObject(sha))
        {
            // 以真正复制进对象库的字节为准（哈希与复制之间文件变了也不会让 sha 和对象内容对不上）
            sha = StoreObject(abs, out long copied);
            sf.Size = copied;
        }
        SplitRegionObject(rel, sha);
        sf.Sha = sha;
        fi.Refresh();
        if (!fi.Exists || fi.Length != sf.Size || fi.LastWriteTimeUtc.Ticks != sf.MTimeTicks)
            throw new IOException("File changed while taking snapshot: " + rel);
        return sf;
    }

    /// <summary>估算这次快照要复制进对象库的字节数（剩余空间预检用；按 size+mtime 判断，不算哈希）。</summary>
    public long EstimateCopyBytes(string worldDir, SnapshotManifest? previous)
    {
        long total = 0;
        foreach (string rel in EnumerateWorldFiles(worldDir))
        {
            try
            {
                FileInfo fi = new FileInfo(Path.Combine(worldDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (!fi.Exists) continue;
                long ticks = fi.LastWriteTimeUtc.Ticks;
                bool same = previous != null && previous.Files.TryGetValue(rel, out SnapshotFile? old) && old != null
                    && old.Size == fi.Length && old.MTimeTicks > 0 && old.MTimeTicks == ticks && IsSha(old.Sha) && HasStoredObject(old.Sha, expectedSize: fi.Length);
                if (!same) total += fi.Length;
            }
            catch (Exception)
            {
            }
        }
        return total;
    }

    /// <summary>
    /// 把文件复制进对象库：先复制到 tmp（边复制边算 sha）、Flush(true) 落盘，再改名到 objects/&lt;sha&gt;.mca。
    /// 内容寻址：目标已存在就说明内容相同，丢掉 tmp 即可；改名失败且目标不存在时重试（6 轮递增），最终仍不在就抛错 ——
    /// 绝不让清单引用一个不存在的对象。返回复制内容的 sha。
    /// </summary>
    private string StoreObject(string source, out long copied)
    {
        Directory.CreateDirectory(ObjectsDir);
        string tmp = Path.Combine(ObjectsDir, ".obj-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
        string sha;
        copied = 0;
        try
        {
            using (FileStream src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
            using (FileStream dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (SHA256 hasher = SHA256.Create())
            {
                byte[] buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    hasher.TransformBlock(buf, 0, n, null, 0);
                    dst.Write(buf, 0, n);
                    copied += n;
                }
                hasher.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                dst.Flush(true);
                sha = BitConverter.ToString(hasher.Hash!).Replace("-", "").ToLowerInvariant();
            }
        }
        catch (Exception)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
            throw;
        }
        string obj = ObjectPath(sha);
        Directory.CreateDirectory(Path.GetDirectoryName(obj)!);
        Exception? last = null;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (File.Exists(obj) && Sha256File(obj) == sha) break;
                ReplaceFile(tmp, obj);
                break;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                last = ex;
                if (File.Exists(obj) && Sha256File(obj) == sha) break;
                System.Threading.Thread.Sleep(100 + 60 * attempt);
            }
        }
        if (File.Exists(tmp))
        {
            try { File.Delete(tmp); } catch (Exception) { }
        }
        if (!File.Exists(obj) || Sha256File(obj) != sha)
        {
            throw new IOException("快照对象写入失败: " + obj + (last != null ? ": " + last.Message : ""), last); // i18n:ignore(日志)
        }
        return sha;
    }

    /// <summary>
    /// 原子替换：tmp → dst。Windows 上 File.Replace 遇到 ERROR_UNABLE_TO_MOVE_REPLACEMENT 时目标已经没了而 tmp 还在，
    /// 这时把 tmp 改名到位；其它失败重试几次后抛错（tmp 清掉）。
    /// </summary>
    internal static void ReplaceFile(string tmp, string dst)
    {
        Exception? last = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
#if NETFRAMEWORK
                if (File.Exists(dst)) File.Replace(tmp, dst, null);
                else File.Move(tmp, dst);
#else
                File.Move(tmp, dst, overwrite: true);
#endif
                return;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                last = ex;
                if (!File.Exists(tmp)) return; // 已经换上去了（Replace 报错但完成了）
                if (!File.Exists(dst))
                {
                    try
                    {
                        File.Move(tmp, dst);
                        return;
                    }
                    catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
                    {
                        last = ex2;
                    }
                }
                System.Threading.Thread.Sleep(50 * (attempt + 1));
            }
        }
        try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
        throw new IOException("替换文件失败: " + dst + (last != null ? ": " + last.Message : ""), last); // i18n:ignore(日志)
    }

    /// <summary>快照 / 会话 id 只能是文件名安全的字符（id 来自时间线 JSON，不能拼出目录外的路径）。</summary>
    internal static bool IsSafeId(string? id)
    {
        if (string.IsNullOrEmpty(id) || id!.Length > 200 || id.Contains("..")) return false;
        foreach (char c in id)
        {
            if (c == '/' || c == '\\' || c == ':' || c < 32 || Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0) return false;
        }
        return true;
    }

    public void SaveManifest(SnapshotManifest m)
    {
        using IDisposable worldLock = WorldLocks.Acquire(WorldPath, I18nCore.Tr("保存快照"));
        if (!IsSafeId(m.Id)) throw new ArgumentException("bad snapshot id: " + m.Id); // i18n:ignore(内部错误)
        Directory.CreateDirectory(SessionsDir);
        string path = Path.Combine(SessionsDir, m.Id + ".json");
        string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        byte[] bytes = new System.Text.UTF8Encoding(false).GetBytes(PyJson.DumpsU(m.ToJson(), 1));
        using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(true);
        }
        ReplaceFile(tmp, path);
    }

    public SnapshotManifest? LoadManifest(string id)
    {
        if (!IsSafeId(id)) return null;
        foreach (string root in _readRoots)
        {
            SnapshotManifest? found = LoadManifestAt(root, id);
            if (found != null) return found;
        }
        return null;
    }

    private static SnapshotManifest? LoadManifestAt(string root, string id)
    {
        string path = Path.Combine(root, "sessions", id + ".json");
        return LoadManifestFile(path);
    }

    private static SnapshotManifest? LoadManifestFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (Utils.ReadJson(path) is not PyDict d) return null;
            SnapshotManifest manifest = SnapshotManifest.FromJson(d);
            return manifest.Id == Path.GetFileNameWithoutExtension(path) ? manifest : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>按创建时间倒序的清单（新的在前）。会解析全部清单，只给 GC / 统计用；拍快照找上一份用 <see cref="Latest"/>。</summary>
    public List<SnapshotManifest> ListManifests()
    {
        List<SnapshotManifest> list = new List<SnapshotManifest>();
        Dictionary<string, bool> seen = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (string root in _readRoots) AddManifests(root, list, seen);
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
                SnapshotManifest? m = LoadManifestFile(f);
                if (m == null || seen.ContainsKey(m.Id)) continue;
                seen[m.Id] = true;
                list.Add(m);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>所有清单的 id 与清单文件修改时间（Unix 秒），不解析内容（保留策略按名字 / 时间挑清单用）。</summary>
    public List<KeyValuePair<string, long>> ListManifestIds()
    {
        List<KeyValuePair<string, long>> list = new List<KeyValuePair<string, long>>();
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in _readRoots)
        {
            string sessions = Path.Combine(root, "sessions");
            if (!Directory.Exists(sessions)) continue;
            foreach (string f in SafeEnumerate(sessions, "*.json"))
            {
                string id = Path.GetFileNameWithoutExtension(f);
                if (!seen.Add(id)) continue;
                long t = 0;
                try { t = (long)(File.GetLastWriteTimeUtc(f) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; } catch (Exception) { }
                list.Add(new KeyValuePair<string, long>(id, t));
            }
        }
        return list;
    }

    /// <summary>
    /// 最近一份（拍新快照时用来复用哈希）。不解析全部清单：按清单文件的修改时间从新到旧，只读第一份能解析的。
    /// 选错只影响速度（复用不到哈希就重算），不影响正确性。
    /// </summary>
    public SnapshotManifest? Latest()
    {
        List<KeyValuePair<DateTime, string>> files = new List<KeyValuePair<DateTime, string>>();
        foreach (string root in _readRoots)
        {
            string sessions = Path.Combine(root, "sessions");
            try
            {
                if (!Directory.Exists(sessions)) continue;
                foreach (string f in Directory.EnumerateFiles(sessions, "*.json"))
                {
                    try { files.Add(new KeyValuePair<DateTime, string>(File.GetLastWriteTimeUtc(f), f)); }
                    catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
        }
        files.Sort((a, b) => b.Key.CompareTo(a.Key));
        foreach (KeyValuePair<DateTime, string> f in files)
        {
            SnapshotManifest? m = LoadManifestFile(f.Value);
            if (m != null && m.Id.Length > 0) return m;
        }
        return null;
    }

    /// <summary>
    /// 回收（§6.3）：<paramref name="keepManifests"/> 非空时，删掉不在保留集合里的清单，再删掉没有任何保留清单引用的对象；
    /// 为空时保留全部清单（旧语义），只删孤儿对象。顺带清理崩溃留下的 .tmp 残留（超过 1 小时的）。
    /// 只动主目录与按 world-id 命名的回退目录。返回释放的字节数。
    /// </summary>
    public long CollectGarbage(ISet<string> keepManifests)
    {
        using IDisposable worldLock = WorldLocks.Acquire(WorldPath, I18nCore.Tr("清理旧的时间线"));
        // 不完整的清单连“没有引用”都无法证明；在删任何清单/对象之前失败关闭。
        if (_readRoots.Any(root => File.Exists(Path.Combine(root, "apply-intent.json"))
            || SafeEnumerate(Path.Combine(root, "sessions"), "*.json").Any(f => LoadManifestFile(f) == null))) return 0;
        long freed = 0;
        bool pruneManifests = keepManifests != null && keepManifests.Count > 0;
        HashSet<string> referenced = new HashSet<string>(StringComparer.Ordinal);
        bool unreadable = false;
        foreach (string root in _readRoots)
        {
            bool gcRoot = _gcRoots.Contains(root);
            string sessions = Path.Combine(root, "sessions");
            if (!Directory.Exists(sessions)) continue;
            foreach (string f in SafeEnumerate(sessions, "*.json"))
            {
                SnapshotManifest? m = LoadManifestFile(f);
                if (m == null)
                {
                    // 读不出来的清单不删（可能是别的进程正在写），它引用了什么也不知道 —— 这一轮不删任何对象
                    unreadable = true;
                    continue;
                }
                bool keep = m.Pinned || !pruneManifests || keepManifests!.Contains(m.Id)
                    || !string.Equals(Path.GetFileNameWithoutExtension(f), m.Id, StringComparison.Ordinal);
                if (!keep && gcRoot)
                {
                    try
                    {
                        freed += new FileInfo(f).Length;
                        File.Delete(f);
                        continue;
                    }
                    catch (Exception)
                    {
                        keep = true;
                    }
                }
                if (keep || !gcRoot)
                {
                    foreach (SnapshotFile sf in m.Files.Values) referenced.Add(sf.Sha);
                }
            }
        }
        // 描述损坏时停止对象清理，避免丢失仍被引用的分块。
        try { freed += CollectPieces(referenced, unreadable); }
        catch (Exception) { unreadable = true; }
        DateTime staleBefore = DateTime.UtcNow.AddHours(-1);
        foreach (string root in _gcRoots)
        {
            string objects = Path.Combine(root, "objects");
            if (Directory.Exists(objects))
            {
                foreach (string dir in SafeEnumerateDirs(objects))
                {
                    foreach (string f in SafeEnumerate(dir, "*"))
                    {
                        string name = Path.GetFileName(f);
                        if (name.EndsWith(".mca", StringComparison.OrdinalIgnoreCase))
                        {
                            string sha = Path.GetFileNameWithoutExtension(f);
                            if (referenced.Contains(sha) || unreadable) continue;
                            freed += TryDelete(f);
                        }
                        else if (name.IndexOf(".tmp", StringComparison.OrdinalIgnoreCase) >= 0 && IsStale(f, staleBefore))
                        {
                            freed += TryDelete(f);
                        }
                    }
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            // 清单 / 明细 / 时间线的临时文件（SaveManifest 的 .tmp-*、Utils.WriteJson 的 .<名>.xxx.tmp）
            foreach (string dir in new[] { Path.Combine(root, "sessions"), Path.Combine(root, "changes"), Path.Combine(root, "objects"), root })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string f in SafeEnumerate(dir, "*"))
                {
                    string name = Path.GetFileName(f);
                    bool tmp = name.IndexOf(".tmp", StringComparison.OrdinalIgnoreCase) >= 0 || name.EndsWith(".part", StringComparison.OrdinalIgnoreCase);
                    if (tmp && IsStale(f, staleBefore)) freed += TryDelete(f);
                }
            }
        }
        return freed;
    }

    private static bool IsStale(string path, DateTime before)
    {
        try
        {
            // File.Copy 会保留源文件的修改时间，所以同时看创建时间
            DateTime w = File.GetLastWriteTimeUtc(path);
            DateTime c = File.GetCreationTimeUtc(path);
            return (w > c ? w : c) < before;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static long TryDelete(string path)
    {
        try
        {
            long len = new FileInfo(path).Length;
            File.Delete(path);
            return len;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static IEnumerable<string> SafeEnumerate(string dir, string pattern)
    {
        try
        {
            return Directory.GetFiles(dir, pattern);
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    private static IEnumerable<string> SafeEnumerateDirs(string dir)
    {
        try
        {
            return Directory.GetDirectories(dir);
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>磁盘占用（对象 + 清单，含只读回退目录）。</summary>
    public long DiskUsage()
    {
        long total = 0;
        foreach (string root in _readRoots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(f).Length; } catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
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
