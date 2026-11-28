using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests;

/// <summary>
/// AI6-A2:真实上下文管理(Windows 树)。
/// 覆盖:窗口唯一真源 / 每会话账本(provider 真值跨轮跨重启)/ 触发线 = 窗口 − 预留 /
/// 尾部保留按 token / 摘要标记复用 / 切点不拆散 tool_calls / 微压缩 token 预算 /
/// 熔断计数复位 / 输出上限降级阶梯 / Store 的 token 预算截断。
/// </summary>
public class AiContextTests
{
	private static PyDict CustomSettings(long window = 0L, long maxTokens = 0L)
	{
		PyDict s = PyDict.Of("ai_mode", "custom", "ai_base_url", "https://ctx-tests.invalid/v1", "ai_model", "ctx-model");
		if (window > 0L)
		{
			s["ai_context_window"] = window;
		}
		if (maxTokens > 0L)
		{
			s["ai_max_tokens"] = maxTokens;
		}
		return s;
	}

	private static List<object> Texts(int n, int chars, int start = 0)
	{
		List<object> l = new List<object>();
		for (int i = 0; i < n; i++)
		{
			l.Add(PyDict.Of("role", ((i % 2 == 0) ? "user" : "assistant"), "content", new string('字', chars) + "m" + (start + i)));
		}
		return l;
	}

	private static string Role(object m)
	{
		return Py.S(((PyDict)m).Get("role"));
	}

	// ——————————————— 1 窗口唯一真源 ———————————————

	[Fact]
	public void BuiltinGatewayAlwaysForces258K()
	{
		// 264,192 = 258 × 1024,用户填什么都不作数
		Assert.Equal(264192L, ContextWindow.BuiltinGatewayTokens);
		Assert.Equal(264192L, ContextWindow.Resolve(PyDict.Of("ai_mode", "builtin", "ai_context_window", 999L)));
		Assert.Equal(264192L, ContextWindow.Resolve(PyDict.Of("ai_mode", "builtin", "ai_context_window", 2000000L)));
		Assert.Equal(264192L, ContextWindow.Resolve(PyDict.Of("ai_mode", "public", "ai_context_window", 131072L)));
	}

	[Fact]
	public void CustomWindowUsesUserValueAndClamps()
	{
		// 自定义:用户填的生效
		Assert.Equal(200000L, ContextWindow.Resolve(CustomSettings(200000L)));
		// 没填 → 200 × 1024
		Assert.Equal(204800L, ContextWindow.DefaultCustomTokens);
		Assert.Equal(204800L, ContextWindow.Resolve(CustomSettings()));
		// 越界夹取
		Assert.Equal(8192L, ContextWindow.Resolve(CustomSettings(1000L)));
		Assert.Equal(2000000L, ContextWindow.Resolve(CustomSettings(5000000L)));
		Assert.Equal(204800L, ContextWindow.Resolve(CustomSettings(-5L)));
		// custom 但没填地址 → 按内置走(与 Client.Mode 同一口径)
		Assert.Equal(264192L, ContextWindow.Resolve(PyDict.Of("ai_mode", "custom", "ai_base_url", "", "ai_context_window", 131072L)));
		// 旧常量符号指向同一份真源
		Assert.Equal(ContextWindow.DefaultCustomTokens, Compact.DEFAULT_CONTEXT_WINDOW);
		Assert.Equal(ContextWindow.MinTokens, Compact.MIN_CONTEXT_WINDOW);
		Assert.Equal(ContextWindow.MaxTokens, Compact.MAX_CONTEXT_WINDOW);
	}

	// ——————————————— 2 账本:真值锚点跨轮 / 跨重启 ———————————————

