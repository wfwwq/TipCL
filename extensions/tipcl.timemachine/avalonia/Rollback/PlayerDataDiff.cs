// 玩家数据 diff：playerdata/*.dat、advancements|stats/*.json、level.dat 都是整文件内容。
// 回滚是文件级复制（不是 NBT patch）：文件可能新增/删除，改字段再合并回去反而会丢进度。
// 旧快照（format=0）没收录这些文件，整个 diff 跳过，避免把现有文件全当成「本次新增」。
//
// 单人存档的房主（原版行为，1.2 – 26.x 一致）：
//   PlayerList.load / readPlayerDataFromFile：是单人房主且 level.dat 里有 Data.Player 时，直接用 Data.Player，
//   不读 playerdata/<uuid>.dat；保存时两边都写（saveAll 写 playerdata，level.dat 带上 getSingleplayerData）。
//   所以房主的背包 / 位置以 level.dat 为准：只回滚 playerdata/<房主>.dat 不生效，
//   回滚 level.dat（「世界设置」）却会连房主背包一起回滚。level.dat 只能整文件回滚，拆不开：
//   房主数据变了时，level.dat 与房主的 playerdata 合成一个「房主背包与位置（含世界设置）」操作并写明说明；
//   房主数据没变时 level.dat 就只是世界设置；房主 playerdata 单独变了则标「可能不生效」。
//   专用服务器存档没有 Data.Player，playerdata 就是权威数据。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TipCL.Core.Launcher.Rollback.Nbt;

namespace TipCL.Core.Launcher.Rollback;

public sealed class PlayerDataDiffResult
{
    public List<PlayerDataChange> Changes = new List<PlayerDataChange>();

    /// <summary>基线清单格式太旧、没有玩家数据：本次不比对。</summary>
    public bool SkippedLegacy;

    /// <summary>level.dat 里有 Data.Player（单人存档：房主数据以 level.dat 为准）。</summary>
    public bool Singleplayer;

    /// <summary>房主 UUID（小写带连字符，对应 playerdata/&lt;uuid&gt;.dat）；读不出为空。</summary>
    public string HostUuid = "";

    /// <summary>level.dat 变了时：Data.Player（房主背包 / 位置）是否变了。</summary>
    public bool LevelHostChanged;

    /// <summary>level.dat 变了时：除房主与时间/天气等每次都变的字段外，世界设置是否变了。</summary>
    public bool LevelSettingsChanged;

    public List<string> Warnings = new List<string>();
}

