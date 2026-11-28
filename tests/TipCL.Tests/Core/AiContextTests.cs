// AI6-A1:真实上下文管理(窗口真源 / 每会话账本 / token 预算压缩 / 输出上限降级 / Store 保留口径)。
//
// 用例口径照任务书 §5「A1 / A2(核心)」那十条,外加 §2.4.1 的自动压缩缺陷清单:
//   1 内置网关解析出 264,192,自定义按用户值且越界夹取;
//   2 真值锚点跨轮保留(两轮之间 Used 不重复累计历史);
//   3 触发线 = 窗口 − (max_tokens + 1024);
//   4 尾部保留按 token(少量超长 vs 大量短消息);
//   5 摘要标记复用(第二次压缩不产生摘要的摘要);
//   6 切点不拆散 assistant.tool_calls + tool;
//   7 微压缩按 token 预算保留最近工具结果、省不够 2000 不生效;
//   8 反应式压缩(溢出 → 只压一次后继续;连续溢出 → 明确失败文案);
//   9 输出降级(400 + max_tokens 文案 → 用 4096 重发且记住);
//   10 Store 不再按 200 条截断;
//   11(§2.4.1)rapid_refills 不再只增不减 / 摘要失败回滚不静默丢历史 / 压完做预算校验。
//
// 端到端那几条不联网:Ai5T 的 FakeModel 走 Client.TestTransport 注入点,
// 响应体的消费路径(SSE 装配 / 非流式 JSON 解析)与生产完全同一条。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Tests.Ai5T;
using Xunit;

namespace TipCL.Tests.Core;

/// <summary>窗口真源:内置强制 258K,自定义按用户值夹取;触发线 = 窗口 − (max_tokens + 1024)。</summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class ContextWindowTests
{
    [Fact]
    public void BuiltinGatewayIsAlways258K_AndIgnoresUserSetting()
    {
        Assert.True(ContextWindow.IsBuiltin(null));
        Assert.True(ContextWindow.IsBuiltin(PyDict.Of("ai_context_window", 1000L)));
        Assert.Equal(264192, ContextWindow.BuiltinGatewayTokens);
        Assert.Equal(258L * 1024L, ContextWindow.BuiltinGatewayTokens);
        Assert.Equal(ContextWindow.BuiltinGatewayTokens, ContextWindow.Resolve(null));
        Assert.Equal(ContextWindow.BuiltinGatewayTokens, ContextWindow.Resolve(PyDict.Of("ai_context_window", 300_000L)));
        Assert.Equal(ContextWindow.BuiltinGatewayTokens,
            ContextWindow.Resolve(PyDict.Of("ai_mode", "public", "ai_context_window", 300_000L)));
        // 内置模式 + 用户设置过窗口:依然 264,192(任务书 §2.0 裁决)
        Assert.Equal(ContextWindow.BuiltinGatewayTokens, Compact.AutoConfigFromSettings(
            PyDict.Of("ai_context_window", 999_999L)).context_window);
    }

    [Fact]
    public void CustomProviderUsesUserValue_ClampedToRange()
    {
        PyDict custom(object? window) => window == null
            ? PyDict.Of("ai_mode", "custom", "ai_base_url", "https://example.test/v1")
            : PyDict.Of("ai_mode", "custom", "ai_base_url", "https://example.test/v1", "ai_context_window", window);

        Assert.Equal(200_000, ContextWindow.Resolve(custom(200_000L)));
        Assert.Equal(8192, ContextWindow.Resolve(custom(1L)));
        Assert.Equal(2000000, ContextWindow.Resolve(custom(9_999_999L)));
        // 缺省 / 填坏:204,800(用户 2026-11-28 裁决)
        Assert.Equal(204800, ContextWindow.DefaultCustomTokens);
        Assert.Equal(204800, ContextWindow.Resolve(custom(null)));
        Assert.Equal(204800, ContextWindow.Resolve(custom("abc")));
        // 说了 custom 但没地址 = 按内置走(沿用 Client.Mode 的既有口径)
        Assert.Equal(ContextWindow.BuiltinGatewayTokens,
            ContextWindow.Resolve(PyDict.Of("ai_mode", "custom", "ai_context_window", 100_000L)));
    }

    [Fact]
    public void ThresholdIsWindowMinusMaxOutputMinusMargin()
    {
        AutoConfig builtin = Compact.AutoConfigFromSettings(null);
        Assert.Equal(264192 - (8192 + 1024), Compact.AutoThreshold(builtin));
        AutoConfig custom = Compact.AutoConfigFromSettings(PyDict.Of(
            "ai_mode", "custom", "ai_base_url", "https://example.test/v1",
            "ai_context_window", 100_000L, "ai_max_tokens", 2048L));
        Assert.Equal(100_000 - (2048 + 1024), Compact.AutoThreshold(custom));
        // 尾部保留 = max(窗口 × 0.25, 4096)
        Assert.Equal(Math.Max(100_000L * 25 / 100, 4096L), custom.keep_tail_tokens);
        Assert.Equal(Math.Max(8192L * 25 / 100, 4096L), new AutoConfig { context_window = 8192 }.keep_tail_tokens);
    }

    [Fact]
    public void MaxOutputTokensIsClampedTo512_32768()
    {
        Assert.Equal(8192, Client.MaxOutputTokens(new PyDict()));
        Assert.Equal(512, Client.MaxOutputTokens(PyDict.Of("ai_max_tokens", 1L)));
        Assert.Equal(4096, Client.MaxOutputTokens(PyDict.Of("ai_max_tokens", 4096L)));
        // AI6:补上上限(原来只有下限,用户填多大都照发)
        Assert.Equal(32768, Client.MaxOutputTokens(PyDict.Of("ai_max_tokens", 999_999L)));
        // 越界值直接夹进范围(不再只保下限)
        Assert.Equal(8192, Client.MaxOutputTokens(PyDict.Of("ai_max_tokens", "abc")));
    }
}