	[Fact]
	public void ProviderAnchorSurvivesTurnsAndRestart()
	{
		ContextBook.Clear();
		string cid = "ai6-ctx-anchor-" + Guid.NewGuid().ToString("N").Substring(0, 6);
		ContextLedger ledger = ContextBook.For(cid);
		ledger.Configure(CustomSettings(200000L, 8192L));
		Assert.Equal(200000L, ledger.EffectiveWindow);
		Assert.Equal(8192L + ContextLedger.ReserveMargin, ledger.reserve);
		List<object> messages = Texts(10, 40);
		long estimated = ledger.Used(messages);
		Assert.Equal("estimate", ledger.source);
		// provider 回传真值
		ledger.Observe(PyDict.Of("prompt_tokens", 40000L, "completion_tokens", 120L, "prompt_tokens_details", PyDict.Of("cached_tokens", 3000L)), messages.Count);
		Assert.Equal(40000L, ledger.anchor_tokens);
		Assert.Equal((long)messages.Count, ledger.anchor_index);
		Assert.Equal("provider_usage", ledger.source);
		Assert.Equal(3000L, ledger.cached_tokens);
		// 同一段消息:用真值,不再整段估算
		Assert.Equal(40000L, ledger.Used(messages));
		// 追加 2 条新消息:只累加新增部分(以前会拿整段 messages 再估一遍,越滚越大)
		messages.AddRange(Texts(2, 40, 100));
		long grew = ledger.Used(messages) - 40000L;
		Assert.True(grew > 0L && grew < 500L, "两条短消息只该累加几十个 token,实际 " + grew + "(原估算是 " + estimated + ")");
		// 落盘 → 清内存 → 恢复:锚点还在(跨重启不丢)
		PyDict saved = ContextBook.Save(cid);
		Assert.NotNull(saved);
		ContextBook.Clear();
		Assert.Null(ContextBook.Peek(cid));
		ContextBook.Load(cid, saved);
		ContextLedger back = ContextBook.For(cid);
		Assert.Equal(40000L, back.anchor_tokens);
		Assert.Equal(10L, back.anchor_index);
		Assert.Equal("provider_usage", back.source);
		Assert.Equal(40000L, back.Used(messages.GetRange(0, 10)));
		// 溢出实测会压小有效窗口
		back.ObserveOverflow(100000L);
		Assert.Equal(90000L, back.learned_window);
		Assert.Equal(90000L, back.EffectiveWindow);
		// 老存档没有 ctx 键也不炸
		ContextBook.Clear();
		ContextBook.Load("ai6-ctx-noc-ctx", null);
		Assert.Null(ContextBook.Peek("ai6-ctx-noc-ctx"));
		ContextBook.Load("ai6-ctx-empty", new PyDict());
		Assert.Null(ContextBook.Peek("ai6-ctx-empty"));
		ContextBook.For("ai6-ctx-empty").Configure(CustomSettings());
		Assert.Equal(204800L, ContextBook.For("ai6-ctx-empty").EffectiveWindow);
		ContextBook.Clear();
	}

	// ——————————————— 3 触发线 = 窗口 − (max_tokens + 1024) ———————————————

	[Fact]
	public void TriggerLineIsWindowMinusOutputReserve()
	{
		AutoConfig cfg = Compact.AutoConfigFromSettings(CustomSettings(200000L, 8192L));
		Assert.Equal(200000L, cfg.context_window);
		Assert.Equal(8192L + 1024L, cfg.buffer_tokens);
		Assert.Equal(200000L - 8192L - 1024L, Compact.AutoThreshold(cfg));
		// 内置网关:窗口 264,192
		AutoConfig builtin = Compact.AutoConfigFromSettings(PyDict.Of("ai_mode", "builtin", "ai_max_tokens", 8192L));
		Assert.Equal(264192L, builtin.context_window);
		Assert.Equal(264192L - 8192L - 1024L, Compact.AutoThreshold(builtin));
		// 输出上限按 512–32768 夹取
		Assert.Equal(32768L, Compact.AutoConfigFromSettings(CustomSettings(0L, 999999L)).buffer_tokens - 1024L);
		Assert.Equal(512L, Compact.AutoConfigFromSettings(CustomSettings(0L, 1L)).buffer_tokens - 1024L);
	}

