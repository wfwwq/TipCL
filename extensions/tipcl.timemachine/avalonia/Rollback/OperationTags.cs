// 时光机：操作的机器可读标记（WorldOperation.Tags）。界面 / AI 工具按它提示、上色或过滤；
// 面向用户的解释在 WorldOperation.Note 里。字符串会落盘（时间线的 "tags"），只能加不能改。
using System;
using System.Collections.Generic;

namespace TipCL.Core.Launcher.Rollback;

public static class OperationTags
{
    /// <summary>只有容器内容（箱子 / 熔炉 / 漏斗里的物品……）变了，方块本身没动。默认不勾选：回滚会让物品丢失或复制。</summary>
    public const string Container = "container";

    /// <summary>基线与会话结束时游戏版本不同（或操作里有区块被新版本升级过）：回滚会写回旧版本的方块名 / 数据。默认不勾选。</summary>
    public const string VersionMismatch = "version_mismatch";

    /// <summary>会回滚单人房主的背包 / 位置（level.dat 的 Data.Player）。</summary>
    public const string HostPlayer = "host_player";

    /// <summary>会回滚世界设置（level.dat：时间、天气、游戏规则……）。</summary>
    public const string WorldSettings = "world_settings";

    /// <summary>回滚后可能不生效（单人世界里房主的 playerdata 文件：游戏优先读 level.dat）。</summary>
    public const string MayNotApply = "may_not_apply";

    /// <summary>实体操作里有宠物或命名生物（拆分 / 部分回滚时要格外小心）。</summary>
    public const string Pet = "pet";

    /// <summary>聚类的「零散改动」桶（附近没有大操作的小碎片）。代码按它识别，不比较显示名（显示名随界面语言变）。</summary>
    public const string Scatter = "scatter";

    /// <summary>数据包函数（#tick / #load / /function）写的改动：多半是地图机制自己在跑，默认不勾选。</summary>
    public const string Function = "function";

    /// <summary>「未记录的变化」：只在快照里看到、日志没有的改动（来源不明、没拆容器），只读展示，不能回滚。</summary>
    public const string Unrecorded = "unrecorded";

    public static void Add(WorldOperation op, string tag)
    {
        if (op == null || string.IsNullOrEmpty(tag)) return;
        if (!op.Tags.Contains(tag)) op.Tags.Add(tag);
    }

    public static bool Has(WorldOperation op, string tag) => op != null && op.Tags.Contains(tag);

    /// <summary>追加一句说明；同一句不重复加。</summary>
    public static void AddNote(WorldOperation op, string note)
    {
        if (op == null || string.IsNullOrEmpty(note)) return;
        if (op.Note.Length == 0) op.Note = note;
        else if (op.Note.IndexOf(note, StringComparison.Ordinal) < 0) op.Note = op.Note + " " + note;
    }

    public static readonly IReadOnlyList<string> All = new[] { Container, VersionMismatch, HostPlayer, WorldSettings, MayNotApply, Pet, Scatter, Function, Unrecorded };
}
