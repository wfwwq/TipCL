// 全局存档管理（WPF / Avalonia 共用，两边文件内容一致）。
//
// 分组：实例 → 共享 saves（版本未隔离存档时共用）+ 每个开了存档隔离（isolation = saves / all）的版本各自的 saves，
// 规则与 BackendApi.get_saves_targets 一致。
// 详情：读 level.dat（世界名、种子、模式、难度、最后游玩、版本）、icon.png、大小、WorldFormat 探测、
// 时光机状态（全局开关 + 世界级开关 tipcl/timemachine.json + 快照数量 / 最近快照时间）。
// 操作：重命名（时间线按 world-id 跟着走）、复制 / 克隆到其他版本（复制品换新 world-id）、
// 导入 zip / 文件夹、进回收站、立即快照。备份 / 导出 / 从备份恢复仍走 Saves.*，不重复实现。
//
// 只用 net48 与 net8 都有的 API（WPF 主工程是 net48）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using TipCL.Core.Launcher.Rollback;
using TipCL.Core.Launcher.Rollback.Nbt;
using TipCL.Core.Launcher.Sync;

namespace TipCL.Core.Launcher;

/// <summary>一个存档目录：某实例的共享 saves，或某个隔离版本的 saves。</summary>
public sealed class SaveGroup
{
    public string Instance = "";

    /// <summary>空串 = 实例共享 saves；否则是开了存档隔离的版本 id。</summary>
    public string VersionId = "";

    public string GameDir = "";

    /// <summary>界面显示用（已本地化）。</summary>
    public string Label = "";

    public List<string> Worlds = new List<string>();

    public string SavesDir => Path.Combine(GameDir, "saves");

    public string Key => SaveManager.GroupKey(Instance, VersionId);

    public bool IsShared => VersionId.Length == 0;
}

/// <summary>一个世界的详情（不含大小时 Bytes = -1，由界面后台补算）。</summary>
public sealed class WorldSummary
{
    public string Folder = "";
    public string Path = "";
    public string GameDir = "";
    public string LevelName = "";
    public string IconPath = "";
    public string VersionName = "";
    public int DataVersion;
    public string Seed = "";

    /// <summary>survival / creative / adventure / spectator；读不到为空。</summary>
    public string GameMode = "";

    /// <summary>peaceful / easy / normal / hard；读不到为空。</summary>
    public string Difficulty = "";

    public bool Hardcore;
    public bool Cheats;

    /// <summary>level.dat 的 LastPlayed（Unix 毫秒）；没有时用目录修改时间。</summary>
    public long LastPlayedMs;

    public long Bytes = -1;

    /// <summary>session.lock 被占用（游戏正在用这个世界）。</summary>
    public bool Locked;

    public bool LevelDatOk;
    public string Error = "";

    public WorldFormatInfo Format = new WorldFormatInfo();

    public string WorldId = "";
    public bool TimeMachineGlobal;
    public bool TimeMachineWorld = true;
    public bool TimeMachineOn => TimeMachineGlobal && TimeMachineWorld;
    public int SnapshotCount;

    /// <summary>最近一份快照的时间（Unix 秒）；没有为 0。</summary>
    public long LatestSnapshotAt;

    public string DisplayName => LevelName.Length > 0 ? LevelName : Folder;
}

public static class SaveManager
{
    public const string TimeMachineConfigName = "timemachine.json";

    public static string GroupKey(string instance, string versionId) => (instance ?? "") + "|" + (versionId ?? "");

    private static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

    private static StringComparison PathCmp => IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // ————— 分组 —————

    /// <summary>全部实例的存档目录。单个实例读坏了跳过，不影响其他实例。</summary>
    public static List<SaveGroup> Groups()
    {
        List<SaveGroup> groups = new List<SaveGroup>();
        foreach (object o in Instances.ListInstances())
        {
            string name = Py.Str(o);
            try
            {
                groups.AddRange(GroupsOf(new Instance(name), name));
            }
            catch (Exception)
            {
                // 实例目录坏了：存档管理里不显示，实例库那边会有自己的提示
            }
        }
        return groups;
    }

