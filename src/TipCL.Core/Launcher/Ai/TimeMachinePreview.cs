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
        lines.Add(Tr("写回 {n} 块；已是目标状态 {done} 块；冲突 {conflicts} 处")
            .Replace("{n}", Py.Str(plan.Get("writes")))
            .Replace("{done}", Py.Str(plan.Get("already_done")))
            .Replace("{conflicts}", Py.Str(plan.Get("conflicts"))));
        lines.Add(Tr("受影响区块：{n}").Replace("{n}", Py.Str(plan.Get("affected_chunks"))));
        lines.Add(Py.S(plan.Get("conflict_mode")) == "force"
            ? Tr("冲突处理：连冲突一起覆盖（玩家后来的改动会被盖掉）")
            : Tr("冲突处理：跳过冲突，不覆盖玩家后来的改动"));
        lines.Add(Tr("回滚前先整档备份到：{dir}").Replace("{dir}", Py.S(plan.Get("backup_dir"))));
        lines.Add(Tr("回滚会登记一次「回滚」会话，之后可以撤销"));
        lines.Add(Tr("游戏运行中会失败：请先退出游戏"));
        if (Py.S(plan.Get("confidence")) == "Low")
        {
            lines.Add(Tr("这批操作是自动识别/未记录的变化（置信度 Low），确认前请向用户说明"));
        }
        string head = name == "undo_rollback"
            ? Tr("将撤销最近一次回滚（会话 {id}）：").Replace("{id}", Py.S(plan.Get("undone_session")))
            : Tr("将回滚 {n} 个操作（存档「{world}」）：")
                .Replace("{n}", Py.Str(Py.ListOr(plan.Get("operations")).Count))
                .Replace("{world}", Py.S(plan.Get("world")));
        return Row("summary", head, lines);
    }

    private static PyDict Row(string kind, string head, List<string> lines)
        => PyDict.Of("kind", kind, "head", head, "lines", lines.Cast<object>().ToList(), "too_large", false);
}
