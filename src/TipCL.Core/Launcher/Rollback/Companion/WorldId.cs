// 世界的稳定 id：<世界>/tipcl/world-id。
// 时间线按 world-id 存，世界改名不丢；世界被整份复制到另一处时，给复制品换新 id，
// 以免两份世界的日志/时间线在同一个 id 上分叉。冲突说明写在 tipcl/world-id.conflict。
//
// 「同一个世界」按物理目录判定：版本隔离=mods 时 versions/<id>/saves 是指向实例 saves 的 junction，
// 同一个世界会以两条路径出现。比较前先取真实路径（解析 junction / 符号链接），再用一个临时标记文件
// 确认两条路径是否指向同一目录（覆盖 bind mount 等解析不到的情况）。
// 真的是两份目录时，按证据判定谁是原世界：先看登记表（这个 id 一直登记在谁名下），再看 tipcl/world-id 文件
// （Windows 再退到世界目录、level.dat）的创建时间，更早的是原世界（复制 / 从备份还原会得到新的创建时间）。
// 只给本次处理的目录换 id：本目录是原世界时不动另一份（它可能正在别处玩），等它自己被处理时再换。
// 证据不足时两边都不改 id，由 <see cref="WorldId.Check"/> 报「未定」，回滚前拒绝并提示。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TipCL.Core.Launcher.Rollback.Companion;

public sealed class WorldIdConflict
{
    public string WorldDir = "";
    public string OldId = "";
    public string NewId = "";
    public string KeptPath = "";
    public string ConflictFile = "";
    /// <summary>被换了新 id 的那个目录：只会是本次检查的目录（复制品）；本目录是原世界时为空（不改别人的 id，见 <see cref="CopyPath"/>）。</summary>
    public string ChangedDir = "";
    /// <summary>判成复制品、但这次没有改它 id 的另一份（本目录是原世界时）。它自己下次被处理时换 id。</summary>
    public string CopyPath = "";
    /// <summary>证据不足，没有改任何 id。</summary>
    public bool Undecided;
}

public enum WorldIdStatus
{
    /// <summary>没有别的目录声称同一个 id。</summary>
    Ok = 0,
    /// <summary>还没有 world-id（第一次启动前）。</summary>
    Missing = 1,
    /// <summary>另一个仍然存在的目录有同一个 id，本目录是复制品（下次启动会换新 id）。</summary>
    Copy = 2,
    /// <summary>另一个目录有同一个 id，本目录是原世界（对方会换新 id）。</summary>
    Original = 3,
    /// <summary>两个目录同一个 id，分不出谁是原世界。</summary>
    Undecided = 4,
}

/// <summary>打开时光机 / 回滚前的 world-id 检查结果（不改 id、不写登记表）。</summary>
public sealed class WorldIdCheck
{
    public string Id = "";
    public WorldIdStatus Status = WorldIdStatus.Ok;
    /// <summary>同 id 的另一个目录（Status 为 Copy / Original / Undecided 时）。</summary>
    public string OtherPath = "";
    public string Reason = "";

    /// <summary>这个世界的时间线可以拿来回滚：只有 Ok / Original。复制品与未定状态下时间线属于另一份世界。</summary>
    public bool SafeToRollback => Status == WorldIdStatus.Ok || Status == WorldIdStatus.Original || Status == WorldIdStatus.Missing;
}

public static class WorldId
{
    public const string RelativePath = "tipcl/world-id";
    public const string ConflictName = "world-id.conflict";

    /// <summary>创建时间差超过它才算「谁更早」的证据。</summary>
    private static readonly TimeSpan EvidenceMargin = TimeSpan.FromSeconds(5);

    public static string FilePath(string worldDir) => Path.Combine(worldDir ?? "", "tipcl", "world-id");
    public static string ConflictPath(string worldDir) => Path.Combine(worldDir ?? "", "tipcl", ConflictName);

    /// <summary>全局登记表：world-id → 最近一次见到的世界路径。用来跨实例发现复制品。</summary>
    public static string RegistryPath => Path.Combine(Utils.ResolveRoot(), "timemachine", "world-ids.json");

