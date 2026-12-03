// 时光机「AI 助手」：回复解析 + 一次真实请求路径（假模型，不联网）。
// 解析这层要够皮实：模型会包 ```json 的壳、会先讲两句，界面只收到一个结论；
// 请求这层只验「候选真的发给了模型」和「回复里的 id 原样带回」，选不选得对是模型的事。
using System;
using System.Collections.Generic;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Tests.Ai5T;
using Xunit;

namespace TipCL.Tests.Core.TimeMachine;

[Collection(GlobalStateCollection.Name)]
public class TimeMachineAiTests
{
    [Fact]
    public void Parse_ReadsPlainJson()
    {
        TimeMachineSuggestion s = TimeMachineAi.Parse("{\"operations\":[\"op-a\",\"op-b\"],\"reason\":\"只撤房子\"}");
        Assert.Equal(new[] { "op-a", "op-b" }, s.OperationIds);
        Assert.Equal("只撤房子", s.Reason);
    }

    [Fact]
    public void Parse_SkipsCodeFenceAndSmallTalk()
    {
        TimeMachineSuggestion s = TimeMachineAi.Parse(
            "好的，我看看：\n```json\n{\"operations\":[\"op-a\"],\"reason\":\"农田不动\"}\n```\n需要我继续吗？");
        Assert.Equal(new[] { "op-a" }, s.OperationIds);
        Assert.Equal("农田不动", s.Reason);
    }

    [Fact]
    public void Parse_DedupesAndDropsEmptyIds()
    {
        TimeMachineSuggestion s = TimeMachineAi.Parse("{\"operations\":[\"op-a\",\"\",\"  \",\"op-a\"],\"reason\":\"\"}");
        Assert.Equal(new[] { "op-a" }, s.OperationIds);
    }

    [Fact]
    public void Parse_NonJsonBecomesNoSelectionWithRawReason()
    {
        TimeMachineSuggestion s = TimeMachineAi.Parse("我不确定你指的是哪一个房子。");
        Assert.Empty(s.OperationIds);
        Assert.Contains("不确定", s.Reason);
        Assert.Contains("不确定", s.Raw);
    }

    [Fact]
    public void Parse_EmptyObjectGivesEmptySelection()
    {
        TimeMachineSuggestion s = TimeMachineAi.Parse("{\"operations\":[],\"reason\":\"候选里没有\"}");
        Assert.Empty(s.OperationIds);
        Assert.Equal("候选里没有", s.Reason);
    }

    [Fact]
    public void Suggest_SendsCandidatesAndReturnsIds()
    {
        using var model = new FakeModel().Install();
        model.Script(FakeReply.Say("{\"operations\":[\"s1/op2\"],\"reason\":\"那是房子\"}"));

        string candidates = PyJson.Dumps(new List<object>
        {
            PyDict.Of("id", "s1/op1", "name", "农田 · 耕地", "category", "农业", "blocks", 192, "dimension", "主世界"),
            PyDict.Of("id", "s1/op2", "name", "建造 · 橡木木板为主", "category", "建筑", "blocks", 400, "dimension", "主世界"),
        }, null, ensureAscii: false);

        TimeMachineSuggestion s = TimeMachineAi.Suggest("把昨天盖的房子撤了", candidates, default);

        Assert.Equal(new[] { "s1/op2" }, s.OperationIds);
        Assert.Equal("那是房子", s.Reason);
        FakeRequest req = Assert.Single(model.OnceRequests);
        Assert.Contains("把昨天盖的房子撤了", req.LastUserText);
        Assert.Contains("s1/op1", req.LastUserText);
        Assert.Contains("建造 · 橡木木板为主", req.LastUserText);
    }

    [Fact]
    public void Suggest_CancelledTokenThrows()
    {
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => TimeMachineAi.Suggest("撤房子", "[]", cts.Token));
    }

    [Fact]
    public void ConfigKey_IsStable()
    {
        Assert.Equal("timemachine.ai", TimeMachineAi.ConfigKey);
    }
}