/// <summary>每会话账本:真值锚点跨轮保留、溢出实测窗口、落盘往返。</summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class ContextLedgerTests
{
    private static List<object> History(int turns)
    {
        var msgs = new List<object> { PyDict.Of("role", "system", "content", "系统") };
        for (int i = 0; i < turns; i++)
        {
            msgs.Add(PyDict.Of("role", "user", "content", "用户第 " + i + " 句" + new string('中', 40)));
            msgs.Add(PyDict.Of("role", "assistant", "content", "回答 " + i + new string('中', 40)));
        }
        return msgs;
    }

    [Fact]
    public void ProviderAnchorSurvivesAcrossTurnsAndDoesNotRecountHistory()
    {
        string chat = "ctx-anchor-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        ContextBook.Clear();
        List<object> messages = History(6);
        ContextLedger ledger = ContextBook.For(chat).Configure(null);
        Assert.Equal("estimate", ledger.source);
        long estimated = ledger.Used(messages);
        Assert.True(estimated > 0);

        // 第一轮:provider 回真值 prompt_tokens = 5000,对应此时已发送的 13 条消息
        ledger.Observe(PyDict.Of("prompt_tokens", 5000L, "completion_tokens", 100L,
            "prompt_tokens_details", PyDict.Of("cached_tokens", 4000L)), messages.Count);
        Assert.Equal("provider_usage", ledger.source);
        Assert.Equal(5000, ledger.Used(messages));            // 有真值就用真值,不重复累计历史
        Assert.Equal(4000, ledger.cache_read);

        // 第二轮:只追加了新消息 —— Used 只多算新增的那部分(不是 5000 + 整段历史)
        messages.Add(PyDict.Of("role", "user", "content", "再来一句"));
        long second = ledger.Used(messages);
        Assert.True(second > 5000);
        Assert.True(second < 5000 + estimated, "锚点之后只该算新增消息,不该把历史重算一遍");

        // 跨轮(同一 ChatId 再取一次账本)锚点还在 —— 这是「实例每轮新建也不丢真值」的关键
        ContextLedger again = ContextBook.For(chat);
        Assert.Equal(5000, again.Used(History(6)));
        Assert.Equal(5000, again.View().base_tokens);
        ContextBook.Forget(chat);
    }

    [Fact]
    public void OverflowTeachesASmallerWindow()
    {
        string chat = "ctx-learn-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        ContextBook.Clear();
        ContextLedger ledger = ContextBook.For(chat).Configure(null);
        Assert.Equal(264192, ledger.EffectiveWindow);
        ledger.ObserveOverflow(200_000);
        Assert.Equal(180_000, ledger.learned_window);
        Assert.Equal(180_000, ledger.EffectiveWindow);      // 有效窗口 = min(解析窗口, 实测窗口)
        Assert.Equal(2000000, ContextWindow.MaxTokens);     // 不走别的口径
        ContextBook.Forget(chat);
    }

    [Fact]
    public void LedgerRoundTripsThroughTheChatRow()
    {
        string chat = "ctx-store-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        ContextBook.Clear();
        ContextLedger ledger = ContextBook.For(chat).Configure(null);
        ledger.Observe(PyDict.Of("prompt_tokens", 1234L, "completion_tokens", 7L), 5);
        PyDict saved = ContextBook.Save(chat);
        Assert.Equal(1234, Py.Int(saved.Get("anchor_tokens")));
        Assert.Equal(5, Py.Int(saved.Get("anchor_index")));

        // 换一段进程内状态:从存档行恢复
        ContextBook.Clear();
        ContextBook.Load(chat, saved);
        List<object> messages = History(2);
        Assert.Equal(1234, ContextBook.For(chat).Used(messages));
        Assert.Equal("provider_usage", ContextBook.For(chat).source);
        ContextBook.Forget(chat);
    }
    [Fact]
    public void LedgerIsPersistedIntoAiChatsJson()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ai6-ctx-" + Guid.NewGuid().ToString("N") + ".json");
        string? before = Store.StoreFileOverride;
        try
        {
            Store.StoreFileOverride = file;
            ContextBook.Clear();
            PyDict data = Store.Load();
            string chat = Py.S(((PyDict)((List<object>)data["chats"])[0])["id"]);
            ContextBook.For(chat).Configure(null).Observe(PyDict.Of("prompt_tokens", 4321L), 3);
            Store.UpsertMessages(data, chat, new List<object> { PyDict.Of("role", "user", "content", "你好") });

            // 存档里出现可选键 ctx(老存档没有这个键也照常读)
            string text = System.IO.File.ReadAllText(file);
            Assert.Contains("\"ctx\"", text);
            Assert.Contains("4321", text);
            ContextBook.Clear();
            PyDict reloaded = Store.Load();
            PyDict reloadedChat = Store.GetChat(reloaded, chat)!;
            // 锚点跨重启(重新 Load)还在;锚点对应的消息条数比现有历史多时 Used 会保守退回估算
            Assert.Equal(4321, ContextBook.For(chat).anchor_tokens);
            Assert.Equal("provider_usage", ContextBook.For(chat).source);
            Assert.NotNull(reloadedChat);
        }
        finally
        {
            Store.StoreFileOverride = before;
            ContextBook.Clear();
            if (System.IO.File.Exists(file))
            {
                System.IO.File.Delete(file);
            }
        }
    }


    [Fact]
    public void CompactionInvalidatesTheAnchor()
    {
        var ledger = new ContextLedger();
        ledger.Observe(PyDict.Of("prompt_tokens", 900L), 3);
        Assert.Equal("provider_usage", ledger.source);
        ledger.InvalidateAnchor();
        Assert.Equal("estimate", ledger.source);
        Assert.Equal(0, ledger.anchor_tokens);
    }
}