	[Fact]
	public void AutocompactUsesTokensNotMessageCount()
	{
		ContextBook.Clear();
		AutoConfig cfg = Compact.AutoConfigFromSettings(CustomSettings(8192L, 512L));
		string cid = "ai6-ctx-auto-" + Guid.NewGuid().ToString("N").Substring(0, 6);
		ContextLedger ledger = ContextBook.For(cid);
		ledger.Configure(CustomSettings(8192L, 512L));
		CompactState cstate = new CompactState();
		// 6 条超长消息:条数很少,但 token 已越过触发线 → 该压
		// (旧代码有「非 system 条数 < keep_recent_messages + 2 就不压」的门槛,这里会被放过)
		(bool, string) over = Compact.ShouldAutocompact(Texts(6, 4000), cfg, cstate, ledger);
		Assert.True(over.Item1, "六条超长消息已越过触发线,应当压缩(原因:" + over.Item2 + ")");
		// 大量短消息、远低于触发线 → 不压
		(bool, string) under = Compact.ShouldAutocompact(Texts(60, 2), cfg, cstate, ledger);
		Assert.False(under.Item1);
		Assert.Equal("below_threshold", under.Item2);
		// 熔断:连续失败到上限后不再压
		cstate.consecutive_failures = cfg.max_consecutive_failures;
		(bool, string) broken = Compact.ShouldAutocompact(Texts(6, 4000), cfg, cstate, ledger);
		Assert.False(broken.Item1);
		Assert.Equal("circuit_breaker", broken.Item2);
		ContextBook.Clear();
	}

	// ——————————————— 4 尾部保留按 token,不按条数 ———————————————

	[Fact]
	public void TailKeepFollowsTokenBudgetNotMessageCount()
	{
		// 小窗口:keep_tail_tokens = max(8192 × 0.25, 4096) = 4096
		AutoConfig cfg = Compact.AutoConfigFromSettings(CustomSettings(8192L, 8192L));
		Assert.Equal(4096L, Compact.KeepTailTokens(cfg));
		// 少量超长消息:每条约 2,049 token → 只留 4 条(keep_tail_min_messages 兜底)
		List<object> longs = Texts(10, 2048);
		Compact._split_cut(longs, cfg, out List<object> toLong, out List<object> keptLong);
		Assert.True(toLong.Count > 0);
		Assert.Equal(4, keptLong.Count);
		// 大量短消息:总 token 远小于预算 → 全留(旧口径按 6 条砍,这里不该砍)
		List<object> shorts = Texts(100, 20);
		Compact._split_cut(shorts, cfg, out List<object> toShort, out List<object> keptShort);
		Assert.Empty(toShort);
		Assert.Equal(100, keptShort.Count);
		Assert.True(keptShort.Count > keptLong.Count);
		Assert.True(Tokens.EstimateMessages(keptShort) <= 4096L);
	}

	// ——————————————— 5 摘要标记复用:不产生摘要的摘要 ———————————————

