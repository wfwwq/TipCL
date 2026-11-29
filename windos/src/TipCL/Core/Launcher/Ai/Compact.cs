using System;
using System.Collections.Generic;
using System.Linq;

namespace TipCL.Core.Launcher.Ai;

/// <summary>
/// 自动压缩。窗口一律走 <see cref="ContextWindow"/> 这一个真源;触发与尾部保留一律按 **token 预算**,
/// 不再用消息条数(<c>keep_recent_messages</c> 只保留符号,不参与判定)。
/// 摘要标记复用:最后一条 <c>compact_*</c> 标记之前的消息直接丢弃,它的正文并进本次摘要输入,
/// 不产生「摘要的摘要」。切点仍要 <see cref="_align_keep_boundary"/> 不拆散 assistant.tool_calls 与它的 tool 结果。
/// </summary>
public static class Compact
{
	public const string _PLACEHOLDER = "[工具结果已清理:内容较旧已从上下文移除,需要时请重新调用该工具获取]";

	/// <summary>旧符号:值统一指向 <see cref="ContextWindow"/>,不许再各写一份默认值 / 夹取区间。</summary>
	public const long DEFAULT_CONTEXT_WINDOW = ContextWindow.DefaultCustomTokens;

	public const long MIN_CONTEXT_WINDOW = ContextWindow.MinTokens;

	public const long MAX_CONTEXT_WINDOW = ContextWindow.MaxTokens;

	/// <summary>可摘要部分少于这个 token 数就不值得压(压完省不下多少)。</summary>
	public const long MinSummarizableTokens = 4096L;

	/// <summary>压完至少要省下这么多 token 才动手。</summary>
	public const long MinTokenSavings = 2000L;

	/// <summary>摘要正文本身的估算开销(判定「能不能省下」时扣掉它)。</summary>
	public const long SummaryOverheadTokens = 512L;

	/// <summary>压缩重试时切点最多收窄几次。</summary>
	private const int COMPACT_ATTEMPTS = 3;

	public static string _SUMMARY_PROMPT => "把这段启动器对话压成一份简短摘要。必须保留:用户最终想要什么、已经执行过哪些操作(工具名和结果成败)、提到的游戏版本/实例/模组名、还没做完的事。直接输出摘要正文,不要客套。";

	private static string Role(object m)
	{
		if (!(m is PyDict pyDict))
		{
			return null;
		}
		return Py.S(pyDict.Get("role"));
	}

	private static bool _is_compact_msg(object m)
	{
		if (m is PyDict pyDict)
		{
			return Py.S(pyDict.Get("id")).StartsWith("compact_", StringComparison.Ordinal);
		}
		return false;
	}

	private static List<object> _drop_orphan_tool_head(List<object> msgs)
	{
		int i;
		for (i = 0; i < msgs.Count && msgs[i] is PyDict pyDict; i++)
		{
			if (!Py.Eq(pyDict.Get("role"), "tool"))
			{
				break;
			}
		}
		return msgs.Skip(i).ToList();
	}

	/// <summary>尾部保留的 token 下限:窗口很小时也至少留这么多(按比例算出来不足时用它)。</summary>
	public const long MinKeepTailTokens = 4096L;

	/// <summary>尾部保留预算:窗口的 25%,但不低于 <see cref="MinKeepTailTokens"/>。</summary>
	public static long KeepTailTokens(AutoConfig cfg)
	{
		long window = ((cfg != null && cfg.context_window > 0L) ? cfg.context_window : ContextWindow.DefaultCustomTokens);
		return Math.Max((long)((double)window * 0.25), MinKeepTailTokens);
	}

	/// <summary>有效窗口(cfg 里解析出来的那份;调用方若另有 ledger,用 ledger.EffectiveWindow 判定)。</summary>
	public static long WindowOf(AutoConfig cfg)
	{
		return ((cfg != null && cfg.context_window > 0L) ? cfg.context_window : ContextWindow.DefaultCustomTokens);
	}

	/// <summary>压缩预留 = ai_max_tokens + 余量(由 AutoConfigFromSettings 填进 buffer_tokens)。</summary>
	public static long ReserveOf(AutoConfig cfg)
	{
		return ((cfg != null && cfg.buffer_tokens > 0L) ? cfg.buffer_tokens : Client.DefaultMaxOutputTokens + ContextLedger.ReserveMargin);
	}

	/// <summary>从尾部往前数,token 累计不超过 budget 的条数(<paramref name="minCount"/> 条兜底:太少就全留着不压)。</summary>
	private static int _keep_count_by_tokens(List<object> msgs, long budget, int minCount)
	{
		long sum = 0L;
		int n = 0;
		for (int i = msgs.Count - 1; i >= 0; i--)
		{
			long t = Tokens.EstimateMessages(new object[1] { msgs[i] });
			if (n >= minCount && sum + t > budget)
			{
				break;
			}
			sum += t;
			n++;
		}
		return n;
	}