    /// <summary>测试用：替换真实路径解析（null = 系统实现）。</summary>
    public static Func<string, string>? RealPathResolver;

    public static bool IsValid(string? id)
        => !string.IsNullOrWhiteSpace(id) && Guid.TryParse(id.Trim(), out _);

    /// <summary>读 world-id；没有 / 损坏返回 null（不创建文件）。上次写入中断留下的 .tmp 会被接着用。</summary>
    public static string? TryRead(string worldDir)
    {
        try
        {
            string path = FilePath(worldDir);
            SaveSafety.RejectLink(worldDir);
            SaveSafety.RejectLink(Path.GetDirectoryName(path)!);
            SaveSafety.RejectLink(path);
            // A read-only preview may see an interrupted legacy write. Only Ensure
            // (under the world lock) may publish it as the permanent identity.
            if (!File.Exists(path)) path += ".tmp";
            SaveSafety.RejectLink(path);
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
            if (!File.Exists(FilePath(worldDir))) Write(worldDir, existing);
            // 先查复制品（登记表与同一 saves 下的其它世界里，同一个 id 是否属于另一个仍然存在的目录），再登记。
            if (ResolveConflict(worldDir, registryPath, SiblingWorlds(worldDir))?.Undecided == true)
                throw new IOException("无法确认重复存档的世界身份，未写入时间线");
            return TryRead(worldDir) ?? existing;
        }
        string id = Guid.NewGuid().ToString("D");
        if (string.IsNullOrWhiteSpace(worldDir) || !Directory.Exists(worldDir)) return id;
        if (!Write(worldDir, id)) return id;
        Register(id, worldDir, registryPath);
        return id;
    }

    /// <summary>Publish a complete ID without following metadata links or truncating a legacy .tmp file.</summary>
    public static bool Write(string worldDir, string id)
    {
        if (!IsValid(id) || !Directory.Exists(worldDir)) return false;
        try
        {
            SaveSafety.RejectLink(worldDir);
            WriteMetadata(FilePath(worldDir), id.Trim().ToLowerInvariant() + "\n");
            return true;
        }
        catch (Exception) { return false; }
    }

    private static void WriteMetadata(string path, string value)
    {
        string directory = Path.GetDirectoryName(path)!;
        SaveSafety.RejectLink(directory);
        SaveSafety.RejectLink(path);
        Directory.CreateDirectory(directory);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        SaveSafety.WriteDurable(temporary, Encoding.UTF8.GetBytes(value));
        try { File.Move(temporary, path, overwrite: true); }
        finally { try { File.Delete(temporary); } catch (IOException) { } }
    }

    /// <summary>
    /// 世界改名 / 移动之后调用：把登记表里指向旧目录的条目改到新目录。
    /// 不调它的话，之后从备份还原出旧名字时，登记表会认为旧目录才是原世界。返回是否改了登记表。
    /// </summary>
    public static bool Moved(string oldWorldDir, string newWorldDir) => Moved(oldWorldDir, newWorldDir, RegistryPath);

