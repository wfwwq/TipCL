// i18n:ignore-file —— 本文件的中文是给模型的提示词与解析兜底，不面向界面。
//
// 时光机 · AI 选操作（界面上的「AI 助手」开关）。
//
// 只做一件事：把时间线里的候选操作和用户一句话一起发给模型，拿回「要回滚哪几个」。
// 模型没有写存档的能力 —— 它只回 id 与理由，真正的回滚仍走界面上的确认卡，
// 所以这一层出错最坏是「选错操作」，不会自己动存档。
//
// 候选操作由界面组装成 JSON（id / 名字 / 类别 / 块数 / 维度 / 时间），这里只管发请求与解析。
using System;
using System.Collections.Generic;
using System.Threading;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>模型给出的选择结果。<see cref="Raw"/> 是原始回复，解析失败时界面直接把 <see cref="Reason"/> 显示出来。</summary>
public sealed class TimeMachineSuggestion
{
    public List<string> OperationIds = new List<string>();
    public string Reason = "";
    public string Raw = "";
}

/// <summary>「AI 助手」：一句话 → 勾选哪些操作。</summary>
public static class TimeMachineAi
{
    /// <summary>开关状态存在 config.json，由时光机界面独占（auto / off）。</summary>
    public const string ConfigKey = "timemachine.ai";

    // 提示词刻意写死「只回 JSON / 只能从候选里挑 / 拿不准就空」：
    // 模型多挑一个操作，用户看到的是确认卡上多出来的几十块，不会静默改存档。
    private const string SystemPrompt =
        "你是 Minecraft 存档「时光机」的选操作助手。用户会用一句话说他后悔了什么，"
        + "你要从给定候选操作里挑出需要回滚的那些。\n"
        + "规则：\n"
        + "1. 只能使用候选里出现过的 id，绝不编造。\n"
        + "2. 宁少勿多：拿不准、或用户的描述在候选里找不到对应操作时，返回空数组。\n"
        + "3. 只输出一个 JSON 对象，不要解释、不要 Markdown 代码块：\n"
        + "{\"operations\":[\"<id>\"],\"reason\":\"一句话中文理由，不超过 40 字\"}";

    /// <summary>问一次模型。网络/配置错误按 AIClientError 抛出，界面把消息显示给用户。</summary>
    public static TimeMachineSuggestion Suggest(string intent, string operationsJson, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        var messages = new List<object>
        {
            PyDict.Of("role", "system", "content", SystemPrompt),
            PyDict.Of("role", "user", "content", UserPrompt(intent, operationsJson)),
        };
        PyDict reply = Client.ChatOnce(Config.CONFIG.data, messages, null, 0.2, new HttpCancel());
        return Parse(Py.S(reply.Get("content")));
    }

    private static string UserPrompt(string intent, string operationsJson)
        => "用户想撤销：" + (intent ?? "").Trim() + "\n\n候选操作（JSON）：\n" + (operationsJson ?? "[]");

    /// <summary>
    /// 解析模型回复。模型偶尔会包一层 ```json 或先讲两句，所以取第一个 { 到最后一个 }。
    /// 拿不到 JSON 就当「没选出来」，把原文塞进 Reason —— 界面会原样显示，不会静默当成成功。
    /// </summary>
    public static TimeMachineSuggestion Parse(string text)
    {
        var result = new TimeMachineSuggestion { Raw = text ?? "" };
        string trimmed = (text ?? "").Trim();
        int start = trimmed.IndexOf('{');
        int end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                if (PyJson.Loads(trimmed.Substring(start, end - start + 1)) is PyDict dict)
                {
                    foreach (object raw in Py.ListOr(dict.Get("operations")))
                    {
                        string id = Py.S(raw).Trim();
                        if (id.Length > 0 && !result.OperationIds.Contains(id)) result.OperationIds.Add(id);
                    }
                    result.Reason = Py.S(dict.Get("reason")).Trim();
                }
            }
            catch (Exception)
            {
                // 不是合法 JSON：退回「没选出来」，原文给界面显示。
            }
        }
        if (result.Reason.Length == 0) result.Reason = trimmed;
        return result;
    }
}