	[Fact]
	public void SecondCompactionReusesMarkerInsteadOfSummarizingIt()
	{
		AutoConfig cfg = Compact.AutoConfigFromSettings(CustomSettings(8192L, 512L));
		List<object> round1 = new List<object>();
		round1.Add(PyDict.Of("role", "user", "content", "早期内容甲" + new string('字', 3000)));
		round1.Add(PyDict.Of("role", "assistant", "content", "早期内容乙" + new string('字', 3000)));
		round1.AddRange(Texts(6, 800, 200));
		List<object> input1 = null;
		CompactionResult res1 = Compact.CompactConversation(round1, cfg, delegate(List<object> s)
		{
			input1 = s;
			return "第一次摘要正文";
		});
		Assert.NotNull(input1);
		Assert.Equal(round1.Count, res1.summarized_message_count + res1.kept_message_count);
		PyDict marker1 = res1.messages.OfType<PyDict>().FirstOrDefault((PyDict m) => Py.S(m.Get("id")).StartsWith("compact_", StringComparison.Ordinal));
		Assert.NotNull(marker1);
		Assert.Contains("第一次摘要正文", Py.S(marker1.Get("content")));
		// 第二轮:整段历史 = 第一轮的产出 + 新消息
		List<object> round2 = new List<object>(res1.messages);
		round2.AddRange(Texts(6, 800, 400));
		List<object> input2 = null;
		CompactionResult res2 = Compact.CompactConversation(round2, cfg, delegate(List<object> s)
		{
			input2 = s;
			return "第二次摘要正文";
		});
		Assert.NotNull(input2);
		// 摘要输入的第一条就是上一条摘要标记(正文作为「已有摘要」并进去),不是把它当普通消息再摘一遍
		Assert.Same(marker1, input2[0]);
		Assert.Contains("第一次摘要正文", Py.S(((PyDict)input2[0]).Get("content")));
		// 已经摘要过的早期内容不会第二次进入摘要输入
		string joined = string.Join("\n", input2.Select((object m) => Py.S(((PyDict)m).Get("content"))));
		Assert.DoesNotContain("早期内容甲", joined);
		Assert.DoesNotContain("早期内容乙", joined);
		// 「第一次摘要正文」在摘要输入里只出现一次(一次作为已有摘要,不会再被摘要一遍)
		Assert.Equal(1, CountOf(joined, "第一次摘要正文"));
		PyDict marker2 = res2.messages.OfType<PyDict>().FirstOrDefault((PyDict m) => Py.S(m.Get("id")).StartsWith("compact_", StringComparison.Ordinal));
		Assert.NotNull(marker2);
		Assert.Contains("第二次摘要正文", Py.S(marker2.Get("content")));
	}

	private static int CountOf(string haystack, string needle)
	{
		int n = 0;
		int at = 0;
		while ((at = haystack.IndexOf(needle, at, StringComparison.Ordinal)) >= 0)
		{
			n++;
			at += needle.Length;
		}
		return n;
	}

	// ——————————————— 6 切点不拆散 assistant.tool_calls 与它的 tool 结果 ———————————————

	[Fact]
	public void CutNeverLeavesAnOrphanToolMessage()
	{
		AutoConfig cfg = Compact.AutoConfigFromSettings(CustomSettings(8192L, 512L));
		List<object> messages = new List<object>();
		for (int i = 0; i < 12; i++)
		{
			messages.Add(PyDict.Of("role", "user", "content", "问题" + i + new string('字', 500)));
			messages.Add(PyDict.Of("role", "assistant", "content", (object)null, "tool_calls", Py.L(PyDict.Of("id", "c" + i, "type", "function", "function", PyDict.Of("name", "read_file", "arguments", "{}")))));
			messages.Add(PyDict.Of("role", "tool", "tool_call_id", "c" + i, "name", "read_file", "content", new string('结', 600)));
		}
		CompactionResult res = Compact.CompactConversation(messages, cfg, (List<object> s) => "摘要");
		List<object> body = res.messages.Where((object m) => !Py.Eq(Py.S(((PyDict)m).Get("role")), "system")).ToList();
		Assert.True(body.Count > 1);
		// 保留的尾部第一条不能是孤立的 tool 消息(它的 assistant.tool_calls 已被摘要掉)
		Assert.NotEqual("tool", Role(body[1]));
		Assert.StartsWith("compact_", Py.S(((PyDict)body[0]).Get("id")));
		// 被保留的每条 tool 消息,前面都有对应的 assistant
		bool seenAssistant = false;
		for (int i = 1; i < body.Count; i++)
		{
			string role = Role(body[i]);
			if (role == "assistant")
			{
				seenAssistant = true;
			}
			else if (role == "tool")
			{
				Assert.True(seenAssistant, "第 " + i + " 条 tool 消息前面没有 assistant");
			}
		}
	}

	// ——————————————— 7 微压缩:token 预算 + 省不够就不动 ———————————————

