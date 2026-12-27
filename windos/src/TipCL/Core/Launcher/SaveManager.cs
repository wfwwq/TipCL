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
        string dir = System.IO.Path.Combine(gameDir, "saves", folder);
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
        try { s.Locked = WorldSessionLock.IsLocked(dir); } catch (Exception) { s.Locked = false; }
        s.WorldId = Rollback.Companion.WorldId.TryRead(s.Path) ?? "";
        try { PlayerPack.Timeline?.Describe(s); } catch (Exception) { }
        if (computeSize) s.Bytes = DirSize(dir);
        return s;
    }

    private static void ReadLevel(string dir, WorldSummary s)
    {
        string path = System.IO.Path.Combine(dir, "level.dat");
        if (!File.Exists(path)) throw new FileNotFoundException("存档没有 level.dat", path);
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
        string dir = System.IO.Path.Combine(worldDir, "tipcl");
        Directory.CreateDirectory(dir);
        string path = System.IO.Path.Combine(dir, TimeMachineConfigName);
        // Preserve companion/extension fields written by newer versions; never
        // replace a malformed file with a partial document.
        PyDict data = !File.Exists(path) ? new PyDict()
            : Utils.ReadJson(path) as PyDict ?? throw new InvalidDataException(TimeMachineConfigName);
        data["enabled"] = enabled;
        Utils.WriteJson(path, data);
    }

    /// <summary>时间线仓库目录（按 world-id 的新目录 + 按世界名的老目录）。只算路径，不创建。</summary>
    public static List<string> TimelineRoots(string gameDir, string folder, string worldId)
    {
        string root = WorldTimelineBase(gameDir, folder, worldId);
        List<string> roots = new List<string>();
        if (!string.IsNullOrEmpty(worldId)) roots.Add(System.IO.Path.Combine(root, SafeName(worldId)));
        string legacy = System.IO.Path.Combine(root, SafeName(folder));
        if (!roots.Any(r => string.Equals(r, legacy, PathCmp))) roots.Add(legacy);
        return roots;
    }

    // A launcher-created <game>/versions/<id>/saves junction is a second view of
    // the same world's timeline, not another independent state-ID dictionary.
    private static string WorldTimelineBase(string gameDir, string folder, string worldId)
    {
        string Base(string game) => Path.Combine(game, "backups", "timemachine");
        string name = SafeName(folder);
        string? id = string.IsNullOrEmpty(worldId) ? null : SafeName(worldId);

        string selected = Base(gameDir);
        // Existing split stores can have incompatible states.idx files. Never
        // overwrite or merge them; an existing store stays at its own entry.
        bool HasHistory(string root) => Directory.Exists(Path.Combine(root, name))
            || (id != null && Directory.Exists(Path.Combine(root, id)));
        if (HasHistory(selected)) return selected;
        var parent = Directory.GetParent(NormalizeDir(gameDir));
        string game = parent?.Parent != null && string.Equals(parent.Name, "versions", PathCmp)
            && VersionSettings.PointsToSharedDirectory(Path.Combine(gameDir, "saves"), Path.Combine(parent.Parent.FullName, "saves"))
            ? parent.Parent.FullName : gameDir;
        string shared = Base(game);
        if (HasHistory(shared)) return shared;
        string versions = Path.Combine(game, "versions");
        if (!Directory.Exists(versions) || SingleRoot.IsLink(versions)) return shared;
        string? only = null;
        foreach (string version in Directory.EnumerateDirectories(versions))
        {
            string old = Base(version);
            if (!HasHistory(old) || SingleRoot.IsLink(version) || SingleRoot.IsLink(Path.Combine(version, "backups"))
                || SingleRoot.IsLink(old) || SingleRoot.IsLink(Path.Combine(old, name))
                || (id != null && SingleRoot.IsLink(Path.Combine(old, id)))) continue;
            if (!VersionSettings.PointsToSharedDirectory(Path.Combine(version, "saves"), Path.Combine(game, "saves"))) continue;
            if (only != null) return selected;
            only = old;
        }
        return only ?? shared;
    }

    public static string SnapshotNow(string gameDir, string folder, Action<string, long, long>? progress = null)
        => (PlayerPack.Timeline ?? throw new InvalidOperationException("tipcl.timemachine"))
            .SnapshotNow(gameDir, folder, progress);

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
            string candidate = b + " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
            if (!Exists(System.IO.Path.Combine(savesDir, candidate))) return candidate;
        }
        return b + " " + Guid.NewGuid().ToString("N").Substring(0, 6);
    }

    /// <summary>把任意文字变成可用的文件夹名（非法字符换成 _）。</summary>
    public static string SanitizeFolder(string? name)
    {
        string n = (name ?? "").Trim();
        char[] chars = n.Select(c => c < 32 || "<>:\"/\\|?*".IndexOf(c) >= 0 ? '_' : c).ToArray();
        n = new string(chars).Trim().TrimEnd('.').Trim();
        while (n.StartsWith(".", StringComparison.Ordinal)) n = n.Substring(1);
        if (n.Length == 0) n = "World";
        if (n.Length > 120) n = n.Substring(0, 120).Trim();
        if (ValidateFolderName(n).Length > 0) n = "_" + n;
        return n;
    }

    private static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    public static void EnsureNotLocked(string worldDir)
    {
        bool locked;
        try { locked = WorldSessionLock.IsLocked(worldDir); } catch (Exception) { locked = false; }
        if (locked) throw new IOException(I18nCore.Tr("存档正被游戏占用（session.lock 锁不住），请先退出游戏"));
    }

    /// <summary>
    /// 改文件夹名（可选同时改 level.dat 里的世界名）。world-id 不变，时间线跟着走；
    /// 没有 world-id 的老世界先补 id，再把按旧名存的时间线挪到按 id 的目录。返回新路径。
    /// </summary>
    public static string Rename(string gameDir, string folder, string newFolder, string? newLevelName = null)
    {
        string savesDir = System.IO.Path.Combine(gameDir, "saves");
        string src = System.IO.Path.Combine(savesDir, folder);
        if (!Directory.Exists(src)) throw new DirectoryNotFoundException(I18nCore.Tr("存档不存在") + ": " + folder);
        string target = newFolder ?? "";
        string invalid = ValidateFolderName(target);
        if (invalid.Length > 0) throw new ArgumentException(invalid);
        EnsureNotLocked(src);

        bool sameFolder = string.Equals(folder, target, StringComparison.Ordinal);
        bool caseOnly = !sameFolder && string.Equals(folder, target, StringComparison.OrdinalIgnoreCase);
        string dst = System.IO.Path.Combine(savesDir, target);
        if (!sameFolder)
        {
            bool destinationExists = Exists(dst);
            // Two spellings may identify one folder or two separate entries on this volume.
            if (destinationExists && (!caseOnly || !Directory.Exists(dst)
                || Directory.EnumerateFileSystemEntries(savesDir)
                    .Where(p => string.Equals(System.IO.Path.GetFileName(p), folder, StringComparison.OrdinalIgnoreCase))
                    .Take(2).Count() != 1))
                throw new IOException(I18nCore.Tr("已经有同名的存档文件夹") + ": " + target);

            string id = Rollback.Companion.WorldId.TryRead(src) ?? "";
            if (id.Length == 0)
            {
                // 只写世界里的 id，不碰全局登记表（下次启动 BeginSession 时会登记）
                id = Guid.NewGuid().ToString("D");
                if (!Rollback.Companion.WorldId.Write(src, id) || Rollback.Companion.WorldId.TryRead(src) != id)
                    throw new IOException("无法保存世界身份，已取消改名");
            }
            else id = Rollback.Companion.WorldId.Ensure(src); // A copied ID must not receive the copy’s legacy timeline.
            MoveLegacyTimeline(gameDir, folder, id);

            MoveWorldFolder(src, dst, caseOnly);
        }
        if (!string.IsNullOrWhiteSpace(newLevelName))
        {
            try { SetLevelName(dst, newLevelName!.Trim()); }
            catch
            {
                if (!sameFolder) MoveWorldFolder(dst, src, caseOnly);
                throw;
            }
        }
        if (!sameFolder) Rollback.Companion.WorldId.Moved(src, dst);
        return dst;
    }

    private static void MoveWorldFolder(string src, string dst, bool caseOnly)
    {
        if (!caseOnly || (!Exists(dst) && !IsWindows))
        {
            Directory.Move(src, dst);
            return;
        }
        // On a case-insensitive volume use an intermediate name; restore visibility if the second move fails.
        string tmp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(src)!, ".tipcl-rename-" + Guid.NewGuid().ToString("N"));
        Directory.Move(src, tmp);
        try { Directory.Move(tmp, dst); }
        catch { Directory.Move(tmp, src); throw; }
    }

    /// <summary>按世界名存的老时间线 → 按 world-id 的目录（目标已存在就不动，SnapshotStore 仍会读老目录）。</summary>
    private static void MoveLegacyTimeline(string gameDir, string folder, string worldId)
    {
        if (string.IsNullOrEmpty(worldId)) return;
        try
        {
            string root = WorldTimelineBase(gameDir, folder, worldId);
            string legacy = System.IO.Path.Combine(root, SafeName(folder));
            string byId = System.IO.Path.Combine(root, SafeName(worldId));
            if (string.Equals(legacy, byId, PathCmp)) return;
            if (!Directory.Exists(legacy)) return;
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
            if (SingleRoot.IsSymlink(oldTable) || SingleRoot.IsSymlink(newTable))
                throw new IOException("时间线方块状态表不能是链接");
            using var targetStates = File.ReadLines(newTable).Where(line => line.Length != 0)
                .Distinct(StringComparer.Ordinal).GetEnumerator();
            foreach (string state in File.ReadLines(oldTable).Where(line => line.Length != 0).Distinct(StringComparer.Ordinal))
                if (!targetStates.MoveNext() || !string.Equals(state, targetStates.Current, StringComparison.Ordinal))
                    throw new IOException("两份时间线的方块状态编号不兼容，不能合并");
        }
        foreach (string file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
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
        string path = System.IO.Path.Combine(worldDir, "level.dat");
        if (!File.Exists(path)) throw new FileNotFoundException("存档没有 level.dat", path);
        byte[] bytes = File.ReadAllBytes(path);
        bool gz = bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B;
        NbtTag root = gz ? NbtIo.ReadGzip(bytes) : NbtIo.Read(bytes);
        NbtCompound? data = (root as NbtCompound)?.GetCompound("Data");
        if (data == null) throw new InvalidDataException(I18nCore.Tr("level.dat 里没有 Data"));
        data.Set("LevelName", new NbtString(levelName));
        byte[] outBytes = gz ? NbtIo.WriteGzip(root) : NbtIo.Write(root);
        string tmp = Utils.MkStemp(".tipcl-level-", ".tmp", worldDir);
        try
        {
            File.WriteAllBytes(tmp, outBytes);
            File.Replace(tmp, path, null);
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
        EnsureNotLocked(srcWorldDir);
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
        string dst = System.IO.Path.Combine(dstSavesDir, folder);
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
        string conflict = Rollback.Companion.WorldId.ConflictPath(worldDir);
        if (File.Exists(conflict)) File.Delete(conflict);
        string id = Guid.NewGuid().ToString("D");
        if (!Rollback.Companion.WorldId.Write(worldDir, id) || Rollback.Companion.WorldId.TryRead(worldDir) != id)
            throw new IOException("无法为新存档保存独立世界身份");
        return id;
    }

    private static void CopyTree(string src, string dst, Action<string, long, long>? progress)
    {
        List<string> files = Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).ToList();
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
            if (string.Equals(rel, WorldSessionLock.LockFile, StringComparison.OrdinalIgnoreCase)) continue;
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
        if (Directory.Exists(source))
        {
            if (!LooksLikeWorld(source)) throw new InvalidDataException(I18nCore.Tr("这个文件夹不是 Minecraft 世界（没有 level.dat）"));
            string levelFile = System.IO.Path.Combine(source, "level.dat");
            if (Directory.Exists(System.IO.Path.Combine(source, "db")) && File.Exists(levelFile))
            {
                using var header = new FileStream(levelFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!WorldLevelFormat.HasJavaHeader(header, header.Length))
                    throw new InvalidDataException("基岩版世界不能直接导入 Java 存档，请先转换格式");
            }
            return Copy(source, dstSavesDir, null, null, progress);
        }
        if (!File.Exists(source)) throw new FileNotFoundException(I18nCore.Tr("文件不存在"), source);
        Directory.CreateDirectory(dstSavesDir);
        using FileStream zipStream = File.OpenRead(source);
        using ZipArchive zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
        var levels = zip.Entries
            .Where(e => string.Equals(System.IO.Path.GetFileName(e.FullName.Replace('\\', '/')), "level.dat", StringComparison.OrdinalIgnoreCase))
            .Take(2).ToList();
        if (levels.Count == 0) throw new InvalidDataException(I18nCore.Tr("压缩包里没有 level.dat，不是 Minecraft 世界"));
        if (levels.Count > 1) throw new InvalidDataException("压缩包包含多个世界，请分别导入");
        ZipArchiveEntry level = levels[0];
        string levelPath = level.FullName.Replace('\\', '/');
        string prefix = levelPath.Substring(0, levelPath.Length - "level.dat".Length);
        if (zip.Entries.Any(e => e.FullName.Replace('\\', '/').StartsWith(prefix + "db/", StringComparison.Ordinal)))
        {
            using var header = level.Open();
            if (!WorldLevelFormat.HasJavaHeader(header, level.Length))
                throw new InvalidDataException("基岩版世界不能直接导入 Java 存档，请先转换格式");
        }
        string baseName = prefix.TrimEnd('/');
        baseName = baseName.Length > 0 ? baseName.Substring(baseName.LastIndexOf('/') + 1) : System.IO.Path.GetFileNameWithoutExtension(source);
        string folder = UniqueFolder(dstSavesDir, baseName);
        string dst = System.IO.Path.Combine(dstSavesDir, folder);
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
                if (!target.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(I18nCore.Tr("压缩包里有越界路径，已拒绝导入") + ": " + e.FullName);
                if (rel.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(target);
                    continue;
                }
                if (string.Equals(rel, WorldSessionLock.LockFile, StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                using (Stream input = e.Open())
                using (FileStream output = new FileStream(target, FileMode.Create, FileAccess.Write))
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
        EnsureNotLocked(worldDir);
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
        File.WriteAllText(System.IO.Path.Combine(info, name + ".trashinfo"),
            "[Trash Info]\nPath=" + string.Join("/", full.Split('/').Select(Uri.EscapeDataString)) + "\nDeletionDate="
            + DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n");
        // 跨文件系统时 Directory.Move 会失败，交给界面改走永久删除确认
        Directory.Move(full, System.IO.Path.Combine(files, name));
        return true;
    }

    // ————— 工具 —————

    public static long DirSize(string dir)
    {
        long total = 0;
        try
        {
            foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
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