public static class PlayerDataDiff
{
    /// <summary>level.dat 的 Data 里每次进游戏都会变、不算「世界设置变了」的字段。</summary>
    private static readonly HashSet<string> LevelVolatileKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "Player", "Time", "DayTime", "LastPlayed", "clearWeatherTime", "rainTime", "raining", "thunderTime", "thundering",
        "WanderingTraderSpawnDelay", "WanderingTraderSpawnChance", "WanderingTraderId", "SizeOnDisk",
        "ServerBrands", "WasModded", "DataVersion", "Version", "version", "ScheduledEvents", "DragonFight",
    };

    public static PlayerDataDiffResult Diff(SnapshotManifest baseManifest, SnapshotStore store, string headWorldDir)
    {
        PlayerDataDiffResult result = new PlayerDataDiffResult();
        if (baseManifest == null || baseManifest.FormatVersion <= 0)
        {
            result.SkippedLegacy = true;
            return result;
        }

        SortedSet<string> relPaths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string rel in baseManifest.Files.Keys)
        {
            if (SnapshotStore.IsPlayerDataPath(rel)) relPaths.Add(rel.Replace('\\', '/'));
        }
        foreach (string rel in SnapshotStore.EnumerateWorldFiles(headWorldDir))
        {
            if (SnapshotStore.IsPlayerDataPath(rel)) relPaths.Add(rel);
        }

        foreach (string rel in relPaths)
        {
            try
            {
                string headPath = Path.Combine(headWorldDir, rel.Replace('/', Path.DirectorySeparatorChar));
                string beforeSha = "";
                long beforeSize = 0;
                if (baseManifest.Files.TryGetValue(rel, out SnapshotFile? bf) && bf.Sha.Length > 0)
                {
                    beforeSha = bf.Sha;
                    beforeSize = bf.Size;
                }
                string afterSha = "";
                long afterSize = 0;
                if (File.Exists(headPath))
                {
                    afterSha = SnapshotStore.Sha256File(headPath);
                    afterSize = new FileInfo(headPath).Length;
                }
                if (string.Equals(beforeSha, afterSha, StringComparison.Ordinal)) continue;
                result.Changes.Add(new PlayerDataChange
                {
                    RelativePath = rel,
                    BeforeSha = beforeSha,
                    AfterSha = afterSha,
                    BeforeSize = beforeSize,
                    AfterSize = afterSize,
                    Kind = KindOf(rel),
                });
            }
            catch (Exception ex)
            {
                result.Warnings.Add(rel + ": " + ex.Message);
            }
        }

        // 单人房主：看 level.dat 的 Data.Player（Head 优先，读不出再看基线）
        try
        {
            NbtCompound? headData = ReadLevelData(Path.Combine(headWorldDir, "level.dat"));
            NbtCompound? baseData = baseManifest.Files.TryGetValue("level.dat", out SnapshotFile? lf) && lf.Sha.Length > 0
                ? ReadLevelData(store.ResolveObjectPath(lf.Sha))
                : null;
            NbtCompound? hostNow = headData?.GetCompound("Player");
            NbtCompound? hostBefore = baseData?.GetCompound("Player");
            result.Singleplayer = hostNow != null || hostBefore != null;
            result.HostUuid = UuidOf(hostNow) ?? UuidOf(hostBefore) ?? "";
            if (result.Changes.Any(c => c.Kind == PlayerDataKind.Level))
            {
                if (headData == null || baseData == null)
                {
                    // 读不出来就按最坏情况说：可能含房主数据
                    result.LevelHostChanged = result.Singleplayer || headData == null || baseData == null;
                    result.LevelSettingsChanged = true;
                }
                else
                {
                    result.LevelHostChanged = !NbtEq(hostBefore, hostNow);
                    result.LevelSettingsChanged = !SettingsEqual(baseData, headData);
                }
            }
        }
        catch (Exception ex)
        {
            result.Warnings.Add("level.dat: " + ex.Message);
        }
        return result;
    }

    private static bool NbtEq(NbtCompound? a, NbtCompound? b)
    {
        if (a == null || b == null) return a == null && b == null;
        return BlockEntityNoise.SemanticEqual(a, b);
    }

    private static bool SettingsEqual(NbtCompound a, NbtCompound b)
    {
        NbtCompound ca = (NbtCompound)a.Clone();
        NbtCompound cb = (NbtCompound)b.Clone();
        foreach (string k in LevelVolatileKeys)
        {
            ca.Remove(k);
            cb.Remove(k);
        }
        return BlockEntityNoise.SemanticEqual(ca, cb);
    }

    /// <summary>读 level.dat（gzip NBT）的 Data；不存在 / 读不出返回 null。</summary>
    internal static NbtCompound? ReadLevelData(string path)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            byte[] raw = File.ReadAllBytes(path);
            NbtTag root = raw.Length >= 2 && raw[0] == 0x1F && raw[1] == 0x8B ? NbtIo.ReadGzip(raw) : NbtIo.Read(raw);
            return (root as NbtCompound)?.GetCompound("Data");
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>玩家 NBT 的 UUID → playerdata 文件名用的小写带连字符形式。认 1.16+ 的 int[4] 与旧版 UUIDMost/UUIDLeast。</summary>
    public static string? UuidOf(NbtCompound? player)
    {
        if (player == null) return null;
        long most, least;
        int[]? arr = player.GetIntArray("UUID");
        if (arr != null && arr.Length >= 4)
        {
            most = ((long)arr[0] << 32) | (uint)arr[1];
            least = ((long)arr[2] << 32) | (uint)arr[3];
        }
        else if (player.Get("UUIDMost") is NbtLong m && player.Get("UUIDLeast") is NbtLong l)
        {
            most = m.Value;
            least = l.Value;
        }
        else
        {
            return null;
        }
        string hex = most.ToString("x16", CultureInfo.InvariantCulture) + least.ToString("x16", CultureInfo.InvariantCulture);
        return hex.Substring(0, 8) + "-" + hex.Substring(8, 4) + "-" + hex.Substring(12, 4) + "-" + hex.Substring(16, 4) + "-" + hex.Substring(20, 12);
    }

    public static string KindOf(string rel)
    {
        string r = (rel ?? "").Replace('\\', '/');
        if (r.StartsWith("playerdata/", StringComparison.OrdinalIgnoreCase)) return PlayerDataKind.Player;
        if (r.StartsWith("advancements/", StringComparison.OrdinalIgnoreCase)) return PlayerDataKind.Advancements;
        if (r.StartsWith("stats/", StringComparison.OrdinalIgnoreCase)) return PlayerDataKind.Stats;
        return PlayerDataKind.Level;
    }

    /// <summary>是不是房主的 playerdata 文件（playerdata/&lt;房主 uuid&gt;.dat）。</summary>
    public static bool IsHostPlayerFile(string rel, string hostUuid)
    {
        if (string.IsNullOrEmpty(hostUuid)) return false;
        string r = (rel ?? "").Replace('\\', '/');
        return r.Equals("playerdata/" + hostUuid + ".dat", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>按文件类型分组，一组一个「玩家数据」操作；默认不勾选。不知道 level.dat 内容时按最保守的说明。</summary>
    public static List<WorldOperation> BuildOperations(IEnumerable<PlayerDataChange> changes)
        => BuildOperations(new PlayerDataDiffResult
        {
            Changes = changes?.ToList() ?? new List<PlayerDataChange>(),
            LevelHostChanged = true,
            LevelSettingsChanged = true,
        }, unknownHost: true);

    public static List<WorldOperation> BuildOperations(PlayerDataDiffResult diff) => BuildOperations(diff, unknownHost: false);

    private static List<WorldOperation> BuildOperations(PlayerDataDiffResult diff, bool unknownHost)
    {
        List<WorldOperation> ops = new List<WorldOperation>();
        if (diff == null || diff.Changes.Count == 0) return ops;
        List<PlayerDataChange> all = diff.Changes.OrderBy(c => c.RelativePath, StringComparer.Ordinal).ToList();
        PlayerDataChange? level = all.FirstOrDefault(c => c.Kind == PlayerDataKind.Level);
        PlayerDataChange? hostFile = all.FirstOrDefault(c => c.Kind == PlayerDataKind.Player && IsHostPlayerFile(c.RelativePath, diff.HostUuid));
        bool hostInLevel = level != null && (diff.LevelHostChanged && (diff.Singleplayer || unknownHost));

        List<PlayerDataChange> players = all.Where(c => c.Kind == PlayerDataKind.Player && !ReferenceEquals(c, hostFile)).ToList();
        if (players.Count > 0)
        {
            WorldOperation op = NewOp(diff.Singleplayer
                ? I18nCore.Tr("玩家数据 · 其他玩家背包与位置 · {n} 个文件")
                : I18nCore.Tr("玩家数据 · 背包与位置 · {n} 个文件"), players);
            ops.Add(op);
        }

        if (hostFile != null && !hostInLevel)
        {
            // 房主 playerdata 单独变了（level.dat 里的房主数据没变）：游戏不读它
            WorldOperation op = NewOp(I18nCore.Tr("玩家数据 · 房主 playerdata（单人世界中可能不生效） · {n} 个文件"),
                new List<PlayerDataChange> { hostFile });
            OperationTags.Add(op, OperationTags.MayNotApply);
            OperationTags.AddNote(op, I18nCore.Tr("单人世界里游戏进存档时优先读 level.dat 里的房主数据，单独回滚这个文件通常不会改变房主的背包和位置。"));
            ops.Add(op);
        }

        foreach (string kind in new[] { PlayerDataKind.Advancements, PlayerDataKind.Stats })
        {
            List<PlayerDataChange> files = all.Where(c => c.Kind == kind).ToList();
            if (files.Count == 0) continue;
            ops.Add(NewOp(kind == PlayerDataKind.Advancements
                ? I18nCore.Tr("玩家数据 · 进度 · {n} 个文件")
                : I18nCore.Tr("玩家数据 · 统计 · {n} 个文件"), files));
        }

        if (level != null)
        {
            WorldOperation op;
            if (hostInLevel)
            {
                List<PlayerDataChange> files = new List<PlayerDataChange> { level };
                if (hostFile != null) files.Insert(0, hostFile); // 两份房主数据一起回滚，状态才一致
                op = NewOp(I18nCore.Tr("玩家数据 · 房主背包与位置（含世界设置） · {n} 个文件"), files);
                OperationTags.Add(op, OperationTags.HostPlayer);
                OperationTags.Add(op, OperationTags.WorldSettings);
                OperationTags.AddNote(op, I18nCore.Tr("单人世界里房主的背包、位置等存在 level.dat 里（游戏进存档时优先读它）。level.dat 只能整文件回滚：回滚这一项会同时回滚房主背包 / 位置和世界设置（时间、天气、游戏规则等），无法只回滚其中一部分。"));
            }
            else
            {
                op = NewOp(diff.LevelSettingsChanged
                    ? I18nCore.Tr("玩家数据 · 世界设置 · {n} 个文件")
                    : I18nCore.Tr("玩家数据 · 世界时间与天气 · {n} 个文件"), new List<PlayerDataChange> { level });
                OperationTags.Add(op, OperationTags.WorldSettings);
                OperationTags.AddNote(op, diff.Singleplayer
                    ? I18nCore.Tr("level.dat 只能整文件回滚：会回滚时间、天气、游戏规则等世界状态；这次房主的背包与位置没有变化。")
                    : I18nCore.Tr("level.dat 只能整文件回滚：会回滚时间、天气、游戏规则等世界状态。"));
            }
            ops.Add(op);
        }
        return ops;
    }

    private static WorldOperation NewOp(string template, List<PlayerDataChange> files)
    {
        return new WorldOperation
        {
            Name = template.Replace("{n}", files.Count.ToString(CultureInfo.InvariantCulture)),
            Category = BlockCategory.PlayerData,
            Dimension = Dimensions.Overworld,
            FileChanges = files,
            FileCountHint = files.Count,
            DefaultSelected = false,
            Source = SourceKind.SnapshotDiff,
            Confidence = Confidence.Medium,
        };
    }
}