	[Fact]
	public void MicrocompactClearsOnlyStaleToolResults()
	{
		ContextBook.Clear();
		ContextLedger ledger = ContextBook.For("ai6-ctx-micro-" + Guid.NewGuid().ToString("N").Substring(0, 6));
		ledger.Configure(CustomSettings(8192L, 512L));
		MicroConfig cfg = new MicroConfig
		{
			keep_tool_tokens = 100L,
			min_token_savings = Compact.MinTokenSavings
		};
		List<object> messages = new List<object>();
		for (int i = 0; i < 6; i++)
		{
			messages.Add(PyDict.Of("role", "assistant", "content", (object)null, "tool_calls", Py.L(PyDict.Of("id", "c" + i, "type", "function", "function", PyDict.Of("name", "read_file", "arguments", "{}")))));
			messages.Add(PyDict.Of("role", "tool", "tool_call_id", "c" + i, "name", "read_file", "content", new string('结', 1000)));
		}
		// 占用已越过 60% 触发线
		Assert.True(ledger.Used(messages) >= (long)(8192 * 0.6));
		MicroResult r = Compact.Microcompact(messages, cfg, 0.0, ledger);
		Assert.True(r.changed);
		Assert.Equal(5L, r.cleared_count);
		Assert.True(r.tokens_saved >= Compact.MinTokenSavings);
		List<PyDict> after = r.messages.OfType<PyDict>().Where((PyDict m) => Py.Eq(m.Get("role"), "tool")).ToList();
		// 前面 5 条换成占位串,最近 1 条原样保留
		Assert.Equal(Compact._PLACEHOLDER, Py.S(after[0].Get("content")));
		Assert.Equal(Compact._PLACEHOLDER, Py.S(after[4].Get("content")));
		Assert.NotEqual(Compact._PLACEHOLDER, Py.S(after[5].Get("content")));
		Assert.StartsWith("结", Py.S(after[5].Get("content")));
		// 省不够 2000 就不动手
		MicroConfig greedy = new MicroConfig
		{
			keep_tool_tokens = 100L,
			min_token_savings = 100000L
		};
		MicroResult no = Compact.Microcompact(messages, greedy, 0.0, ledger);
		Assert.False(no.changed);
		Assert.Equal("below_min_savings", no.decision_reason);
		// 没到触发线、也没有闲置 → 不动
		MicroResult cold = Compact.Microcompact(Texts(3, 10), cfg, 0.0, ledger);
		Assert.False(cold.changed);
		ContextBook.Clear();
	}

	// ——————————————— 熔断计数:压完又满的连击会复位,不会永久熔断 ———————————————

	[Fact]
	public void RapidRefillCounterResetsAfterAHealthyGap()
	{
		AutoConfig cfg = Compact.AutoConfigFromSettings(CustomSettings(200000L, 8192L));
		Assert.Equal(3L, cfg.tool_turn_threshold);
		Assert.Equal(3L, cfg.max_consecutive_rapid_refills);
		CompactState cstate = new CompactState();
		// 压完 1 个工具轮又满:连击一路加到上限
		cstate.tool_turns_since_compact = 1L;
		Compact.CheckRapidRefill(cstate, cfg);
		Assert.Equal(1L, cstate.rapid_refills);
		cstate.tool_turns_since_compact = 1L;
		Compact.CheckRapidRefill(cstate, cfg);
		Assert.Equal(2L, cstate.rapid_refills);
		cstate.tool_turns_since_compact = 1L;
		Assert.Throws<RapidRefillBlocked>(delegate
		{
			Compact.CheckRapidRefill(cstate, cfg);
		});
		// 之后跑够了工具轮再触发:连击归零,不再熔断(改造前这个计数只增不减,此后永久熔断)
		cstate.tool_turns_since_compact = 10L;
		Compact.CheckRapidRefill(cstate, cfg);
		Assert.Equal(0L, cstate.rapid_refills);
		// 再连着来两次短间隔:只到 2,不熔断
		cstate.tool_turns_since_compact = 1L;
		Compact.CheckRapidRefill(cstate, cfg);
		cstate.tool_turns_since_compact = 1L;
		Compact.CheckRapidRefill(cstate, cfg);
		Assert.Equal(2L, cstate.rapid_refills);
		// 新回合复位:连击清零,但「距上次压缩的工具轮」时钟保留(否则熔断永远触发不了)
		cstate.tool_turns_since_compact = 1L;
		cstate.Reset();
		Assert.Equal(0L, cstate.rapid_refills);
		Assert.Equal(0L, cstate.consecutive_failures);
		Assert.Equal(1L, cstate.tool_turns_since_compact);
	}

