// AI-timemachine:时光机工具的界面文案 —— 步骤行 / 确认卡的标签,以及确认卡里的预览。
// 这里的中文都是用户能看到的,一律走 I18nCore.Tr(词条在 Resources/locales/{zh_CN,en}.json)。
// 预览结构(kind / head / lines / too_large)与 Preview.ChangePreview 一致,由它在 default 分支转给这里。
//
// 预览要说清四件事(§14:写操作走现有 ConfirmCard):会写多少块、备份到哪、冲突怎么处理、游戏运行中会失败。
// 计划本身就是 TimeMachineTools.PreviewRollback / PreviewUndo 算的,与执行时同一份算法(只读,不写盘)。
using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher.Ai;

/// <summary>时光机工具的标签与确认卡预览。</summary>
public static class TimeMachinePreview
{
    private static string Tr(string key) => I18nCore.Tr(key);

    /// <summary>工具标签;不是本包的工具返回 null(交回 Tools.Label 原逻辑)。</summary>
    public static string? Label(string name, PyDict? args) => name switch
    {
        "list_world_sessions" => Tr("查时光机会话"),
        "list_operations" => Tr("查可回滚操作"),
        "preview_rollback" => Tr("预览回滚"),
        "rollback_operations" => Tr("回滚方块操作"),
        "undo_rollback" => Tr("撤销上次回滚"),
        _ => null,
    };

    /// <summary>
    /// D-P1-6:时光机写工具在任何权限档位下都要确认,确认卡「为什么需要你确认」那一行的理由。
    /// </summary>
    public static string ConfirmReason => Tr("时光机回滚会改写存档：每次都要你确认（与权限档位无关）");