/// <summary>压缩按 token 预算:尾部保留、摘要标记复用、压完做预算校验、rapid_refills 会清零。</summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class CompactBudgetTests
{
    private static AutoConfig Config(long window, long tailTokens, long minKeep = 2) => new()
    {
        context_window = window,
        buffer_tokens = 4096 + 1024,
        keep_tail_tokens = tailTokens,
        keep_tail_min_messages = minKeep,
        min_summarizable_tokens = 200,
    };

    private static List<object> ShortMessages(int turns)
    {
        var msgs = new List<object> { PyDict.Of("role", "system", "content", "系统") };
        for (int i = 0; i < turns; i++)
        {
            msgs.Add(PyDict.Of("role", "user", "content", "问题 " + i, "id", "u" + i));
            msgs.Add(PyDict.Of("role", "assistant", "content", "回答 " + i));
        }
        return msgs;
    }

    private static List<object> HugeMessages(int count)
    {
        var msgs = new List<object> { PyDict.Of("role", "system", "content", "系统") };
        for (int i = 0; i < count; i++)
        {
            msgs.Add(PyDict.Of("role", "user", "content", "第 " + i + " 段:" + new string('中', 2000), "id", "h" + i));
        }
        return msgs;
    }

    [Fact]
    public void TailIsKeptByTokenBudgetNotByMessageCount()
    {
        // 两组:少量超长消息 vs 大量短消息,尾部预算相同(2000 token)
        var cfg = Config(200_000, 2000);
        CompactionResult huge = Compact.CompactConversation(HugeMessages(12), cfg, _ => "摘要");
        CompactionResult many = Compact.CompactConversation(ShortMessages(400), cfg, _ => "摘要");

        long hugeKept = Tokens.EstimateMessages(huge.messages.GetRange(2, huge.messages.Count - 2));
        long manyKept = Tokens.EstimateMessages(many.messages.GetRange(2, many.messages.Count - 2));
        Assert.True(hugeKept <= 2000 + 2100, "超长消息组:尾部 token 不该超过预算太多");
        Assert.True(manyKept <= 2000 + 200, "短消息组:同样受 token 预算约束");
        // 条数是**结果**,不是判据:短消息组留下的条数远远多于超长消息组
        Assert.True(many.kept_message_count > huge.kept_message_count * 3,
            $"短消息组应留更多条(many={many.kept_message_count}, huge={huge.kept_message_count})");
        Assert.True(huge.summarized_message_count > 0);
        Assert.True(many.summarized_message_count > 0);
    }

    [Fact]
    public void SecondCompactionReusesThePriorSummaryInsteadOfSummarizingItAgain()
    {
        var cfg = Config(200_000, 200, minKeep: 1);
        List<object> messages = ShortMessages(20);
        string firstInput = "";
        CompactionResult first = Compact.CompactConversation(messages, cfg, (prior, slice) =>
        {
            Assert.Equal("", prior);
            firstInput = string.Join("|", slice.Select(m => Py.S(((PyDict)m).Get("content"))));
            return "第一轮摘要";
        });
        Assert.DoesNotContain("[历史摘要]", firstInput);
        Assert.StartsWith("compact_", Py.S(((PyDict)first.messages[1]).Get("id")), StringComparison.Ordinal);

        // 再灌一些消息,压第二次:上一条摘要要作为「已有摘要」原样并进来,而不是被当成普通消息再摘要一遍
        List<object> next = new List<object>(first.messages);
        for (int i = 0; i < 20; i++)
        {
            next.Add(PyDict.Of("role", "user", "content", "后续问题 " + i));
            next.Add(PyDict.Of("role", "assistant", "content", "后续回答 " + i));
        }
        string prior = "<not-called>";
        string secondInput = "";
        CompactionResult second = Compact.CompactConversation(next, cfg, (p, slice) =>
        {
            prior = p;
            secondInput = string.Join("|", slice.Select(m => Py.S(((PyDict)m).Get("content"))));
            return "第二轮摘要";
        });

        Assert.Equal("第一轮摘要", prior);                       // 既有摘要原样并进输入
        Assert.DoesNotContain("[历史摘要]", secondInput);        // 标记本身不再作为普通消息被重摘要
        Assert.DoesNotContain("第一轮摘要", secondInput);        // 也不重复出现在新增消息里
        // 新标记里是这次摘要的正文;上一轮摘要由调用方(SummaryInput)按「已有摘要」并入,不再被重摘要
        Assert.Contains("第二轮摘要", Py.S(((PyDict)second.messages[1]).Get("content")));
        Assert.Equal("第一轮摘要", second.prior_summary);
    }

    [Fact]
    public void CompactionNarrowsTheCutWhenStillAboveTheTriggerLine()
    {
        // 触发线压得很低(窗口 3000 − 预留 5120 < 0 → 阈值 0),压完必然还在触发线以上
        var cfg = new AutoConfig
        {
            context_window = 3000,
            buffer_tokens = 5120,          // 阈值算出来是 0,压完必然还在触发线以上
            keep_tail_tokens = 40,
            keep_tail_min_messages = 2,
            min_summarizable_tokens = 200,
        };
        var calls = new List<int>();
        List<object> history = ShortMessages(60);
        CompactionResult result = Compact.CompactConversation(history, cfg, (_, slice) =>
        {
            calls.Add(slice.Count);
            return "摘要";
        });
        // 第一次按预算留了一条尾巴 → 仍在触发线以上 → 收窄切点再压一次(最多两次)
        Assert.Equal(2, calls.Count);
        Assert.True(calls[1] > calls[0], "第二次收窄尾巴,要摘要的消息应该更多");
        Assert.True(result.kept_message_count >= 2);
    }

    [Fact]
    public void RapidRefillCounterResetsSoCompactionNeverLocksUpForever()
    {
        var cfg = new AutoConfig { tool_turn_threshold = 3, max_consecutive_rapid_refills = 3 };
        var state = new CompactState { tool_turns_since_compact = 1 };
        Compact.CheckRapidRefill(state, cfg);
        Compact.CheckRapidRefill(state, cfg);
        Assert.Equal(2, state.rapid_refills);
        // 中间隔了足够多工具轮 → 不算「连续」,计数清零(旧实现只增不减 ⇒ 三次之后每次压缩都失败)
        state.tool_turns_since_compact = 10;
        Compact.CheckRapidRefill(state, cfg);
        Assert.Equal(0, state.rapid_refills);
        // 于是「压了 20 次、每次都不算快」再也不会熔断
        for (int i = 0; i < 20; i++)
        {
            state.tool_turns_since_compact = 10;
            Compact.CheckRapidRefill(state, cfg);
        }
        Assert.Equal(0, state.rapid_refills);

        // 真正连续时照样熔断
        state.tool_turns_since_compact = 1;
        Compact.CheckRapidRefill(state, cfg);
        Compact.CheckRapidRefill(state, cfg);
        Assert.Throws<RapidRefillBlocked>(() => Compact.CheckRapidRefill(state, cfg));

        // 压出余量也算「破了连击」;新回合整表重置
        Compact.NoteCompactSuccess(state, freedHeadroom: true);
        Assert.Equal(0, state.rapid_refills);
        state.consecutive_failures = 2;
        state.rapid_refills = 2;
        Compact.Reset(state);
        Assert.Equal(0, state.consecutive_failures);
        Assert.Equal(0, state.rapid_refills);
    }

    [Fact]
    public void MicrocompactKeepsRecentToolResultsByTokenBudget()
    {
        var msgs = new List<object> { PyDict.Of("role", "system", "content", "系统") };
        for (int i = 0; i < 6; i++)
        {
            msgs.Add(PyDict.Of("role", "assistant", "content", "调用 " + i,
                "tool_calls", new List<object> { PyDict.Of("id", "c" + i, "type", "function",
                    "function", PyDict.Of("name", "list_instances", "arguments", "{}")) }));
            msgs.Add(PyDict.Of("role", "tool", "tool_call_id", "c" + i, "name", "list_instances",
                "content", "结果 " + i + ":" + new string('中', 1000)));
        }
        var cfg = new MicroConfig { threshold_tokens = 1, keep_tool_tokens = 1200, min_token_savings = 2000 };
        MicroResult result = Compact.Microcompact(msgs, cfg, idleSeconds: 0);

        Assert.Equal("applied", result.decision_reason);
        Assert.True(result.tokens_saved >= 2000);
        int keptTools = result.messages.Count(m => m is PyDict d
            && Py.S(d.Get("role")) == "tool" && Py.S(d.Get("content")) != Compact.Placeholder);
        Assert.True(keptTools >= 1, "至少保留最近 1 条工具结果");
        Assert.True(keptTools < 8, "不是一条都不清");
        long keptTokens = Tokens.EstimateMessages(result.messages.Where(m => m is PyDict d
            && Py.S(d.Get("role")) == "tool" && Py.S(d.Get("content")) != Compact.Placeholder).ToList());
        Assert.True(keptTokens <= 1200 + 1100, $"保留的最近工具结果该在预算内(实际 {keptTokens})");
        // 省不够 2000 就不动手
        MicroResult cheap = Compact.Microcompact(msgs, new MicroConfig
        {
            threshold_tokens = 1,
            keep_tool_tokens = 100_000,
            min_token_savings = 2000,
        }, 0);
        Assert.NotEqual("applied", cheap.decision_reason);
    }

    [Fact]
    public void MicroConfigFromSettingsFollowsWindowAndReserve()
    {
        MicroConfig micro = Compact.MicroConfigFromSettings(PyDict.Of(
            "ai_mode", "custom", "ai_base_url", "https://example.test/v1",
            "ai_context_window", 100_000L, "ai_max_tokens", 4096L));
        // 保留最近工具结果的 token 预算 = max(4096, 窗口 / 20)
        Assert.Equal(Math.Max(4096L, 100_000L / 20), micro.keep_tool_tokens);
        Assert.NotNull(micro.threshold_tokens);
        Assert.True(micro.threshold_tokens!.Value >= 4000);
    }
}