	// ——————————————— 9 输出上限:默认 8192 + 400/422 自动降级 ———————————————

	[Fact]
	public void OutputCapDefaultsTo8192AndClamps()
	{
		Client.ResetOutputCaps();
		try
		{
			Assert.Equal(8192L, Client.MaxOutputTokens(new PyDict()));
			Assert.Equal(8192L, Client.MaxOutputTokens(CustomSettings()));
			Assert.Equal(512L, Client.MaxOutputTokens(CustomSettings(0L, 1L)));
			Assert.Equal(32768L, Client.MaxOutputTokens(CustomSettings(0L, 999999L)));
			// 只有 400/422 + max_tokens 类文案才算「上限被拒」;上下文溢出不算
			Assert.True(Client.IsMaxTokensRejected(400, "HTTP 400 max_tokens is too large: must be less than or equal to 4096"));
			Assert.True(Client.IsMaxTokensRejected(422, "HTTP 422 max_output_tokens exceeds limit"));
			Assert.False(Client.IsMaxTokensRejected(400, "maximum context length exceeded"));
			Assert.False(Client.IsMaxTokensRejected(429, "max_tokens too large"));
			// 降级阶梯 8192 → 4096 → 2048,并在进程内记住
			PyDict s = CustomSettings();
			Assert.Equal(4096L, Client.DowngradeMaxTokens(s, 400, "max_tokens is too large"));
			Assert.Equal(4096L, Client.MaxOutputTokens(s));
			Assert.Equal(2048L, Client.DowngradeMaxTokens(s, 400, "max_tokens is too large"));
			Assert.Equal(2048L, Client.MaxOutputTokens(s));
			Assert.Equal(0L, Client.DowngradeMaxTokens(s, 400, "max_tokens is too large"));
			// 换了端点就不受这份记忆影响
			Assert.Equal(8192L, Client.MaxOutputTokens(PyDict.Of("ai_mode", "custom", "ai_base_url", "https://other.invalid/v1", "ai_model", "other")));
		}
		finally
		{
			Client.ResetOutputCaps();
		}
	}

	// ——————————————— 10 Store:token 预算截断 ———————————————

	[Fact]
	public void StoreKeepsThreeHundredShortMessages()
	{
		// 300 条短消息:远低于 300,000 token 预算 → 全留(改造前按 200 条砍)
		List<object> short300 = Texts(300, 20);
		List<object> kept = Store.TrimHistory(short300);
		Assert.Equal(300, kept.Count);
		Assert.Same(short300[0], kept[0]);
	}

	[Fact]
	public void StoreTrimsByTokenBudgetAndDropsOrphanToolHead()
	{
		// 每条约 10,005 token:300,000 预算只留得下 29 条左右
		List<object> longs = Texts(80, 10000);
		List<object> kept = Store.TrimHistory(longs);
		Assert.True(kept.Count < 40, "80 条超长消息应当被 token 预算截断,实际留下 " + kept.Count);
		Assert.True(Tokens.EstimateMessages(kept) <= Store.MAX_HISTORY_TOKENS);
		// 截断后如果只剩孤立的 tool 消息(它们的 assistant.tool_calls 已经被砍掉),整段丢掉 ——
		// 这种请求发给上游会被直接 400。这里 29 条超长工具结果刚好占满预算,前面那条 assistant 被挤掉,所以结果是空。
		List<object> mixed = new List<object>();
		mixed.Add(PyDict.Of("role", "user", "content", new string('字', 10000)));
		mixed.Add(PyDict.Of("role", "assistant", "content", (object)null, "tool_calls", Py.L(PyDict.Of("id", "c1", "type", "function", "function", PyDict.Of("name", "read_file", "arguments", "{}")))));
		for (int i = 0; i < 40; i++)
		{
			mixed.Add(PyDict.Of("role", "tool", "tool_call_id", "c1", "name", "read_file", "content", new string('结', 10000)));
		}
		List<object> keptMixed = Store.TrimHistory(mixed);
		Assert.DoesNotContain(keptMixed, (object m) => Role(m) == "tool");
		// 保留下来的一定有 user / assistant 打头,不会是工具结果
		if (keptMixed.Count > 0)
		{
			Assert.NotEqual("tool", Role(keptMixed[0]));
		}
	}