    public static bool Moved(string oldWorldDir, string newWorldDir, string registryPath)
    {
        try
        {
            string? id = TryRead(newWorldDir);
            if (id == null) return false;
            lock (RegistryGate)
            {
                if (LoadRegistry(registryPath) is not PyDict registry) return false;
                string before = registry.Get(id) is PyDict entry ? Py.Str(Py.Or(entry.Get("path"), "")) : "";
                // A renamed copy can still carry the ID of a live third world.
                if (!PathsEqual(before, RealPath(oldWorldDir)) && Directory.Exists(before)
                    && string.Equals(TryRead(before), id, StringComparison.OrdinalIgnoreCase))
                    return false;
                RegisterLocked(id, newWorldDir, registryPath);
                return !PathsEqual(before, RealPath(newWorldDir));
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 打开时光机 / 回滚前先判冲突：只读登记表与两边的文件时间，不改 id、不写登记表。
    /// 复制品在下次启动前与原世界共用仓库，这时在复制品上回滚会把撤销会话写进原世界的时间线；
    /// <see cref="WorldIdCheck.SafeToRollback"/> 为 false 时应拒绝回滚并把 Reason 给用户看。
    /// </summary>
    public static WorldIdCheck Check(string worldDir) => Check(worldDir, RegistryPath, SiblingWorlds(worldDir));

    /// <param name="siblings">同一批里的其它世界目录（如同一 saves 下的全部世界）：登记表缺条目时也能发现复制品。</param>
    public static WorldIdCheck Check(string worldDir, string registryPath, IEnumerable<string> siblings)
    {
        WorldIdCheck check = new WorldIdCheck();
        string? id = TryRead(worldDir);
        if (id == null)
        {
            check.Status = WorldIdStatus.Missing;
            return check;
        }
        check.Id = id;
        string? other = FindOtherHolder(worldDir, id, registryPath, siblings);
        if (other == null) return check;
        check.OtherPath = other;
        int verdict = Verdict(worldDir, other, id, registryPath);
        if (verdict < 0)
        {
            check.Status = WorldIdStatus.Original;
            check.Reason = "另一份世界与这里用同一个 world-id（" + other + "），这里是原世界"; // i18n:ignore(诊断)
        }
        else if (verdict > 0)
        {
            check.Status = WorldIdStatus.Copy;
            check.Reason = "这个世界是 " + other + " 的复制品，时间线属于原世界；启动一次游戏后会换新 id，之前不能在这里回滚"; // i18n:ignore(诊断)
        }
        else
        {
            check.Status = WorldIdStatus.Undecided;
            check.Reason = "这个世界与 " + other + " 用同一个 world-id，分不出谁是复制品；为避免回滚到另一份世界的时间线，暂不允许回滚"; // i18n:ignore(诊断)
        }
        return check;
    }

    /// <summary>
    /// 检查并解决「同一个 world-id 出现在两个目录」：按证据保留原世界的 id，给复制品换新 id 并写
    /// <c>world-id.conflict</c>。证据不足时不改（返回 Undecided）。同一物理目录的两条路径不算冲突，
    /// 以前因此被错判换掉的 id 会按 world-id.conflict 里记的原 id 恢复。
    /// </summary>
    public static WorldIdConflict? ResolveConflict(string worldDir) => ResolveConflict(worldDir, RegistryPath);

    public static WorldIdConflict? ResolveConflict(string worldDir, string registryPath)
        => ResolveConflict(worldDir, registryPath, SiblingWorlds(worldDir));

    /// <summary>同一个 saves 目录里的其它世界（有 world-id 的）：登记表丢了 / 缺条目时用来发现复制品。</summary>
    public static List<string> SiblingWorlds(string worldDir)
    {
        List<string> list = new List<string>();
        try
        {
            string? parent = Path.GetDirectoryName(NormalizePath(worldDir));
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return list;
            string self = NormalizePath(worldDir);
            foreach (string dir in Directory.EnumerateDirectories(parent))
            {
                if (PathsEqual(dir, self)) continue;
                if (File.Exists(FilePath(dir))) list.Add(dir);
            }
        }
        catch (Exception)
        {
        }
        return list;
    }

    public static WorldIdConflict? ResolveConflict(string worldDir, string registryPath, IEnumerable<string> siblings)
    {
        string? id = TryRead(worldDir);
        if (id == null) return null;
        RepairFalseConflict(worldDir, ref id, registryPath);
        string? other = FindOtherHolder(worldDir, id, registryPath, siblings);
        if (other == null)
        {
            Register(id, worldDir, registryPath);
            return null;
        }
        int verdict = Verdict(worldDir, other, id, registryPath);
        if (verdict == 0)
        {
            // 证据不足：两边都不改，回滚入口由 Check 拦住。
            return new WorldIdConflict { WorldDir = NormalizePath(worldDir), OldId = id, NewId = id, KeptPath = other, Undecided = true };
        }
        string copy = verdict > 0 ? worldDir : other;
        string original = verdict > 0 ? other : worldDir;
        if (verdict < 0)
        {
            // 本目录是原世界：只登记自己，不去改另一份的 id（它可能在别的实例里、正在玩，
            // 换掉它的 id 会让那一局的基线清单找不到）。另一份下次被处理（启动 / 打开时光机）时
            // 按登记表判成复制品、自己换 id；在那之前 Check 会把它报成复制品、拒绝回滚。
            Register(id, original, registryPath);
            return new WorldIdConflict
            {
                WorldDir = NormalizePath(worldDir),
                OldId = id,
                NewId = id,
                KeptPath = NormalizePath(original),
                CopyPath = NormalizePath(copy),
            };
        }
        string newId = Guid.NewGuid().ToString("D");
        if (!Write(copy, newId) || TryRead(copy) != newId)
            throw new IOException("无法为新存档保存独立世界身份");
        string conflictPath = ConflictPath(copy);
        try
        {
            WriteMetadata(conflictPath,
                "world-id 冲突\r\n" // i18n:ignore(文件内容)
                + "原 id: " + id + "\r\n" // i18n:ignore(文件内容)
                + "保留路径: " + NormalizePath(original) + "\r\n" // i18n:ignore(文件内容)
                + "本路径: " + NormalizePath(copy) + "\r\n" // i18n:ignore(文件内容)
                + "新 id: " + newId + "\r\n" // i18n:ignore(文件内容)
                + "时间: " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture) + "\r\n" // i18n:ignore(文件内容)
                + "原因: 检测到同一 world-id 出现在两个目录（世界被整份复制或从备份还原过），创建时间更晚的一份是复制品。\r\n" // i18n:ignore(文件内容)
                + "本世界已改用新 id，原世界的日志与时间线不受影响。\r\n"); // i18n:ignore(文件内容)
        }
        catch (Exception)
        {
        }
        Register(id, original, registryPath);
        Register(newId, copy, registryPath);
        return new WorldIdConflict
        {
            WorldDir = NormalizePath(worldDir),
            OldId = id,
            NewId = newId,
            KeptPath = NormalizePath(original),
            ConflictFile = conflictPath,
            ChangedDir = NormalizePath(copy),
        };
    }

    /// <summary>给一批世界登记 / 解决冲突；返回实际改过 id 的复制品（不含未定的）。同批世界互相作为证据，不依赖枚举顺序。</summary>
    public static List<WorldIdConflict> ResolveConflicts(IEnumerable<string> worldDirs) => ResolveConflicts(worldDirs, RegistryPath);

    public static List<WorldIdConflict> ResolveConflicts(IEnumerable<string> worldDirs, string registryPath)
    {
        List<WorldIdConflict> conflicts = new List<WorldIdConflict>();
        List<string> dirs = new List<string>();
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in worldDirs ?? Enumerable.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            if (!seen.Add(RealPath(dir))) continue;
            dirs.Add(dir);
        }
        foreach (string dir in dirs)
        {
            try
            {
                WorldIdConflict? conflict = ResolveConflict(dir, registryPath, dirs);
                if (conflict != null && !conflict.Undecided && conflict.ChangedDir.Length > 0) conflicts.Add(conflict);
            }
            catch (Exception)
            {
            }
        }
        return conflicts;
    }

    // —— 判定 ——

    /// <summary>另一个仍存在、且不是同一物理目录、world-id 仍是 <paramref name="id"/> 的目录；没有返回 null。</summary>
    private static string? FindOtherHolder(string worldDir, string id, string registryPath, IEnumerable<string> siblings)
    {
        List<string> candidates = new List<string>();
        PyDict? registry = LoadRegistry(registryPath);
        if (registry != null)
        {
            foreach (string key in registry.Keys)
            {
                if (!string.Equals(key, id, StringComparison.OrdinalIgnoreCase)) continue;
                if (registry[key] is PyDict entry)
                {
                    string path = Py.Str(Py.Or(entry.Get("path"), ""));
                    if (path.Length > 0) candidates.Add(path);
                }
            }
        }
        candidates.AddRange(siblings ?? Array.Empty<string>());
        foreach (string candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || !Directory.Exists(candidate)) continue;
            if (!string.Equals(TryRead(candidate), id, StringComparison.OrdinalIgnoreCase)) continue;
            if (SameDirectory(candidate, worldDir)) continue;
            return NormalizePath(candidate);
        }
        return null;
    }