/// <summary>Store 的保留口径:从「200 条」改成 token 预算 + 2000 条硬上限。</summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class StoreHistoryBudgetTests
{
    [Fact]
    public void ShortHistoriesAreNeverTruncatedByMessageCount()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ai6-store-" + Guid.NewGuid().ToString("N") + ".json");
        string? before = Store.StoreFileOverride;
        try
        {
            Store.StoreFileOverride = file;
            PyDict data = Store.Load();
            string chatId = Py.S(((PyDict)((List<object>)data["chats"])[0])["id"]);
            var msgs = new List<object>();
            for (int i = 0; i < 300; i++)
            {
                msgs.Add(PyDict.Of("role", i % 2 == 0 ? "user" : "assistant", "content", "短消息 " + i));
            }
            Store.UpsertMessages(data, chatId, msgs);
            PyDict reloaded = Store.Load();
            PyDict chat = Store.GetChat(reloaded, chatId)!;
            // 旧口径:300 条会被砍到 200 条
            Assert.Equal(300, Py.ListOr(chat.Get("messages")).Count);
        }
        finally
        {
            Store.StoreFileOverride = before;
            if (System.IO.File.Exists(file))
            {
                System.IO.File.Delete(file);
            }
        }
    }

    [Fact]
    public void LongHistoriesAreTrimmedByTokenBudget()
    {
        string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ai6-store-" + Guid.NewGuid().ToString("N") + ".json");
        string? before = Store.StoreFileOverride;
        try
        {
            Store.StoreFileOverride = file;
            PyDict data = Store.Load();
            string chatId = Py.S(((PyDict)((List<object>)data["chats"])[0])["id"]);
            var msgs = new List<object>();
            for (int i = 0; i < 40; i++)
            {
                msgs.Add(PyDict.Of("role", i % 2 == 0 ? "user" : "assistant", "content", new string('中', 20000)));
            }
            Store.UpsertMessages(data, chatId, msgs);
            PyDict reloaded = Store.Load();
            PyDict chat = Store.GetChat(reloaded, chatId)!;
            List<object> kept = Py.ListOr(chat.Get("messages"));
            Assert.True(kept.Count < 40, "超预算的长消息要按 token 砍");
            Assert.True(Tokens.EstimateMessages(kept) <= Store.MaxHistoryTokens + 20000,
                $"砍完该落在预算内(实际 {Tokens.EstimateMessages(kept)})");
            Assert.True(kept.Count >= 1);
        }
        finally
        {
            Store.StoreFileOverride = before;
            if (System.IO.File.Exists(file))
            {
                System.IO.File.Delete(file);
            }
        }
    }
}