	// ——————————————— 账本落盘:ai_chats.json 的 chat 行可选键 ctx ———————————————

	[Fact]
	public void StorePersistsLedgerUnderCtxKey()
	{
		using TestHome home = new TestHome();
		ContextBook.Clear();
		PyDict data = Store.Load();
		string cid = Py.S(data.Get("active_id"));
		List<object> msgs = Texts(6, 40);
		ContextLedger ledger = ContextBook.For(cid);
		ledger.Configure(CustomSettings(200000L, 8192L));
		ledger.Observe(PyDict.Of("prompt_tokens", 33000L, "completion_tokens", 90L), msgs.Count);
		Store.UpsertMessages(data, cid, msgs);
		// 盘上确实写了 ctx(新增可选键,不动已有键)
		PyDict row = Store.GetChat(Store.Load(), cid);
		Assert.NotNull(row);
		Assert.NotNull(row.Get("messages"));
		Assert.NotNull(row.Get("ctx"));
		// 模拟重启:内存清空后从存档恢复,真值锚点还在
		ContextBook.Clear();
		Assert.Null(ContextBook.Peek(cid));
		Store.Load();
		ContextLedger back = ContextBook.Peek(cid);
		Assert.NotNull(back);
		Assert.Equal(33000L, back.anchor_tokens);
		Assert.Equal(6L, back.anchor_index);
		Assert.Equal("provider_usage", back.source);
		// 删对话要把账本一起丢掉
		Store.DeleteChat(data, cid);
		Assert.Null(ContextBook.Peek(cid));
		ContextBook.Clear();
	}

	// ——————————————— 回合结果里的占用数据(界面占用环的输入) ———————————————

	[Fact]
	public void TurnResultCarriesCurrentOccupancy()
	{
		ContextBook.Clear();
		using AiReplay.AiReplayHarness h = new AiReplay.AiReplayHarness();
		// 第一轮假模型不发 usage 帧:来源只能是本地估算
		AiReplay.ModelReply first = AiReplay.ModelReply.Text("好");
		first.NoUsage = true;
		h.Model.Then(first);
		AgentResult r = h.Send("你好");
		Assert.Equal(StopReason.COMPLETED, r.stop_reason);
		Assert.NotNull(r.usage);
		Assert.True(Py.Int(r.usage.Get("used_tokens")) > 0L, "回合结果里要带「当前占用」");
		Assert.Equal(ContextWindow.DefaultCustomTokens, Py.Int(r.usage.Get("context_window")));
		Assert.Equal("custom", Py.S(r.usage.Get("window_source")));
		// 第一轮没有 provider usage 时是本地估算
		Assert.Equal("estimate", Py.S(r.usage.Get("context_source")));
		// 第二轮:provider 回传 usage 后变成真值锚点
		h.Model.Then(AiReplay.ModelReply.Text("再来"));
		AgentResult r2 = h.Send("再来一次");
		Assert.Equal(StopReason.COMPLETED, r2.stop_reason);
		Assert.Equal("provider_usage", Py.S(r2.usage.Get("context_source")));
		ContextBook.Clear();
	}
	// ——————————————— 常量口径 ———————————————

	[Fact]
	public void StoreBudgetConstantsAreTokenBased()
	{
		Assert.Equal(300000L, Store.MAX_HISTORY_TOKENS);
		Assert.Equal(2000, Store.HARD_MAX_MESSAGES);
		Assert.Equal(40, Store.MAX_CHATS);
		// 旧的条数字面量只为兼容保留,不再是截断口径
		Assert.Equal(200, Store.MAX_MESSAGES);
	}
}