    /// <summary>
    /// 以前同一目录经两条路径被当成复制品、换了 id：world-id.conflict 记的「保留路径」就是本目录。
    /// 把 id 恢复成当时的原 id（时间线在原 id 下），冲突说明改名为 .resolved。
    /// </summary>
    private static void RepairFalseConflict(string worldDir, ref string id, string registryPath)
    {
        string conflictPath = ConflictPath(worldDir);
        if (!File.Exists(conflictPath)) return;
        try
        {
            SaveSafety.RejectLink(conflictPath);
            if (new FileInfo(conflictPath).Length > 64 * 1024) return;
            string oldId = "";
            string kept = "";
            string recordedNew = "";
            foreach (string raw in File.ReadAllLines(conflictPath))
            {
                string line = raw.Trim();
                if (line.StartsWith("原 id:", StringComparison.Ordinal)) oldId = line.Substring("原 id:".Length).Trim(); // i18n:ignore(文件内容)
                else if (line.StartsWith("保留路径:", StringComparison.Ordinal)) kept = line.Substring("保留路径:".Length).Trim(); // i18n:ignore(文件内容)
                else if (line.StartsWith("新 id:", StringComparison.Ordinal)) recordedNew = line.Substring("新 id:".Length).Trim(); // i18n:ignore(文件内容)
            }
            if (!IsValid(oldId) || kept.Length == 0 || !Directory.Exists(kept)) return;
            if (!SameDirectory(kept, worldDir)) return;
            // 当前 id 必须是那次（或之后反复）错判写进去的，而不是别人手动改的。
            if (!string.Equals(id, recordedNew, StringComparison.OrdinalIgnoreCase)
                || string.Equals(id, oldId, StringComparison.OrdinalIgnoreCase)) return;
            if (!Write(worldDir, oldId.ToLowerInvariant())) return;
            string resolved = conflictPath + ".resolved";
            try { File.Move(conflictPath, resolved, overwrite: true); } catch (Exception) { }
            id = oldId.ToLowerInvariant();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// 谁是原世界：&lt;0 = <paramref name="a"/>，&gt;0 = <paramref name="b"/>，0 = 证据不足。
    /// 先看登记表：登记表里这个 id 记的是谁，谁就是一直在用的那个（复制 / 还原不会改登记表）；
    /// 登记表说不清再看创建时间（见 <see cref="CompareAge"/>）。
    /// </summary>
    private static int Verdict(string a, string b, string id, string registryPath)
    {
        PyDict? registry = LoadRegistry(registryPath);
        if (registry?.Get(id.ToLowerInvariant()) is PyDict entry)
        {
            string path = Py.Str(Py.Or(entry.Get("path"), ""));
            if (path.Length > 0 && Directory.Exists(path))
            {
                bool isA = SameDirectory(path, a);
                bool isB = SameDirectory(path, b);
                if (isB && !isA) return 1;
                if (isA && !isB) return -1;
            }
        }
        return CompareAge(a, b);
    }

    /// <summary>测试用：按 Unix 的规则比较创建时间（null = 按当前系统）。</summary>
    public static bool? UnixTimesOverride;

    private static bool UnixTimes => UnixTimesOverride ?? !OperatingSystem.IsWindows();

    /// <summary>
    /// 谁更早：&lt;0 = <paramref name="a"/> 是原世界，&gt;0 = <paramref name="b"/> 是原世界，0 = 证据不足。
    /// Windows 依次看 tipcl/world-id、世界目录、level.dat 的创建时间；复制与还原都会产生更晚的创建时间。
    /// Unix 拿不到可靠的创建时间（没有 birthtime 时退回 min(mtime, ctime)）：cp -a / rsync -a / tar 保留 mtime，
    /// 原世界的目录与 level.dat 在游玩中不断被改，反而显得「更新」——只看 tipcl/world-id 文件（写好之后不再改），
    /// 分不出来就判证据不足。
    /// </summary>
    private static int CompareAge(string a, string b)
    {
        List<Func<string, DateTime?>> probes = new List<Func<string, DateTime?>> { d => CreatedUtc(FilePath(d), file: true) };
        if (!UnixTimes)
        {
            probes.Add(d => CreatedUtc(d, file: false));
            probes.Add(d => CreatedUtc(Path.Combine(d, "level.dat"), file: true));
        }
        foreach (Func<string, DateTime?> probe in probes)
        {
            DateTime? ta = probe(a);
            DateTime? tb = probe(b);
            if (ta == null || tb == null) continue;
            TimeSpan delta = ta.Value - tb.Value;
            if (delta.Duration() < EvidenceMargin) continue;
            return delta < TimeSpan.Zero ? -1 : 1;
        }
        return 0;
    }

    private static DateTime? CreatedUtc(string path, bool file)
    {
        try
        {
            if (file ? !File.Exists(path) : !Directory.Exists(path)) return null;
            DateTime t = file ? File.GetCreationTimeUtc(path) : Directory.GetCreationTimeUtc(path);
            return t.Year < 1990 ? null : t;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 两条路径是不是同一个物理目录：真实路径相同就是；否则在一边的 tipcl/ 下放一个临时标记文件看
    /// 另一边能不能看到（覆盖 bind mount / 网络映射等解析不到的别名），用完即删。
    /// </summary>
    public static bool SameDirectory(string a, string b)
    {
        if (PathsEqual(RealPath(a), RealPath(b))) return true;
        string marker = Path.Combine(a, "tipcl", ".same-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        bool created = false;
        try
        {
            SaveSafety.RejectLink(a);
            SaveSafety.RejectLink(Path.GetDirectoryName(marker)!);
            if (!Directory.Exists(Path.Combine(a, "tipcl"))) return false;
            using (new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None)) created = true;
            return File.Exists(Path.Combine(b, "tipcl", Path.GetFileName(marker)));
        }
        catch (Exception)
        {
            return false;
        }
        finally
        {
            if (created) try { File.Delete(marker); } catch (Exception) { }
        }
    }

    /// <summary>
    /// 解析 junction / 符号链接后的真实路径；解析不了就返回规范化后的原路径。
    /// 与时光机其它「按世界定位」的入口（世界锁、快照仓库、时光机根）同一个实现：<see cref="WorldLocks.RealPath"/>。
    /// </summary>
    public static string RealPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        Func<string, string>? custom = RealPathResolver;
        if (custom != null)
        {
            try { return NormalizePath(custom(path)); } catch (Exception) { return NormalizePath(path); }
        }
        try
        {
            return NormalizePath(WorldLocks.RealPath(path));
        }
        catch (Exception)
        {
            return NormalizePath(path);
        }
    }

    // —— 登记表 ——

    private static PyDict? LoadRegistry(string path)
    {
        try
        {
            SaveSafety.RejectLink(Path.GetDirectoryName(path)!);
            SaveSafety.RejectLink(path);
            if (!File.Exists(path)) return new PyDict();
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return null;
            return Utils.ReadJson(path) is PyDict d && d.Get("ids") is PyDict ids ? ids : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static readonly object RegistryGate = new();

    private static void Register(string id, string worldDir, string registryPath)
    {
        lock (RegistryGate) RegisterLocked(id, worldDir, registryPath);
    }

    private static void RegisterLocked(string id, string worldDir, string registryPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(worldDir) || !Directory.Exists(worldDir)) return;
            // Never replace an unreadable registry with a single newly seen world.
            if (LoadRegistry(registryPath) is not PyDict registry) return;
            string real = RealPath(worldDir);
            // 同一个目录只留一个 id 条目：目录换过 id（复制品 / 恢复）时去掉旧条目里指向它的。
            foreach (string key in registry.Keys.ToList())
            {
                if (string.Equals(key, id, StringComparison.OrdinalIgnoreCase)) continue;
                if (registry[key] is PyDict other && PathsEqual(Py.Str(Py.Or(other.Get("path"), "")), real))
                    registry.Remove(key);
            }
            registry[id.ToLowerInvariant()] = PyDict.Of(
                "path", real,
                "name", Path.GetFileName(NormalizePath(worldDir)),
                "seen", (long)Py.Time());
            PyDict root = PyDict.Of("ids", registry);
            WriteMetadata(registryPath, PyJson.Dumps(root, 2, ensureAscii: false));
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
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