	/// <summary>按 token 预算切分「要摘要的」与「保留原文的」尾部。</summary>
	/// <returns>cut = 切点(0 表示没有可摘要的部分)。</returns>
	public static int _split_cut(List<object> uncovered, AutoConfig cfg, out List<object> toSummarize, out List<object> kept)
	{
		toSummarize = new List<object>();
		kept = new List<object>(uncovered ?? new List<object>());
		if (kept.Count == 0)
		{
			return 0;
		}
		long budget = KeepTailTokens(cfg);
		int minCount = (int)Math.Max(1L, (cfg != null) ? cfg.keep_tail_min_messages : 4L);
		int keepN = _keep_count_by_tokens(kept, budget, minCount);
		int cut = _align_keep_boundary(kept, kept.Count - keepN);
		if (cut <= 0)
		{
			return 0;
		}
		toSummarize = kept.GetRange(0, cut);
		kept = _drop_orphan_tool_head(kept.GetRange(cut, kept.Count - cut));
		return cut;
	}

	/// <summary>把消息表切成 (system 前缀, 已有摘要标记, 未被摘要覆盖的部分)。标记之前的普通消息直接丢弃。</summary>
	private static void _split_marker(List<object> list, out List<object> head, out PyDict existing, out List<object> uncovered)
	{
		head = new List<object>();
		int i = 0;
		while (i < list.Count && Role(list[i]) == "system")
		{
			head.Add(list[i]);
			i++;
		}
		int markerIdx = -1;
		for (int j = i; j < list.Count; j++)
		{
			if (_is_compact_msg(list[j]))
			{
				markerIdx = j;
			}
		}
		existing = ((markerIdx >= 0) ? (list[markerIdx] as PyDict) : null);
		uncovered = new List<object>();
		for (int k = ((markerIdx >= 0) ? (markerIdx + 1) : i); k < list.Count; k++)
		{
			if (!_is_compact_msg(list[k]))
			{
				uncovered.Add(list[k]);
			}
		}
	}

	/// <summary>压缩状态复位:新回合 / 用户新消息时调,别把上一回合的连击计数带过来。</summary>
	public static void ResetCompactState(CompactState c)
	{
		if (c != null)
		{
			c.Reset();
		}
	}

	/// <summary>
	/// 微压缩:把**较旧的**工具结果换成占位串。触发条件 = 占用 ≥ 有效窗口 × 0.6 或闲置 ≥ 30 分钟;
	/// 保留最近工具结果的 token 预算 <c>max(4096, EffectiveWindow/20)</c>(至少保留最近 1 条);
	/// 省下不到 <see cref="MinTokenSavings"/> 就不动手。
	/// </summary>
	public static MicroResult Microcompact(List<object> messages0, MicroConfig cfg, double idleSeconds, ContextLedger ledger = null)
	{
		List<object> list = new List<object>(messages0 ?? new List<object>());
		if (cfg == null || !cfg.enabled)
		{
			return MicroResultOf(list, "disabled");
		}
		List<int> slots = new List<int>();
		for (int i = 0; i < list.Count; i++)
		{
			if (list[i] is PyDict pyDict && Py.Eq(pyDict.Get("role"), "tool") && !Py.Eq(pyDict.Get("content"), _PLACEHOLDER))
			{
				slots.Add(i);
			}
		}
		if (slots.Count == 0)
		{
			return MicroResultOf(list, "no_candidates");
		}
		// 触发:占用到窗口比例,或闲置够久
		long window = ((ledger != null && ledger.EffectiveWindow > 0L) ? ledger.EffectiveWindow : ContextWindow.DefaultCustomTokens);
		long used = ((ledger != null) ? ledger.Used(list) : Tokens.EstimateMessages(list));
		bool byUsage = used >= (long)((double)window * cfg.trigger_ratio);
		bool byIdle = idleSeconds > 0.0 && idleSeconds >= (double)(cfg.idle_threshold_minutes * 60);
		if (!byUsage && !byIdle)
		{
			return MicroResultOf(list, "not_triggered");
		}
		// 保留最近的工具结果:token 预算按 cfg.keep_tool_tokens(0 = 按窗口算),至少留最近 1 条
		long keepBudget = ((cfg.keep_tool_tokens > 0L) ? cfg.keep_tool_tokens : Math.Max(4096L, window / 20L));
		int keepTool = 1;
		long acc = 0L;
		for (int i = slots.Count - 1; i >= 1; i--)
		{
			long t = Tokens.EstimateMessages(new object[1] { list[slots[i]] });
			if (keepTool >= 1 && acc + t > keepBudget)
			{
				break;
			}
			acc += t;
			keepTool++;
		}
		int clearN = slots.Count - keepTool;
		if (clearN <= 0)
		{
			return MicroResultOf(list, "nothing_to_clear");
		}
		List<object> after = new List<object>(list);
		for (int i = 0; i < clearN; i++)
		{
			PyDict m = ((PyDict)after[slots[i]]).Copy();
			m["content"] = _PLACEHOLDER;
			after[slots[i]] = m;
		}
		long saved = Tokens.EstimateMessages(list) - Tokens.EstimateMessages(after);
		if (saved < cfg.min_token_savings)
		{
			MicroResult below = MicroResultOf(list, "below_min_savings");
			below.tokens_saved = saved;
			return below;
		}
		MicroResult applied = MicroResultOf(after, "applied");
		applied.changed = true;
		applied.cleared_count = clearN;
		applied.tokens_saved = saved;
		return applied;
	}