    public static List<SaveGroup> GroupsOf(Instance instance, string instanceName)
    {
        List<SaveGroup> list = new List<SaveGroup>();
        if (instance.IsExternal)
        {
            var group = new SaveGroup { Instance = instanceName, VersionId = Py.S(instance.Meta().Get("version")),
                GameDir = instance.GameDataPath, Label = instanceName + " · " + I18nCore.Tr("原目录") };
            group.Worlds = ListWorldFolders(group.SavesDir);
            list.Add(group);
            return list;
        }
        SaveGroup shared = new SaveGroup
        {
            Instance = instanceName,
            VersionId = "",
            GameDir = instance.path,
            Label = I18nCore.Tr("共享存档（未隔离的版本共用）"),
        };
        shared.Worlds = ListWorldFolders(shared.SavesDir);
        list.Add(shared);
        foreach (object idObj in instance.InstalledIds())
        {
            string id = Py.Str(idObj);
            if (id.Length == 0) continue;
            object isolation = VersionSettings.Load(instance, id)["isolation"];
            if (!(Py.Eq(isolation, "saves") || Py.Eq(isolation, "all"))) continue;
            string gameDir = VersionSettings.GameDir(instance, id);
            if (string.Equals(NormalizeDir(gameDir), NormalizeDir(instance.path), PathCmp)) continue;
            SaveGroup g = new SaveGroup
            {
                Instance = instanceName,
                VersionId = id,
                GameDir = gameDir,
                Label = id + " · " + I18nCore.Tr("独立存档"),
            };
            g.Worlds = ListWorldFolders(g.SavesDir);
            list.Add(g);
        }
        return list;
    }

    /// <summary>
    /// saves 下的世界文件夹：与 Saves.ListSaves 同口径，所有非隐藏子目录都算（没有 level.dat 的在详情里显示为读不出来，
    /// 仍可备份 / 导出 / 删除）。LooksLikeWorld 只用于导入校验。
    /// </summary>
    public static List<string> ListWorldFolders(string savesDir)
    {
        List<string> list = new List<string>();
        if (string.IsNullOrEmpty(savesDir) || !Directory.Exists(savesDir)) return list;
        foreach (string dir in Directory.EnumerateDirectories(savesDir))
        {
            string name = System.IO.Path.GetFileName(dir);
            if (name.Length == 0 || name.StartsWith(".", StringComparison.Ordinal)) continue;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
            list.Add(name);
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public static bool LooksLikeWorld(string dir)
        => File.Exists(System.IO.Path.Combine(dir, "level.dat"))
            || Directory.Exists(System.IO.Path.Combine(dir, "region"))
            || Directory.Exists(System.IO.Path.Combine(dir, "db"));

    // ————— 详情 —————

    public static WorldSummary Describe(string gameDir, string folder, bool computeSize = false)
    {
        string dir = SaveSafety.Child(System.IO.Path.Combine(gameDir, "saves"), folder);
        WorldSummary s = new WorldSummary { Folder = folder, Path = dir, GameDir = gameDir };
        try
        {
            string icon = System.IO.Path.Combine(dir, "icon.png");
            if (File.Exists(icon)) s.IconPath = icon;
            s.LastPlayedMs = DirMTimeMs(dir);
            ReadLevel(dir, s);
        }
        catch (Exception ex)
        {
            s.Error = ex.Message;
        }
        try { s.Locked = WorldInUse.Check(dir, null, out _); } catch (Exception) { s.Locked = true; }
        s.WorldId = Rollback.Companion.WorldId.TryRead(dir) ?? "";
        try { PlayerPack.Timeline?.Describe(s); } catch (Exception) { }
        if (computeSize) s.Bytes = DirSize(dir);
        return s;
    }

    private static void ReadLevel(string dir, WorldSummary s)
    {
        string path = System.IO.Path.Combine(dir, "level.dat");
        if (!File.Exists(path)) return;
        byte[] bytes = File.ReadAllBytes(path);
        NbtTag root = bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B ? NbtIo.ReadGzip(bytes) : NbtIo.Read(bytes);
        NbtCompound? data = (root as NbtCompound)?.GetCompound("Data");
        if (data == null) return;
        s.LevelDatOk = true;
        s.LevelName = data.GetString("LevelName", "");
        long last = Num(data, "LastPlayed", 0);
        if (last > 0) s.LastPlayedMs = last;
        s.DataVersion = (int)Num(data, "DataVersion", 0);
        s.VersionName = data.GetCompound("Version")?.GetString("Name", "") ?? "";
        s.GameMode = GameModeCode(Num(data, "GameType", -1));
        s.Hardcore = Num(data, "hardcore", 0) != 0;
        s.Cheats = Num(data, "allowCommands", 0) != 0;

        // 1.16+ 种子在 WorldGenSettings.seed，之前在 RandomSeed
        NbtCompound? gen = data.GetCompound("WorldGenSettings");
        NbtTag? seed = gen?.Get("seed") ?? data.Get("RandomSeed");
        if (seed != null && TryNum(seed, out long seedValue)) s.Seed = seedValue.ToString(CultureInfo.InvariantCulture);

        // 难度：老格式是 byte Difficulty；新版本若改成 difficulty_settings 复合标签也兼容
        NbtCompound? diff = data.GetCompound("difficulty_settings");
        if (diff != null)
        {
            s.Difficulty = diff.GetString("difficulty", "");
            if (Num(diff, "hardcore", 0) != 0) s.Hardcore = true;
        }
        if (s.Difficulty.Length == 0) s.Difficulty = DifficultyCode(Num(data, "Difficulty", -1));
    }

    public static string GameModeCode(long v)
    {
        switch (v)
        {
            case 0: return "survival";
            case 1: return "creative";
            case 2: return "adventure";
            case 3: return "spectator";
            default: return "";
        }
    }

    public static string DifficultyCode(long v)
    {
        switch (v)
        {
            case 0: return "peaceful";
            case 1: return "easy";
            case 2: return "normal";
            case 3: return "hard";
            default: return "";
        }
    }

    /// <summary>界面显示用的模式文字（已本地化）。</summary>
    public static string GameModeText(WorldSummary s)
    {
        if (s.Hardcore) return I18nCore.Tr("极限");
        switch (s.GameMode)
        {
            case "survival": return I18nCore.Tr("生存");
            case "creative": return I18nCore.Tr("创造");
            case "adventure": return I18nCore.Tr("冒险");
            case "spectator": return I18nCore.Tr("旁观");
            default: return "";
        }
    }

    public static string DifficultyText(string code)
    {
        switch (code)
        {
            case "peaceful": return I18nCore.Tr("和平");
            case "easy": return I18nCore.Tr("简单");
            case "normal": return I18nCore.Tr("普通");
            case "hard": return I18nCore.Tr("困难");
            default: return code ?? "";
        }
    }

    private static long Num(NbtCompound c, string name, long fallback)
        => c.Get(name) is NbtTag t && TryNum(t, out long v) ? v : fallback;

    private static bool TryNum(NbtTag t, out long v)
    {
        switch (t)
        {
            case NbtByte b: v = b.Value; return true;
            case NbtShort sh: v = sh.Value; return true;
            case NbtInt i: v = i.Value; return true;
            case NbtLong l: v = l.Value; return true;
            default: v = 0; return false;
        }
    }

    // ————— 时光机状态 —————

    /// <summary>世界级开关：&lt;世界&gt;/tipcl/timemachine.json 的 enabled；没有文件 / 读不出来按开启。</summary>
    public static bool IsTimeMachineEnabledFor(string worldDir)
    {
        try
        {
            string path = System.IO.Path.Combine(worldDir, "tipcl", TimeMachineConfigName);
            if (!File.Exists(path)) return true;
            if (Utils.ReadJson(path) is PyDict d && d.Get("enabled") is object v) return Py.Truthy(v);
        }
        catch (Exception)
        {
        }
        return true;
    }

    public static void SetTimeMachineEnabled(string worldDir, bool enabled)
    {
        if (PlayerPack.Timeline == null) throw new InvalidOperationException("tipcl.timemachine");
        if (!Directory.Exists(worldDir)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + worldDir);
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("保存设置"), worldDir);
        EnsureNotLocked(worldDir);
        SaveSafety.RejectLink(worldDir);
        string dir = System.IO.Path.Combine(worldDir, "tipcl");
        SaveSafety.RejectLink(dir);
        Directory.CreateDirectory(dir);
        string path = System.IO.Path.Combine(dir, TimeMachineConfigName);
        SaveSafety.RejectLink(path);
        PyDict config = File.Exists(path) ? Utils.ReadJson(path) as PyDict
            ?? throw new InvalidDataException("时光机设置格式错误") : new PyDict();
        config["enabled"] = enabled;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            SaveSafety.WriteDurable(temp, System.Text.Encoding.UTF8.GetBytes(PyJson.Dumps(config, null, false)));
            SaveSafety.Publish(temp, path);
        }
        finally { TryDeleteFile(temp); }
    }