    /// <summary>算预览;不是本包的工具返回 null。纯读,不改盘。</summary>
    public static PyDict? ChangePreview(string name, PyDict? args, string instance)
    {
        if (name is not ("rollback_operations" or "undo_rollback"))
        {
            return null;
        }
        args ??= new PyDict();
        var lines = new List<string>();
        PyDict plan;
        try
        {
            plan = name == "rollback_operations"
                ? TimeMachineTools.PreviewRollback(args, instance)
                : TimeMachineTools.PreviewUndo(args, instance);
        }
        catch (Exception ex)
        {
            lines.Add(Tr("预览算不出来：{msg}").Replace("{msg}", Py.ExcStr(ex)));
            return Row("info", Tr("这一步现在不会执行："), lines);
        }
        if (!Py.Truthy(plan.Get("ok")))
        {
            lines.Add(Py.S(plan.Get("message")));
            return Row("info", Tr("这一步现在不会执行："), lines);
        }
        bool force = Py.S(plan.Get("conflict_mode")) == "force";
        // force 放最前面、单独一行:它会丢掉玩家后来的改动,用户必须一眼看到
        if (force)
        {
            long overwrites = Py.Int(Py.Or(plan.Get("overwrites"), 0L));
            lines.Add(overwrites > 0
                ? Tr("⚠ 强制覆盖：会盖掉回滚之后又改过的 {n} 处（方块 {blocks} 处、实体区块 {entities} 个、玩家数据文件 {files} 个），这些后来的改动会丢失")
                    .Replace("{n}", overwrites.ToString())
                    .Replace("{blocks}", Py.Str(Py.Or(plan.Get("overwrite_blocks"), 0L)))
                    .Replace("{entities}", Py.Str(Py.Or(plan.Get("overwrite_entities"), 0L)))
                    .Replace("{files}", Py.Str(Py.Or(plan.Get("overwrite_files"), 0L)))
                : Tr("强制覆盖模式：目前没有发现回滚之后又改过的地方"));
            long refused = Py.Int(Py.Or(plan.Get("force_refused"), 0L));
            if (refused > 0)
            {
                lines.Add(Tr("⚠ 其中 {n} 处来自日志不完整的会话，不允许强制覆盖，仍按跳过处理").Replace("{n}", refused.ToString()));
            }
        }
        lines.Add(Tr("写回：方块 {blocks} 块、实体区块 {entities} 个、玩家数据文件 {files} 个")
            .Replace("{blocks}", Py.Str(plan.Get("writes")))
            .Replace("{entities}", Py.Str(plan.Get("entity_writes")))
            .Replace("{files}", Py.Str(plan.Get("file_writes"))));
        lines.Add(Tr("已是目标状态 {done} 处；冲突 {conflicts} 处（方块 {blocks}、实体区块 {entities}、玩家数据文件 {files}）")
            .Replace("{done}", Py.Str(plan.Get("already_done")))
            .Replace("{conflicts}", Py.Str(plan.Get("conflicts")))
            .Replace("{blocks}", Py.Str(Py.Or(plan.Get("block_conflicts"), 0L)))
            .Replace("{entities}", Py.Str(Py.Or(plan.Get("entity_conflicts"), 0L)))
            .Replace("{files}", Py.Str(Py.Or(plan.Get("file_conflicts"), 0L))));
        lines.Add(Tr("受影响区块：{n}").Replace("{n}", Py.Str(plan.Get("affected_chunks"))));
        lines.Add(force
            ? Tr("冲突处理：连冲突一起覆盖（玩家后来的改动会被盖掉）")
            : Tr("冲突处理：跳过冲突，不覆盖玩家后来的改动"));
        AddPlayerDataLines(lines, Py.ListOr(plan.Get("player_data")));
        lines.Add(Tr("回滚前先整档备份到：{dir}").Replace("{dir}", Py.S(plan.Get("backup_dir"))));
        lines.Add(Tr("回滚会登记一次「回滚」会话，之后可以撤销"));
        lines.Add(TimeMachineTools.GameRunningProbe()
            ? Tr("⚠ 检测到这个实例的游戏正在运行：现在执行会被拒绝，请先退出游戏")
            : Tr("游戏运行中会失败：请先退出游戏"));
        if (Py.S(plan.Get("confidence")) == "Low")
        {
            lines.Add(Tr("这批操作是自动识别/未记录的变化（置信度 Low），确认前请向用户说明"));
        }
        string version = Py.S(plan.Get("version"));
        string head = name == "undo_rollback"
            ? (version.Length > 0
                ? Tr("将撤销最近一次回滚（会话 {id}，存档「{world}」，版本 {version} 的隔离目录）：")
                : Tr("将撤销最近一次回滚（会话 {id}，存档「{world}」）：")).Replace("{id}", Py.S(plan.Get("undone_session")))
            : (version.Length > 0
                ? Tr("将回滚 {n} 个操作（存档「{world}」，版本 {version} 的隔离目录）：")
                : Tr("将回滚 {n} 个操作（存档「{world}」）：")).Replace("{n}", Py.Str(Py.ListOr(plan.Get("operations")).Count));
        head = head.Replace("{world}", Py.S(plan.Get("world"))).Replace("{version}", version);
        return Row("summary", head, lines);
    }

    /// <summary>D-P1-7:动到玩家数据(背包 / level.dat / 进度 / 统计)时单独提示。</summary>
    private static void AddPlayerDataLines(List<string> lines, List<object> playerData)
    {
        var parts = new List<string>();
        bool level = false;
        foreach (object raw in playerData)
        {
            if (raw is not PyDict row)
            {
                continue;
            }
            string n = Py.Str(Py.Or(row.Get("files"), 0L));
            switch (Py.S(row.Get("kind")))
            {
                case "playerdata":
                    parts.Add(Tr("背包与位置 {n} 个文件").Replace("{n}", n));
                    break;
                case "level":
                    level = true;
                    parts.Add("level.dat");
                    break;
                case "advancements":
                    parts.Add(Tr("进度 {n} 个文件").Replace("{n}", n));
                    break;
                case "stats":
                    parts.Add(Tr("统计 {n} 个文件").Replace("{n}", n));
                    break;
                default:
                    parts.Add(Py.S(row.Get("kind")) + " × " + n);
                    break;
            }
        }
        if (parts.Count == 0)
        {
            return;
        }
        lines.Add(Tr("⚠ 会改写玩家数据：{list}——玩家的背包、位置等会回到当时的状态").Replace("{list}", string.Join("、", parts)));
        if (level)
        {
            lines.Add(Tr("level.dat 里存着单人存档房主的背包与位置，也包含世界设置（时间、天气、游戏规则）"));
        }
    }

    private static PyDict Row(string kind, string head, List<string> lines)
        => PyDict.Of("kind", kind, "head", head, "lines", lines.Cast<object>().ToList(), "too_large", false);
}