	private static MicroResult MicroResultOf(List<object> messages, string reason)
	{
		return new MicroResult
		{
			messages = messages,
			decision_reason = reason
		};
	}

	/// <summary>窗口唯一真源 + 触发/保留口径。窗口走 <see cref="ContextWindow.Resolve"/>,预留 = ai_max_tokens + 1024。</summary>
	public static AutoConfig AutoConfigFromSettings(PyDict settings)
	{
		settings = settings ?? new PyDict();
		long window = ContextWindow.Resolve(settings);
		long reserve = Client.MaxOutputTokens(settings) + ContextLedger.ReserveMargin;
		return new AutoConfig
		{
			context_window = window,
			buffer_tokens = reserve,
			keep_tail_tokens = Math.Max((long)((double)window * 0.25), 4096L),
			keep_tail_min_messages = 4L
		};
	}

	/// <summary>触发线 = 窗口 − 预留(预留含输出上限与余量)。</summary>
	public static long AutoThreshold(AutoConfig cfg)
	{
		return Math.Max(0L, WindowOf(cfg) - ReserveOf(cfg));
	}

	/// <summary>复制一份配置,只换尾部保留预算(压缩重试时逐次收窄用)。</summary>
	private static AutoConfig _withKeepBudget(AutoConfig cfg, long keepTokens)
	{
		return new AutoConfig
		{
			enabled = cfg.enabled,
			context_window = cfg.context_window,
			buffer_tokens = cfg.buffer_tokens,
			max_consecutive_failures = cfg.max_consecutive_failures,
			max_consecutive_rapid_refills = cfg.max_consecutive_rapid_refills,
			tool_turn_threshold = cfg.tool_turn_threshold,
			keep_recent_messages = cfg.keep_recent_messages,
			keep_tail_tokens = keepTokens,
			keep_tail_min_messages = 1L
		};
	}

	/// <summary>
	/// 该不该自动压缩。**不再看消息条数**:只看占用到没到触发线,以及可摘要部分值不值得压
	/// (可摘要部分 ≥ <see cref="MinSummarizableTokens"/>,且压完能省下 ≥ <see cref="MinTokenSavings"/>)。
	/// </summary>
	public static (bool should, string reason) ShouldAutocompact(List<object> messages, AutoConfig cfg, CompactState cstate, ContextLedger ledger)
	{
		if (cfg == null || !cfg.enabled)
		{
			return (should: false, reason: "disabled");
		}
		if (cstate != null && cstate.consecutive_failures >= cfg.max_consecutive_failures)
		{
			return (should: false, reason: "circuit_breaker");
		}
		List<object> list = messages ?? new List<object>();
		long window = ((ledger != null && ledger.EffectiveWindow > 0L) ? ledger.EffectiveWindow : WindowOf(cfg));
		long used = ((ledger != null) ? ledger.Used(list) : Tokens.EstimateMessages(list));
		if (used < window - ReserveOf(cfg))
		{
			return (should: false, reason: "below_threshold");
		}
		_split_marker(list, out _, out _, out List<object> uncovered);
		_split_cut(uncovered, cfg, out List<object> toSummarize, out _);
		long summarizeTokens = Tokens.EstimateMessages(toSummarize);
		if (summarizeTokens < MinSummarizableTokens)
		{
			return (should: false, reason: "too_little_to_summarize");
		}
		if (summarizeTokens - SummaryOverheadTokens < MinTokenSavings)
		{
			return (should: false, reason: "below_min_savings");
		}
		return (should: true, reason: "above_threshold");
	}