    /// <summary>
    /// 时间线仓库目录：与 <see cref="SnapshotStore.ReadRoots"/> 同一套（按世界真实位置定位，版本隔离 = mods 时
    /// versions/&lt;id&gt;/saves 是 junction，落到实例目录下的那一个；再加按世界名 / 旧游戏目录的只读回退目录）。只算路径，不创建。
    /// </summary>
    public static List<string> TimelineRoots(string gameDir, string folder, string worldId)
    {
        string root = System.IO.Path.Combine(gameDir, "backups", "timemachine");
        List<string> roots = new List<string>();
        if (!string.IsNullOrEmpty(worldId)) roots.Add(System.IO.Path.Combine(root, SafeName(worldId)));
        string legacy = System.IO.Path.Combine(root, SafeName(folder));
        if (!roots.Any(r => string.Equals(r, legacy, PathCmp))) roots.Add(legacy);
        return roots;
    }

    public static string SnapshotNow(string gameDir, string folder, Action<string, long, long>? progress = null)
        => (PlayerPack.Timeline ?? throw new InvalidOperationException("tipcl.timemachine"))
            .SnapshotNow(gameDir, folder, progress);

    public static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(3);

    // Location only: a world can live under a launcher-created junction.
    internal static string TimelineDirectory(string worldDir, string gameDir)
    {
        string? saves = System.IO.Path.GetDirectoryName(WorldLocks.RealPath(worldDir));
        if (!string.IsNullOrEmpty(saves) && string.Equals(System.IO.Path.GetFileName(saves), "saves", StringComparison.OrdinalIgnoreCase))
            gameDir = System.IO.Path.GetDirectoryName(saves) ?? gameDir;
        return System.IO.Path.Combine(gameDir, "backups", "timemachine");
    }