/// <summary>
/// 端到端(假模型注入点,不联网):输出上限降级、反应式压缩只压一次、摘要失败回滚不丢历史。
/// 走的是 Client.TestTransport → 生产的 SSE 装配 / 非流式解析同一条路径。
/// </summary>
[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class AiAgentContextTests : IDisposable
{
    private readonly Dictionary<string, object?> _before = new();

    public AiAgentContextTests()
    {
        foreach (string key in new[]
                 {
                     "ai_mode", "ai_base_url", "ai_model", "ai_api_key", "ai_max_rounds",
                     "ai_context_window", "ai_max_tokens", "ai_fallback_model",
                 })
        {
            _before[key] = Config.CONFIG.Get(key);
        }
        Config.CONFIG.Set("ai_mode", "custom");
        Config.CONFIG.Set("ai_base_url", "https://fake.test/v1");
        Config.CONFIG.Set("ai_model", "fake-model");
        Config.CONFIG.Set("ai_api_key", "test-key");
        Config.CONFIG.Set("ai_max_rounds", 4L);
        Config.CONFIG.Set("ai_fallback_model", "");
        Config.CONFIG.Set("ai_max_tokens", 8192L);
        Client.ResetOutputLadder();
    }

    public void Dispose()
    {
        foreach (KeyValuePair<string, object?> item in _before)
        {
            Config.CONFIG.Set(item.Key, item.Value!);
        }
        Client.ResetOutputLadder();
        ContextBook.Clear();
    }

    private static AiAgent Agent(List<AiAgentEvent> events, string chatId) => new(new ToolRunner(new FakeBackend()), ev =>
    {
        lock (events)
        {
            events.Add(ev);
        }
    })
    {
        ChatId = chatId,
        MaxRounds = 2,
        ToolsEnabled = false,
    };

    [Fact]
    public async Task OutputLimitRejection_StepsDownTo4096AndRemembersIt()
    {
        using var model = new FakeModel().Install();
        model.Script(
            FakeReply.Http(400, "max_tokens: 8192 is too large for this model"),
            FakeReply.Say("降级之后答上了"));

        var events = new List<AiAgentEvent>();
        string chat = "ai6-degrade-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        var messages = new List<object>
        {
            PyDict.Of("role", "system", "content", "系统"),
            PyDict.Of("role", "user", "content", "你好"),
        };
        AiAgent first = Agent(events, chat);
        await first.RunAsync(messages, "default", CancellationToken.None);

        Assert.Equal(2, model.StreamRequests.Count);                      // 第一次 400,降级后重发一次
        Assert.Equal(8192, Py.Int(model.StreamRequests[0].Body.Get("max_tokens")));
        Assert.Equal(4096, Py.Int(model.StreamRequests[1].Body.Get("max_tokens")));
        Assert.Contains(events, e => e.Kind == "status" && e.Text.Contains("4096"));
        Assert.Equal(StopReason.NO_TOOL_CALL, first.stop_reason);

        // 记住:下一次请求(新的 agent 实例)直接用 4096
        using var model2 = new FakeModel().Install();
        model2.Script(FakeReply.Say("第二次也走 4096"));
        var again = new List<object>
        {
            PyDict.Of("role", "system", "content", "系统"),
            PyDict.Of("role", "user", "content", "再来"),
        };
        await Agent(new List<AiAgentEvent>(), chat + "-2").RunAsync(again, "default", CancellationToken.None);
        Assert.Equal(4096, Py.Int(model2.StreamRequests[0].Body.Get("max_tokens")));
    }

    [Fact]
    public async Task ContextOverflowForcesOneCompactionThenRetries()
    {
        using var model = new FakeModel().Install();
        model.Script(
            FakeReply.Fail("This model's maximum context length is 8192 tokens (context_length_exceeded)"),
            FakeReply.Say("历史摘要正文"),                 // 非流式:摘要请求
            FakeReply.Say("压缩之后答上了"));                // 重发该轮

        // 上游真实窗口比配置的小(reactive 的典型场景):配置 100k ⇒ 自动压缩不触发,
        // 但尾部预算 25k < 历史 36k ⇒ 反应式压缩确实要摘要一次。
        Config.CONFIG.Set("ai_context_window", 100_000L);
        Config.CONFIG.Set("ai_max_tokens", 512L);
        var events = new List<AiAgentEvent>();
        string chat = "ai6-react-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        var messages = new List<object> { PyDict.Of("role", "system", "content", "系统") };
        for (int i = 0; i < 6; i++)
        {
            messages.Add(PyDict.Of("role", "user", "content", "历史问题 " + i + new string('中', 6000), "id", "u" + i));
        }
        messages.Add(PyDict.Of("role", "user", "content", "今天问什么"));

        AiAgent agent = Agent(events, chat);
        await agent.RunAsync(messages, "default", CancellationToken.None);

        Assert.Equal(StopReason.NO_TOOL_CALL, agent.stop_reason);          // 不是失败
        Assert.Equal("压缩之后答上了", agent.LastText);
        Assert.Single(model.OnceRequests);                                 // 摘要只请求了一次
        Assert.Contains(events, e => e.Kind == "compact");
        // 被摘要的历史消息不再逐条留在上下文里(压成了 [历史摘要] 那一条)
        // 溢出实测出的更小窗口落在账本上,下一次触发线随之下降
        Assert.True(ContextBook.For(chat).learned_window > 0);
    }

    [Fact]
    public async Task EmptySummaryRollsBackAndKeepsTheWholeHistory()
    {
        using var model = new FakeModel().Install();
        model.Script(
            FakeReply.Fail("This model's maximum context length is 8192 tokens (context_length_exceeded)"),
            FakeReply.Say("   "),                       // 摘要为空 → 必须回滚(不许静默丢历史)
            FakeReply.Say("回滚之后仍然答上了"));

        Config.CONFIG.Set("ai_context_window", 100_000L);
        Config.CONFIG.Set("ai_max_tokens", 512L);
        var events = new List<AiAgentEvent>();
        string chat = "ai6-rollback-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        var messages = new List<object> { PyDict.Of("role", "system", "content", "系统") };
        for (int i = 0; i < 6; i++)
        {
            messages.Add(PyDict.Of("role", "user", "content", "历史问题 " + i + new string('中', 6000), "id", "u" + i));
        }
        messages.Add(PyDict.Of("role", "user", "content", "今天问什么"));
        int before = messages.Count;
        Assert.True(before > 1);

        AiAgent agent = Agent(events, chat);
        await agent.RunAsync(messages, "default", CancellationToken.None);

        // 历史一条都没丢:没有 [历史摘要] 标记,原消息都还在
        Assert.DoesNotContain(messages, m => m is PyDict d && Py.S(d.Get("id")).StartsWith("compact_"));
        for (int i = 0; i < 6; i++)
        {
            Assert.Contains(messages, m => m is PyDict d && Py.S(d.Get("content")).StartsWith("历史问题 " + i));
        }
        Assert.True(messages.Count >= before, "回滚不能丢消息");
        // 失败文案是用户看得懂的那一句(不是上游报文)
        Assert.Contains(events, e => e.Kind == "error" && e.Text.Contains("窗口可能设得比模型真实窗口大"));
    }

    [Fact]
    public async Task AutoCompactionFailureRollsBackAndTellsTheUser()
    {
        using var model = new FakeModel().Install();
        model.Script(
            FakeReply.Say("   "),                 // 摘要为空 → 自动压缩必须回滚
            FakeReply.Say("回滚之后照常回答"));

        Config.CONFIG.Set("ai_context_window", 3000L);   // 自定义小窗口:阈值 = 3000 − (512+1024) = 1464
        Config.CONFIG.Set("ai_max_tokens", 512L);

        var events = new List<AiAgentEvent>();
        string chat = "ai6-autorollback-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        var messages = new List<object> { PyDict.Of("role", "system", "content", "系统") };
        for (int i = 0; i < 6; i++)
        {
            messages.Add(PyDict.Of("role", "user", "content", "历史问题 " + i + new string('中', 1500), "id", "u" + i));
        }
        messages.Add(PyDict.Of("role", "user", "content", "今天问什么"));

        AiAgent agent = Agent(events, chat);
        await agent.RunAsync(messages, "default", CancellationToken.None);

        // 压缩失败:历史一条不丢(没有摘要标记,原消息都还在),用户看得到状态行
        Assert.DoesNotContain(messages, m => m is PyDict d && Py.S(d.Get("id")).StartsWith("compact_"));
        Assert.Equal(6, messages.Count(m => m is PyDict d && Py.S(d.Get("content")).StartsWith("历史问题 ")));
        Assert.Contains(events, e => e.Kind == "status" && e.Text.Contains("压缩失败"));
        Assert.Equal(StopReason.NO_TOOL_CALL, agent.stop_reason);
    }
}