	/// <summary>
	/// 熔断语义:这次压缩之前**已经跑过足够多的工具轮**就不算「压完又满」的连击,计数归零;
	/// 只有「刚压完没几轮又满」才累加 <c>rapid_refills</c>。以前这个计数只增不减,
	/// 累计 3 次之后同一会话此后每次压缩都直接熔断,直到进程重启。
	/// </summary>
	public static void CheckRapidRefill(CompactState cstate, AutoConfig cfg)
	{
		if (cstate == null || cfg == null)
		{
			return;
		}
		if (cstate.tool_turns_since_compact >= cfg.tool_turn_threshold)
		{
			cstate.rapid_refills = 0L;
			return;
		}
		cstate.rapid_refills++;
		if (cstate.rapid_refills >= cfg.max_consecutive_rapid_refills)
		{
			throw new RapidRefillBlocked("上下文压缩后 " + cstate.tool_turns_since_compact + " 个工具轮又触发压缩,连续 " + cstate.rapid_refills + " 次,已熔断");
		}
	}

	/// <summary>压缩成功:清零失败连击与工具轮计数(连击计数由 <see cref="CheckRapidRefill"/> 按口径复位)。</summary>
	public static void NoteCompactSuccess(CompactState c)
	{
		if (c != null)
		{
			c.consecutive_failures = 0L;
			c.tool_turns_since_compact = 0L;
		}
	}

	public static bool NoteCompactFailure(CompactState c, AutoConfig cfg)
	{
		c.consecutive_failures++;
		return c.consecutive_failures >= cfg.max_consecutive_failures;
	}

	private static int _align_keep_boundary(List<object> body, int cut)
	{
		cut = Math.Max(0, Math.Min(cut, body.Count));
		while (cut > 0 && cut < body.Count && Role(body[cut]) == "tool")
		{
			cut--;
		}
		return cut;
	}

	/// <summary>
	/// 压一次对话。摘要标记:它之前的消息直接丢弃、它的正文并进本次摘要输入(不产生摘要的摘要);
	/// 尾部保留按 token 预算(<see cref="KeepTailTokens"/>),至少 <c>keep_tail_min_messages</c> 条。
	/// </summary>
	public static CompactionResult CompactConversation(List<object> messages0, AutoConfig cfg, Func<List<object>, string> summarize)
	{
		List<object> list = new List<object>(messages0 ?? new List<object>());
		long pre = Tokens.EstimateMessages(list);
		_split_marker(list, out List<object> head, out PyDict existing, out List<object> uncovered);
		int cut = _split_cut(uncovered, cfg, out List<object> toSummarize, out List<object> kept);
		if (cut <= 0)
		{
			return _unchanged(list, pre, kept.Count);
		}
		List<object> input = new List<object>();
		if (existing != null)
		{
			input.Add(existing);
		}
		input.AddRange(toSummarize);
		string text = summarize(input);
		if (Py.Strip(text ?? "").Length == 0)
		{
			throw new ValueError("摘要为空,拒绝替换历史");
		}
		string lastId = "";
		for (int j = 0; j < toSummarize.Count; j++)
		{
			object id = ((toSummarize[j] is PyDict pyDict) ? pyDict.Get("id") : null);
			lastId = Py.Str(Py.Truthy(id) ? id : ("idx_" + j));
		}
		PyDict marker = PyDict.Of("role", "user", "content", "[历史摘要]\n" + Py.Strip(text) + "\n(以上是更早对话的摘要,继续当前任务。)", "id", "compact_" + lastId, "keep", (long)kept.Count);
		List<object> result = new List<object>(head);
		result.Add(marker);
		result.AddRange(kept);
		return new CompactionResult
		{
			messages = result,
			pre_token_count = pre,
			post_token_count = Tokens.EstimateMessages(result),
			summarized_message_count = toSummarize.Count,
			kept_message_count = kept.Count
		};
	}

	/// <summary>
	/// 压到 <paramref name="postTarget"/> 以内为止:切点按 token 预算逐次收窄,最多 <see cref="COMPACT_ATTEMPTS"/> 次。
	/// 返回最后一次的结果;调用方拿 <c>post_token_count</c> 与 postTarget 比,超了就算这次压缩失败
	/// (不许让下一轮立刻又触发)。
	/// </summary>
	public static CompactionResult CompactToBudget(List<object> messages, AutoConfig cfg, Func<List<object>, string> summarize, long postTarget)
	{
		CompactionResult result = null;
		long budget = KeepTailTokens(cfg);
		for (int attempt = 0; attempt < COMPACT_ATTEMPTS; attempt++)
		{
			result = CompactConversation(messages, _withKeepBudget(cfg, budget), summarize);
			if (postTarget <= 0L || result.post_token_count <= postTarget || result.summarized_message_count <= 0L)
			{
				return result;
			}
			if (budget <= 512L)
			{
				return result;
			}
			budget = Math.Max(512L, budget / 2L);
		}
		return result;
	}

	private static CompactionResult _unchanged(List<object> list, long pre, int keptCount)
	{
		return new CompactionResult
		{
			messages = list,
			pre_token_count = pre,
			post_token_count = pre,
			kept_message_count = keptCount
		};
	}
}