    // ————— 改名 / 复制 / 导入 / 删除 —————

    private static readonly string[] Reserved =
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>文件夹名不合法时返回原因（已本地化），合法返回空串。按 Windows 规则检查，三个平台通用。</summary>
    public static string ValidateFolderName(string? name)
    {
        string n = name ?? "";
        if (n.Trim().Length == 0) return I18nCore.Tr("名称不能为空");
        if (n.Length > 120) return I18nCore.Tr("名称太长");
        if (n.StartsWith(".", StringComparison.Ordinal)) return I18nCore.Tr("名称不能以 . 开头");
        if (n.EndsWith(".", StringComparison.Ordinal) || n.EndsWith(" ", StringComparison.Ordinal) || n.StartsWith(" ", StringComparison.Ordinal))
            return I18nCore.Tr("名称首尾不能是空格或点");
        foreach (char c in n)
        {
            if (c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0) return I18nCore.Tr("名称不能包含 < > : \" / \\ | ? *");
        }
        string stem = n.Split('.')[0].Trim();
        if (Reserved.Any(r => string.Equals(r, stem, StringComparison.OrdinalIgnoreCase))) return I18nCore.Tr("这是系统保留名称");
        return "";
    }

    /// <summary>saves 下不重名的文件夹名：name、name (2)、name (3)…</summary>
    public static string UniqueFolder(string savesDir, string baseName)
    {
        string b = SanitizeFolder(baseName);
        if (!Exists(System.IO.Path.Combine(savesDir, b))) return b;
        for (int i = 2; i < 1000; i++)
        {
            string suffix = " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
            string candidate = b.Substring(0, Math.Min(b.Length, 120 - suffix.Length)).TrimEnd() + suffix;
            if (!Exists(System.IO.Path.Combine(savesDir, candidate))) return candidate;
        }
        return b.Substring(0, Math.Min(b.Length, 113)).TrimEnd() + " " + Guid.NewGuid().ToString("N").Substring(0, 6);
    }

    /// <summary>把任意文字变成可用的文件夹名（非法字符换成 _）。</summary>
    public static string SanitizeFolder(string? name)
    {
        string n = (name ?? "").Trim();
        char[] chars = n.Select(c => c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0 ? '_' : c).ToArray();
        n = new string(chars).Trim().TrimEnd('.').Trim();
        while (n.StartsWith(".", StringComparison.Ordinal)) n = n.Substring(1);
        if (n.Length == 0) n = "World";
        if (n.Length > 120) n = n.Substring(0, 120).Trim().TrimEnd('.');
        if (ValidateFolderName(n).Length > 0) n = "_" + n;
        return n;
    }

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    // On a case-insensitive volume two valid lookups may name a single directory.
    // Count actual entries, not lookups: a case-sensitive volume can hold both names.
    internal static bool HasSingleCaseMatch(string folder, IEnumerable<string> siblings) =>
        siblings.Where(path => string.Equals(System.IO.Path.GetFileName(path), folder, StringComparison.OrdinalIgnoreCase))
            .Take(2).Count() == 1;

    /// <summary>
    /// 世界正被游戏占用就抛 IOException。占用判定统一走 <see cref="WorldInUse.Check"/>：Linux 上 .NET 的 FileShare.None
    /// 是 flock，与 Java 的 fcntl 锁互不冲突，光试开 session.lock 拦不住，还要扫 /proc。
    /// </summary>
    public static void EnsureNotLocked(string worldDir)
    {
        bool locked;
        string reason = "";
        try { locked = WorldInUse.Check(worldDir, null, out reason); }
        catch (Exception ex) { throw new IOException("无法确认存档是否被占用，操作已取消", ex); }
        if (locked)
        {
            string msg = I18nCore.Tr("存档正被占用，请先退出游戏");
            throw new IOException(reason.Length > 0 ? msg + "（" + reason + "）" : msg);
        }
    }

    /// <summary>
    /// 存档管理的写操作（改名 / 删除 / 复制）先确认时光机没在用这个世界（整理时间线 / 回滚 / 拍快照）：
    /// 等 <see cref="BusyTimeout"/> 仍忙就抛 TimeoutException（消息里带占用者的用途）。
    /// 仅供预检；实际操作必须全程持锁。锁文件已移到世界目录之外，不影响改名或删除。
    /// </summary>
    public static void EnsureNotBusy(string worldDir, string purpose)
    {
        using (WorldLocks.Acquire(worldDir, purpose, BusyTimeout))
        {
        }
    }

