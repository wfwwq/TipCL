// 玩家数据 diff：playerdata/*.dat、advancements|stats/*.json、level.dat 都是整文件内容。
// 回滚是文件级复制（不是 NBT patch）：文件可能新增/删除，改字段再合并回去反而会丢进度。
// 旧快照（format=0）没收录这些文件，整个 diff 跳过，避免把现有文件全当成「本次新增」。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TipCL.Core.Launcher.Rollback;

public sealed class PlayerDataDiffResult
{
    public List<PlayerDataChange> Changes = new List<PlayerDataChange>();

    /// <summary>基线清单格式太旧、没有玩家数据：本次不比对。</summary>
    public bool SkippedLegacy;

    public List<string> Warnings = new List<string>();
}

public static class PlayerDataDiff
{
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
        return result;
    }

    public static string KindOf(string rel)
    {
        string r = (rel ?? "").Replace('\\', '/');
        if (r.StartsWith("playerdata/", StringComparison.OrdinalIgnoreCase)) return PlayerDataKind.Player;
        if (r.StartsWith("advancements/", StringComparison.OrdinalIgnoreCase)) return PlayerDataKind.Advancements;
        if (r.StartsWith("stats/", StringComparison.OrdinalIgnoreCase)) return PlayerDataKind.Stats;
        return PlayerDataKind.Level;
    }

    /// <summary>按文件类型分组，一组一个「玩家数据」操作；默认不勾选。</summary>
    public static List<WorldOperation> BuildOperations(IEnumerable<PlayerDataChange> changes)
    {
        List<WorldOperation> ops = new List<WorldOperation>();
        if (changes == null) return ops;
        foreach (IGrouping<string, PlayerDataChange> group in changes.GroupBy(c => c.Kind, StringComparer.Ordinal).OrderBy(g => Order(g.Key)))
        {
            List<PlayerDataChange> files = group.OrderBy(c => c.RelativePath, StringComparer.Ordinal).ToList();
            if (files.Count == 0) continue;
            ops.Add(new WorldOperation
            {
                Name = OperationName(group.Key, files.Count),
                Category = BlockCategory.PlayerData,
                Dimension = Dimensions.Overworld,
                FileChanges = files,
                FileCountHint = files.Count,
                DefaultSelected = false,
                Source = SourceKind.SnapshotDiff,
                Confidence = Confidence.Medium,
            });
        }
        return ops;
    }

    private static int Order(string kind) => kind switch
    {
        PlayerDataKind.Player => 0,
        PlayerDataKind.Advancements => 1,
        PlayerDataKind.Stats => 2,
        _ => 3,
    };

    private static string OperationName(string kind, int count)
    {
        string n = count.ToString(CultureInfo.InvariantCulture);
        return kind switch
        {
            PlayerDataKind.Player => I18nCore.Tr("玩家数据 · 背包与位置 · {n} 个文件").Replace("{n}", n),
            PlayerDataKind.Advancements => I18nCore.Tr("玩家数据 · 进度 · {n} 个文件").Replace("{n}", n),
            PlayerDataKind.Stats => I18nCore.Tr("玩家数据 · 统计 · {n} 个文件").Replace("{n}", n),
            _ => I18nCore.Tr("玩家数据 · 世界设置 · {n} 个文件").Replace("{n}", n),
        };
    }
}