    /// <summary>
    /// 改文件夹名（可选同时改 level.dat 里的世界名）。world-id 不变，时间线跟着走；
    /// 没有 world-id 的老世界先补 id，再把按旧名存的时间线挪到按 id 的目录。返回新路径。
    /// 时光机正在用这个世界时等 <see cref="BusyTimeout"/>，仍忙就抛 TimeoutException。
    /// </summary>
    public static string Rename(string gameDir, string folder, string newFolder, string? newLevelName = null)
    {
        string savesDir = System.IO.Path.Combine(gameDir, "saves");
        string src = SaveSafety.Child(savesDir, folder);
        if (!Directory.Exists(src)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + folder);
        string target = newFolder ?? "";
        string invalid = ValidateFolderName(target);
        if (invalid.Length > 0) throw new ArgumentException(invalid);
        string dst = SaveSafety.Child(savesDir, target);
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("改名"), src, dst);
        EnsureNotLocked(src);
        SaveSafety.Files(src);
        bool sameFolder = string.Equals(folder, target, StringComparison.Ordinal);
        if (!sameFolder)
        {
            bool caseOnly = string.Equals(folder, target, StringComparison.OrdinalIgnoreCase);
            bool destinationExists = Exists(dst);
            if (destinationExists && (!caseOnly || !Directory.Exists(dst)
                || !HasSingleCaseMatch(folder, Directory.EnumerateFileSystemEntries(savesDir))))
                throw new IOException(I18nCore.Tr("已经有同名的存档文件夹") + ": " + target);

            string id = Rollback.Companion.WorldId.TryRead(src) ?? "";
            if (id.Length == 0)
            {
                // 只写世界里的 id，不碰全局登记表（下次启动 BeginSession 时会登记）
                id = Guid.NewGuid().ToString("D");
                if (!Rollback.Companion.WorldId.Write(src, id)) throw new IOException("无法保存世界身份，已取消改名");
            }
            else id = Rollback.Companion.WorldId.Ensure(src); // A copied ID must not receive the copy’s legacy timeline.
            MoveLegacyTimeline(gameDir, src, folder, id);

            if (caseOnly && (destinationExists || IsWindows))
            {
                // Moving the source aside must also make its other spelling disappear.
                string tmp = System.IO.Path.Combine(savesDir, ".tipcl-rename-" + Guid.NewGuid().ToString("N"));
                Directory.Move(src, tmp);
                try
                {
                    SaveSafety.RejectLink(dst);
                    if (Exists(dst)) throw new IOException(I18nCore.Tr("已经有同名的存档文件夹") + ": " + target);
                    Directory.Move(tmp, dst);
                }
                catch { Directory.Move(tmp, src); throw; }
            }
            else
            {
                Directory.Move(src, dst);
            }
            // 登记表改指新目录：否则之后从备份还原出旧名字时，旧目录会被当成原世界、改名后的这份被当成复制品
            try { Rollback.Companion.WorldId.Moved(src, dst); } catch (Exception) { }
        }
        if (newLevelName != null && newLevelName.Trim().Length > 0)
        {
            try { SetLevelName(dst, newLevelName.Trim()); }
            catch
            {
                if (!sameFolder)
                {
                    string tmp = System.IO.Path.Combine(savesDir, ".tipcl-rename-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(dst, tmp);
                    Directory.Move(tmp, src);
                    Rollback.Companion.WorldId.Moved(dst, src);
                }
                throw;
            }
        }
        return dst;
    }

    /// <summary>按世界名存的老时间线 → 按 world-id 的目录（目标已存在就不动，SnapshotStore 仍会读老目录）。仓库按世界真实位置定位。</summary>
    private static void MoveLegacyTimeline(string gameDir, string worldDir, string folder, string worldId)
    {
        if (string.IsNullOrEmpty(worldId)) return;
        try
        {
            string root = TimelineDirectory(worldDir, gameDir);
            string legacy = System.IO.Path.Combine(root, SafeName(folder));
            string byId = System.IO.Path.Combine(root, SafeName(worldId));
            if (string.Equals(legacy, byId, PathCmp)) return;
            if (!Directory.Exists(legacy)) return;
            SaveSafety.RejectLink(legacy);
            SaveSafety.RejectLink(byId);
            if (Directory.Exists(byId))
            {
                // 新目录已在用：老目录里没被搬过的清单（sessions/*.json）合并过去，对象按哈希去重
                MergeDir(legacy, byId);
                return;
            }
            Directory.Move(legacy, byId);
        }
        catch (Exception ex)
        {
            throw new IOException("时间线迁移失败，已取消存档改名", ex);
        }
    }

    private static void MergeDir(string src, string dst)
    {
        // Historical change records store block-state integers, not names. Before copying any
        // records, require every old numeric ID to keep its meaning in the destination.
        string oldTable = System.IO.Path.Combine(src, "states.idx");
        string newTable = System.IO.Path.Combine(dst, "states.idx");
        if (File.Exists(oldTable) && File.Exists(newTable))
        {
            SaveSafety.RejectLink(oldTable);
            SaveSafety.RejectLink(newTable);
            using var targetStates = File.ReadLines(newTable).Where(line => line.Length != 0)
                .Distinct(StringComparer.Ordinal).GetEnumerator();
            foreach (string state in File.ReadLines(oldTable).Where(line => line.Length != 0).Distinct(StringComparer.Ordinal))
                if (!targetStates.MoveNext() || !string.Equals(state, targetStates.Current, StringComparison.Ordinal))
                    throw new IOException("两份时间线的方块状态编号不兼容，不能合并");
        }
        foreach (string file in SaveSafety.Files(src))
        {
            string rel = file.Substring(src.Length).TrimStart(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            string target = System.IO.Path.Combine(dst, rel);
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>改 level.dat 里的 Data.LevelName（gzip NBT 原样写回其余字段）。</summary>
    public static void SetLevelName(string worldDir, string levelName)
    {
        SaveSafety.RejectLink(worldDir);
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("改名"), worldDir);
        EnsureNotLocked(worldDir);
        string path = System.IO.Path.Combine(worldDir, "level.dat");
        SaveSafety.RejectLink(path);
        if (!File.Exists(path)) throw new FileNotFoundException("存档没有 level.dat", path);
        byte[] bytes = File.ReadAllBytes(path);
        bool gz = bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B;
        NbtTag root = gz ? NbtIo.ReadGzip(bytes) : NbtIo.Read(bytes);
        NbtCompound? data = (root as NbtCompound)?.GetCompound("Data");
        if (data == null) throw new InvalidDataException(I18nCore.Tr("level.dat 里没有 Data"));
        data.Set("LevelName", new NbtString(levelName));
        byte[] outBytes = gz ? NbtIo.WriteGzip(root) : NbtIo.Write(root);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            SaveSafety.WriteDurable(tmp, outBytes);
            SaveSafety.Publish(tmp, path);
        }
        finally { TryDeleteFile(tmp); }
    }

    /// <summary>
    /// 复制世界到某个 saves 目录（可以是另一个实例 / 版本）。session.lock 不复制，
    /// 复制品换新 world-id（时间线从零开始，不和原世界分叉）。newFolder 为空时自动取「名字 (2)」。
    /// 返回新世界路径。
    /// </summary>
    public static string Copy(string srcWorldDir, string dstSavesDir, string? newFolder = null, string? newLevelName = null,
        Action<string, long, long>? progress = null)
    {
        if (!Directory.Exists(srcWorldDir)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + srcWorldDir);
        if (SaveSafety.Inside(srcWorldDir, dstSavesDir)) throw new IOException("不能把存档复制到自身目录内");
        Directory.CreateDirectory(dstSavesDir);
        string folder;
        if (string.IsNullOrWhiteSpace(newFolder))
        {
            folder = UniqueFolder(dstSavesDir, System.IO.Path.GetFileName(srcWorldDir.TrimEnd('\\', '/')));
        }
        else
        {
            string invalid = ValidateFolderName(newFolder);
            if (invalid.Length > 0) throw new ArgumentException(invalid);
            folder = newFolder!;
            if (Exists(System.IO.Path.Combine(dstSavesDir, folder))) throw new IOException(I18nCore.Tr("已经有同名的存档文件夹") + ": " + folder);
        }
        string dst = SaveSafety.Child(dstSavesDir, folder);
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("复制存档"), srcWorldDir, dst);
        EnsureNotLocked(srcWorldDir);
        string staging = System.IO.Path.Combine(dstSavesDir, ".tipcl-copy-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        try
        {
            CopyTree(srcWorldDir, staging, progress);
            ResetWorldId(staging);
            if (!string.IsNullOrWhiteSpace(newLevelName)) SetLevelName(staging, newLevelName!.Trim());
            EnsureNotLocked(srcWorldDir); // The game may have opened the source during a long copy.
            Directory.Move(staging, dst);
        }
        catch
        {
            TryDeleteDir(staging);
            throw;
        }
        return dst;
    }

    /// <summary>复制品：去掉旧 world-id / 冲突说明，写一个新 id（不登记全局表，下次启动 BeginSession 会登记）。</summary>
    public static string ResetWorldId(string worldDir)
    {
        SaveSafety.RejectLink(worldDir);
        string tipcl = System.IO.Path.Combine(worldDir, "tipcl");
        SaveSafety.RejectLink(tipcl);
        string identity = Rollback.Companion.WorldId.FilePath(worldDir);
        string conflict = Rollback.Companion.WorldId.ConflictPath(worldDir);
        SaveSafety.RejectLink(identity);
        SaveSafety.RejectLink(conflict);
        if (File.Exists(conflict)) File.Delete(conflict);
        string id = Guid.NewGuid().ToString("D");
        if (!Rollback.Companion.WorldId.Write(worldDir, id)
            || Rollback.Companion.WorldId.TryRead(worldDir) != id) throw new IOException("无法为新存档保存独立世界身份");
        return id;
    }

    private static void CopyTree(string src, string dst, Action<string, long, long>? progress)
    {
        List<string> files = SaveSafety.Files(src).ToList();
        long total = files.Count;
        long done = 0;
        Directory.CreateDirectory(dst);
        foreach (string dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(System.IO.Path.Combine(dst, Rel(src, dir)));
        }
        foreach (string file in files)
        {
            string rel = Rel(src, file);
            done++;
            if (SaveSafety.Transient(rel)) continue;
            // 时光机的跨进程忙碌标记不跟着复制（复制品不该显示「另一个启动器正在用」）
            if (string.Equals(rel.Replace('\\', '/'), "tipcl/tm.lock", StringComparison.OrdinalIgnoreCase)) continue;
            string target = System.IO.Path.Combine(dst, rel);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            progress?.Invoke(rel, done, total);
        }
    }

    private static string Rel(string root, string path)
        => path.Substring(root.TrimEnd('\\', '/').Length).TrimStart('\\', '/');

    /// <summary>
    /// 导入：zip（世界在根目录或任意一层子目录里，按 level.dat 定位）或世界文件夹。
    /// 防 zip 路径穿越；落到 saves/不重名文件夹。返回新世界路径。
    /// </summary>
    public static string Import(string source, string dstSavesDir, Action<string, long, long>? progress = null)
    {
        if (BedrockWorlds.IsBedrockDirectory(source) || (File.Exists(source) && BedrockWorlds.InspectArchive(source) != null))
            throw new InvalidDataException("这是基岩版世界，请使用基岩存档入口选择原格式迁入或转换为 Java；不能直接放入 Java saves");
        if (Directory.Exists(source))
        {
            if (!LooksLikeWorld(source)) throw new InvalidDataException(I18nCore.Tr("这个文件夹不是 Minecraft 世界（没有 level.dat）"));
            return Copy(source, dstSavesDir, null, null, progress);
        }
        if (!File.Exists(source)) throw new FileNotFoundException(I18nCore.Tr("文件不存在"), source);
        Directory.CreateDirectory(dstSavesDir);
        using FileStream zipStream = File.OpenRead(source);
        using ZipArchive zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
        SaveSafety.ValidateArchive(zip);
        ZipArchiveEntry? level = zip.Entries
            .Where(e => string.Equals(System.IO.Path.GetFileName(e.FullName.Replace('\\', '/')), "level.dat", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.FullName.Replace('\\', '/').Count(c => c == '/'))
            .FirstOrDefault();
        if (zip.Entries.Count(e => string.Equals(System.IO.Path.GetFileName(e.FullName.Replace((char)92, '/')), "level.dat", StringComparison.OrdinalIgnoreCase)) > 1)
            throw new InvalidDataException("压缩包包含多个世界，请分别导入");
        if (level == null) throw new InvalidDataException(I18nCore.Tr("压缩包里没有 level.dat，不是 Minecraft 世界"));
        string levelPath = level.FullName.Replace('\\', '/');
        string prefix = levelPath.Substring(0, levelPath.Length - "level.dat".Length);
        string baseName = prefix.TrimEnd('/');
        baseName = baseName.Length > 0 ? baseName.Substring(baseName.LastIndexOf('/') + 1) : System.IO.Path.GetFileNameWithoutExtension(source);
        string folder = UniqueFolder(dstSavesDir, baseName);
        string dst = SaveSafety.Child(dstSavesDir, folder);
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("导入存档"), dst);
        string staging = System.IO.Path.Combine(dstSavesDir, ".tipcl-import-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string stagingFull = System.IO.Path.GetFullPath(staging) + System.IO.Path.DirectorySeparatorChar;
        List<ZipArchiveEntry> entries = zip.Entries.Where(e => e.FullName.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal)).ToList();
        long total = entries.Count;
        long done = 0;
        try
        {
            Directory.CreateDirectory(staging);
            foreach (ZipArchiveEntry e in entries)
            {
                done++;
                string rel = e.FullName.Replace('\\', '/').Substring(prefix.Length);
                if (ReferenceEquals(e, level)) rel = "level.dat"; // The game requires this spelling on case-sensitive volumes.
                if (rel.Length == 0) continue;
                string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(staging, rel.Replace('/', System.IO.Path.DirectorySeparatorChar)));
                if (!target.StartsWith(stagingFull, PathCmp))
                    throw new InvalidDataException(I18nCore.Tr("压缩包里有越界路径，已拒绝导入") + ": " + e.FullName);
                if (rel.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                if (SaveSafety.Transient(rel)) continue;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                using (Stream input = e.Open())
                using (FileStream output = new FileStream(target, FileMode.CreateNew, FileAccess.Write))
                {
                    input.CopyTo(output);
                }
                try { File.SetLastWriteTime(target, e.LastWriteTime.DateTime); } catch (Exception) { }
                progress?.Invoke(rel, done, total);
            }
            ResetWorldId(staging);
            Directory.Move(staging, dst);
        }
        catch
        {
            TryDeleteDir(staging);
            throw;
        }
        return dst;
    }

    /// <summary>删除：默认进回收站（Windows 回收站 / freedesktop Trash / macOS ~/.Trash）；进不去返回 false，由界面询问是否永久删除。</summary>
    public static bool Delete(string worldDir, bool permanent = false)
    {
        if (!Directory.Exists(worldDir)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + worldDir);
        using IDisposable held = SaveSafety.Lock(I18nCore.Tr("删除存档"), worldDir);
        EnsureNotLocked(worldDir);
        SaveSafety.Files(worldDir);
        if (permanent)
        {
            Utils.RemoveTree(worldDir);
            if (Directory.Exists(worldDir) || File.Exists(worldDir))
                throw new IOException(I18nCore.Tr("删除失败") + ": " + worldDir);
            return true;
        }
        return MoveToTrash(worldDir);
    }

    public static bool MoveToTrash(string path)
    {
        try
        {
            if (IsWindows) return WindowsRecycle(path);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return MacTrash(path);
            return FreedesktopTrash(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private static bool WindowsRecycle(string path)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;
        SHFILEOPSTRUCT op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = System.IO.Path.GetFullPath(path) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        int rc = SHFileOperation(ref op);
        return rc == 0 && op.fAnyOperationsAborted == 0 && !Directory.Exists(path);
    }

    private static bool MacTrash(string path)
    {
        string home = Environment.GetEnvironmentVariable("HOME") ?? "";
        if (home.Length == 0) return false;
        string trash = System.IO.Path.Combine(home, ".Trash");
        Directory.CreateDirectory(trash);
        string name = UniqueFolder(trash, System.IO.Path.GetFileName(path.TrimEnd('/')));
        Directory.Move(path, System.IO.Path.Combine(trash, name));
        return true;
    }

    private static bool FreedesktopTrash(string path)
    {
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? "";
        if (dataHome.Length == 0)
        {
            string home = Environment.GetEnvironmentVariable("HOME") ?? "";
            if (home.Length == 0) return false;
            dataHome = System.IO.Path.Combine(home, ".local", "share");
        }
        string files = System.IO.Path.Combine(dataHome, "Trash", "files");
        string info = System.IO.Path.Combine(dataHome, "Trash", "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        string full = System.IO.Path.GetFullPath(path).TrimEnd('/');
        string name = UniqueFolder(files, System.IO.Path.GetFileName(full));
        string metadata = "[Trash Info]\nPath=" + string.Join("/", full.Split('/').Select(Uri.EscapeDataString)) + "\nDeletionDate="
            + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n";
        for (;;)
        {
            string record = System.IO.Path.Combine(info, name + ".trashinfo");
            FileStream reservation;
            try { reservation = new FileStream(record, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (Exists(record))
            {
                // The info name is already owned, even if its corresponding move has not finished.
                name = Guid.NewGuid().ToString("N");
                continue;
            }
            try
            {
                using (var writer = new StreamWriter(reservation)) writer.Write(metadata);
                Directory.Move(full, System.IO.Path.Combine(files, name));
                return true;
            }
            catch
            {
                TryDeleteFile(record);
                throw;
            }
        }
    }

    // ————— 工具 —————

    public static long DirSize(string dir)
    {
        long total = 0;
        try
        {
            foreach (string f in SaveSafety.Files(dir))
            {
                try { total += new FileInfo(f).Length; } catch (Exception) { }
            }
        }
        catch (Exception)
        {
        }
        return total;
    }

    private static long DirMTimeMs(string dir)
    {
        try { return ToUnixSeconds(Directory.GetLastWriteTimeUtc(dir)) * 1000; } catch (Exception) { return 0; }
    }

    private static long ToUnixSeconds(DateTime utc)
        => (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

    /// <summary>和 SnapshotStore.SafeName 同一规则（那边是 private）。</summary>
    private static string SafeName(string name)
    {
        char[] bad = System.IO.Path.GetInvalidFileNameChars();
        System.Text.StringBuilder sb = new System.Text.StringBuilder(name.Length);
        foreach (char c in name) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
        string s = sb.ToString().Trim();
        return s.Length == 0 ? "world" : s;
    }

    private static string NormalizeDir(string path)
    {
        try { return System.IO.Path.GetFullPath(path).TrimEnd('\\', '/'); } catch (Exception) { return path ?? ""; }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch (Exception) { }
    }
}
