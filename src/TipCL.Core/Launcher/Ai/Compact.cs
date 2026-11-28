// M4-H(AI 服务层):上下文压缩(照 Windows 版 Launcher/Ai/Compact.cs 搬运)。
//
// 两级压缩,语义与参考版一致:
//   1. 微压缩 Microcompact:把较旧的 tool 结果换成占位串(不调模型、不花额度),够省才动手;
//   2. 整段压缩 CompactConversation:把前段历史交给模型摘要成一条 [历史摘要],只留最近的尾部。
// 触发判定 ShouldAutocompact 用 Tokens 的实时估算(有 provider 真值就按真值往后加),
// 熔断(连续失败 / 压完又满)由 CompactState 记录 —— 照参考版的 Agent 循环口径。
//
// AI6-A1(2026-11-28,任务书 §2.3 / §2.4.1):**触发与保留一律按 token,不再按条数**。
//   · 触发 = 占用 ≥ 有效窗口 − reserve(reserve = ai_max_tokens + 1024,由 AutoConfigFromSettings 算好);
//   · 「消息太少不压」的条数门槛删掉,改成「可摘要部分 ≥ min_summarizable_tokens 且压完能省 ≥ min_token_savings」;
//   · 尾部保留 = keep_tail_tokens(= max(窗口 × 0.25, 4096))并至少留 keep_tail_min_messages 条;
//   · 摘要标记复用:找到最后一条 compact_* 标记,它之前的直接丢弃,它的正文当「已有摘要」并进本次摘要输入;
//   · 压完做预算校验:仍高于触发线就收窄切点再压一次(最多两次摘要调用),不许让下一轮立刻又触发;
//   · rapid_refills 不再只增不减(不连续触发就清零,压出余量也清零)——
//     原来累计 3 次后同一会话此后每次压缩都直接失败,直到进程重启。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>上下文压缩:微压缩 + 整段摘要 + 触发判定。</summary>
public static class Compact
{
    /// <summary>微压缩时替换工具结果的占位串(照参考版,一字不改)。</summary>
    public const string Placeholder = "[工具结果已清理:内容较旧已从上下文移除,需要时请重新调用该工具获取]";

    /// <summary>自定义提供商的保守默认窗口(符号保留:值与 <see cref="ContextWindow"/> 同一处真源)。</summary>
    public const long DefaultContextWindow = ContextWindow.DefaultCustomTokens;

    public const long MinContextWindow = ContextWindow.MinTokens;

    public const long MaxContextWindow = ContextWindow.MaxTokens;

    /// <summary>可摘要部分最少要有这么多 token 才值得压(取代原来的「条数太少不压」)。</summary>
    public const long MinSummarizableTokens = 4096;

    /// <summary>整段摘要的系统提示词(照参考版;AI6 补上「已有摘要」的处理口径,免得压成摘要的摘要)。</summary>
    public static string SummaryPrompt =>
        "把这段启动器对话压成一份简短摘要。必须保留:用户最终想要什么、已经执行过哪些操作(工具名和结果成败)、提到的游戏版本/实例/模组名、还没做完的事。" +
        "如果输入里带了「已有摘要」,那部分是更早对话的既有结论,直接沿用其中仍然有效的要点即可,不要复述、不要重写成摘要的摘要。直接输出摘要正文,不要客套。"; // i18n:ignore(给模型看的系统提示词,界面上不会出现)

    private static string? Role(object m) => m is PyDict d ? Py.S(d.Get("role")) : null;

    /// <summary>微压缩:清掉较旧的工具结果。</summary>
    public static MicroResult Microcompact(List<object>? messages0, MicroConfig cfg, double idleSeconds)
    {
        var messages = new List<object>(messages0 ?? new List<object>());
        if (!cfg.enabled)
        {
            return new MicroResult { messages = messages, decision_reason = "disabled" };
        }
        var toolIdx = new List<int>();
        for (int i = 0; i < messages.Count; i++)
        {
            if (messages[i] is PyDict d && Py.Eq(d.Get("role"), "tool"))
            {
                toolIdx.Add(i);
            }
        }
        if (toolIdx.Count == 0)
        {
            return new MicroResult { messages = messages, decision_reason = "no_candidates" };
        }
        // AI6:保留口径优先按 token 预算(keep_tool_tokens > 0 时),否则退回旧的「保留最近 N 条」。
        long keep = cfg.keep_tool_tokens > 0
            ? KeptToolResultsByTokens(messages, toolIdx, cfg.keep_tool_tokens)
            : Math.Max(0, cfg.keep_recent_tool_results);
        List<int> candidates = keep > 0
            ? toolIdx.Take(Math.Max(0, toolIdx.Count - (int)keep)).ToList()
            : toolIdx;
        if (candidates.Count == 0)
        {
            return new MicroResult { messages = messages, decision_reason = "nothing_to_clear" };
        }
        long before = Tokens.EstimateMessages(messages);
        bool overTokens = cfg.threshold_tokens.HasValue && before >= cfg.threshold_tokens.Value;
        bool idle = idleSeconds > 0 && idleSeconds >= cfg.idle_threshold_minutes * 60;
        if (!overTokens && !idle)
        {
            return new MicroResult { messages = messages, decision_reason = "not_triggered" };
        }
        var after = new List<object>(messages);
        foreach (int i in candidates)
        {
            PyDict copy = ((PyDict)after[i]).Copy();
            copy["content"] = Placeholder;
            after[i] = copy;
        }
        long saved = before - Tokens.EstimateMessages(after);
        if (saved < cfg.min_token_savings)
        {
            return new MicroResult { messages = messages, decision_reason = "below_min_savings", tokens_saved = saved };
        }
        return new MicroResult
        {
            messages = after,
            decision_reason = "applied",
            cleared_count = candidates.Count,
            tokens_saved = saved,
            changed = true,
        };
    }

    /// <summary>按 token 预算数「尾部要留几条工具结果」(至少留最近 1 条)。</summary>
    private static long KeptToolResultsByTokens(List<object> messages, List<int> toolIdx, long budget)
    {
        long acc = 0;
        long keep = 0;
        for (int k = toolIdx.Count - 1; k >= 0; k--)
        {
            long t = Tokens.EstimateMessages(new List<object> { messages[toolIdx[k]] });
            if (keep >= 1 && acc + t > budget)
            {
                break;
            }
            acc += t;
            keep++;
        }
        return Math.Max(1, keep);
    }

    /// <summary>
    /// 从配置里解析压缩口径:窗口走 <see cref="ContextWindow.Resolve"/>(内置网关强制 258K),
    /// 预留 = ai_max_tokens + 1024,尾部 token 预算 = max(有效窗口 × 0.25, 4096)。
    /// </summary>
    public static AutoConfig AutoConfigFromSettings(PyDict? settings)
    {
        long window = ContextWindow.Resolve(settings);
        long maxOutput = Client.MaxOutputTokens(settings ?? new PyDict());
        return new AutoConfig
        {
            context_window = window,
            buffer_tokens = maxOutput + ContextWindow.ReserveMargin,
            // max(窗口 × 0.25, 4096),但不超过窗口的一半 —— 窗口很小时 4096 的兜底会超过半个窗口,
            // 那样「一条都摘要不了」,压缩永远不触发(小窗口测试与自建端点会撞上)。
            keep_tail_tokens = Math.Min(Math.Max(window * 25 / 100, 4096), Math.Max(1024, window / 2)),
            keep_tail_min_messages = 4,
        };
    }

    /// <summary>
    /// 微压缩配置(生产路径用):阈值取「整段压缩阈值 − 16000」与「有效窗口 × 0.6」里更保守的那个(最少 4000);
    /// 保留最近工具结果的 token 预算 = max(4096, 有效窗口 / 20)(照任务书 §2.4)。
    /// </summary>
    public static MicroConfig MicroConfigFromSettings(PyDict? settings)
    {
        AutoConfig auto = AutoConfigFromSettings(settings);
        long byWindow = auto.context_window * 6 / 10;
        long byThreshold = Math.Max(4000L, AutoThreshold(auto) - 16000);
        return new MicroConfig
        {
            threshold_tokens = Math.Max(4000L, Math.Min(byWindow, byThreshold)),
            keep_tool_tokens = Math.Max(4096L, auto.context_window / 20),
        };
    }

    /// <summary>触发整段压缩的 token 阈值(有效窗口 - 预留输出余量)。</summary>
    public static long AutoThreshold(AutoConfig cfg) => Math.Max(0, cfg.context_window - cfg.buffer_tokens);

    /// <summary>现在该不该整段压缩(TokenState 视图,旧签名保留)。</summary>
    public static (bool should, string reason) ShouldAutocompact(List<object>? messages, AutoConfig cfg, CompactState cstate, TokenState? st)
    {
        long used = st != null ? Tokens.CurrentInputTokens(messages, st) : 0;
        if (used == 0)
        {
            used = Tokens.EstimateMessages(messages);
        }
        return Judge(messages, cfg, cstate, used, force: false);
    }

    /// <summary>
    /// 现在该不该整段压缩(账本口径:跨轮保留 provider 真值锚点)。
    /// <paramref name="force"/> = 反应式压缩(上游已回溢出,不看阈值,但仍尊重熔断与「压了也没用」的判断)。
    /// </summary>
    public static (bool should, string reason) ShouldAutocompactLedger(List<object>? messages, AutoConfig cfg, CompactState cstate, ContextLedger ledger, bool force = false)
        => Judge(messages, cfg, cstate, ledger.Used(messages), force);

    private static (bool should, string reason) Judge(List<object>? messages, AutoConfig cfg, CompactState cstate, long used, bool force)
    {
        if (!cfg.enabled)
        {
            return (false, "disabled");
        }
        if (cstate.consecutive_failures >= cfg.max_consecutive_failures)
        {
            return (false, "circuit_breaker");
        }
        if (!force && used < AutoThreshold(cfg))
        {
            return (false, "below_threshold");
        }
        // AI6:「条数太少不压」改成「可摘要部分不够 token 不压」—— 条数已不参与任何判定
        CutPlan plan = Plan(messages, cfg, null);
        // 「可摘要多少才有意义」「压完要省多少」这两个门槛也要跟窗口成比例:窗口本身只有几千 token 时,
        // 4096 / 2000 的固定门槛永远达不到 ⇒ 压缩永远不触发(自建小窗口端点会撞上)。
        long minSummarizable = BudgetCap(cfg.min_summarizable_tokens, cfg.context_window);
        if (plan.cut <= 0 || plan.summarizable_tokens < minSummarizable)
        {
            return (false, "too_little_to_summarize");
        }
        // 摘要标记自身的估算开销:夹在 512–4096 之间,免得把「能省多少」算得太乐观
        long markerCost = Math.Clamp(plan.summarizable_tokens / 6, 128L, 4096L);
        long projectedPost = plan.system_tokens + plan.kept_tokens + markerCost;
        if (!force && used - projectedPost < BudgetCap(cfg.min_token_savings, cfg.context_window))
        {
            return (false, "below_min_savings");
        }
        return (true, "above_threshold");
    }

    /// <summary>
    /// 把「至少多少 token 才值得压 / 至少省多少才动手」按窗口夹一下:不超过窗口的 1/32(下限 200)。
    /// 窗口 ≥ 65536 / ≥ 64000 时结果就是原值(4096 / 2000),口径不变;只有窗口很小时才收紧 ——
    /// 否则小窗口永远达不到固定门槛,压缩永远不触发(自建小窗口端点会撞上)。
    /// </summary>
    internal static long BudgetCap(long wanted, long window) => Math.Max(200L, Math.Min(wanted, Math.Max(200L, window / 32)));

    /// <summary>压之前记一次「压完很快又满」:不连续就清零(旧实现只增不减 ⇒ 三次之后永久失效)。</summary>
    public static void CheckRapidRefill(CompactState cstate, AutoConfig cfg)
    {
        if (cstate.tool_turns_since_compact < cfg.tool_turn_threshold)
        {
            cstate.rapid_refills++;
            if (cstate.rapid_refills >= cfg.max_consecutive_rapid_refills)
            {
                throw new RapidRefillBlocked(
                    "上下文压缩后 " + cstate.tool_turns_since_compact + " 个工具轮又触发压缩,连续 " + cstate.rapid_refills + " 次,已熔断");
            }
            return;
        }
        cstate.rapid_refills = 0;
    }

    /// <summary>压缩成功:清失败计数与工具轮计数;<paramref name="freedHeadroom"/> = 压完确实回到了触发线以下。</summary>
    public static void NoteCompactSuccess(CompactState c, bool freedHeadroom = false)
    {
        c.consecutive_failures = 0;
        c.tool_turns_since_compact = 0;
        if (freedHeadroom)
        {
            c.rapid_refills = 0;
        }
    }

    /// <summary>压缩失败:累计失败数,返回是否已达熔断阈值。</summary>
    public static bool NoteCompactFailure(CompactState c, AutoConfig cfg)
    {
        c.consecutive_failures++;
        return c.consecutive_failures >= cfg.max_consecutive_failures;
    }

    /// <summary>整表清空压缩状态(新回合 / 用户新消息时按口径调用,免得旧会话的历史计数拖累新回合)。</summary>
    public static void Reset(CompactState c)
    {
        c.consecutive_failures = 0;
        c.rapid_refills = 0;
        c.tool_turns_since_compact = 1000000000;
    }

    /// <summary>切点不能落在 tool 消息上(否则工具结果与它的调用被拆开,接口会拒),往前让位。</summary>
    private static int AlignKeepBoundary(List<object> body, int cut)
    {
        cut = Math.Max(0, Math.Min(cut, body.Count));
        while (cut > 0 && cut < body.Count && Role(body[cut]) == "tool")
        {
            cut--;
        }
        return cut;
    }

    /// <summary>一次压缩的切点方案(system 段 / 被摘要段 / 保留段各自的 token)。</summary>
    private readonly struct CutPlan
    {
        public readonly int head;
        public readonly int cut;
        public readonly long system_tokens;
        public readonly long summarizable_tokens;
        public readonly long kept_tokens;

        public CutPlan(int head, int cut, long systemTokens, long summarizable, long kept)
        {
            this.head = head;
            this.cut = cut;
            system_tokens = systemTokens;
            summarizable_tokens = summarizable;
            kept_tokens = kept;
        }
    }

    /// <summary>按 token 预算算切点(<paramref name="keepOverride"/> 为 null 时按 keep_tail_tokens 算)。</summary>
    private static CutPlan Plan(List<object>? messages0, AutoConfig cfg, int? keepOverride, bool force = false)
    {
        List<object> messages = messages0 ?? new List<object>();
        int head = 0;
        while (head < messages.Count && Role(messages[head]) == "system")
        {
            head++;
        }
        List<object> body = messages.Count > head ? messages.GetRange(head, messages.Count - head) : new List<object>();
        long systemTokens = head > 0 ? Tokens.EstimateMessages(messages.GetRange(0, head)) : 0;
        int keep = keepOverride ?? TokenTailCount(body, cfg, Tokens.EstimateMessages(body));
        keep = Math.Max(0, Math.Min(keep, body.Count));
        int cut = AlignKeepBoundary(body, body.Count - keep);
        long summarizable = cut > 0 ? Tokens.EstimateMessages(body.GetRange(0, cut)) : 0;
        long kept = cut > 0 ? Tokens.EstimateMessages(body.GetRange(cut, body.Count - cut)) : Tokens.EstimateMessages(body);
        return new CutPlan(head, cut, systemTokens, summarizable, kept);
    }

    /// <summary>尾部保留几条:按 token 预算从后往前装,并至少留 keep_tail_min_messages 条。</summary>
    private static int TokenTailCount(List<object> body, AutoConfig cfg, long bodyTokens)
    {
        // 预算护栏:尾巴最多占当前历史的一半 —— 否则「历史比尾巴还短」时一条都摘要不了,
        // 压缩永远不动手(小窗口 / 自检里那种手工配置会撞上)。这不是按条数保留,只是给预算加个上限。
        long budget = Math.Max(0, cfg.keep_tail_tokens);
        budget = Math.Min(budget, Math.Max(1024L, bodyTokens / 2));
        int minKeep = (int)Math.Max(1, cfg.keep_tail_min_messages);
        long acc = 0;
        int keep = 0;
        for (int i = body.Count - 1; i >= 0; i--)
        {
            long t = Tokens.EstimateMessages(new List<object> { body[i] });
            if (keep >= minKeep && acc + t > budget)
            {
                break;
            }
            acc += t;
            keep++;
        }
        return keep;
    }

    /// <summary>
    /// 把前段历史摘要成一条 [历史摘要] 消息;摘要为空时抛 ValueError(宁可不换,也不丢历史)。
    /// 旧签名保留(摘要回调只关心要压的消息)。
    /// </summary>
    public static CompactionResult CompactConversation(List<object>? messages0, AutoConfig cfg, Func<List<object>, string> summarize, bool force = false)
        => CompactConversation(messages0, cfg, (_, slice) => summarize(slice), force);

    /// <summary>
    /// AI6:带「已有摘要」的版本 —— <paramref name="summarize"/> 收到
    /// (更早对话的既有摘要正文, 本次要压的消息)。既有摘要来自最后一条 compact_* 标记,
    /// 它的正文原样并进摘要输入(不再被当成普通消息重摘要一遍);标记之前的历史直接丢弃。
    /// 压完仍高于触发线时收窄切点再压一次(最多两次摘要调用),避免「压完立刻又触发」。
    /// </summary>
    public static CompactionResult CompactConversation(List<object>? messages0, AutoConfig cfg, Func<string, List<object>, string> summarize, bool force = false)
    {
        List<object> messages = new List<object>(messages0 ?? new List<object>());
        long before = Tokens.EstimateMessages(messages);
        long threshold = AutoThreshold(cfg);
        int? keepOverride = null;
        CompactionResult? last = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            CutPlan plan = Plan(messages, cfg, keepOverride, force);
            if (plan.cut <= 0)
            {
                return last ?? new CompactionResult
                {
                    messages = messages,
                    pre_token_count = before,
                    post_token_count = before,
                    kept_message_count = Math.Max(0, messages.Count - plan.head),
                };
            }
            List<object> body = messages.GetRange(plan.head, messages.Count - plan.head);
            List<object> old = body.GetRange(0, plan.cut);
            List<object> kept = body.GetRange(plan.cut, body.Count - plan.cut);
            (string prior, List<object> fresh) = SplitPriorSummary(old);
            string summary = summarize(prior, fresh);
            if (Py.Strip(summary ?? "").Length == 0)
            {
                throw new ValueError("摘要为空,拒绝替换历史");
            }
            // 摘要标记要带上被摘要到的最后一条消息 id(参考版的 compact_<id>):
            // 下一轮靠它认出来「这段已经压过了」,不会每轮从头再压一遍
            string tailId = "";
            for (int i = 0; i < old.Count; i++)
            {
                object? id = old[i] is PyDict d ? d.Get("id") : null;
                tailId = Py.Str(Py.Truthy(id) ? id : "idx_" + (plan.head + i));
            }
            var marker = PyDict.Of(
                "role", "user",
                "content", "[历史摘要]\n" + Py.Strip(summary) + "\n(以上是更早对话的摘要,继续当前任务。)",
                "id", "compact_" + tailId,
                "keep", (long)kept.Count);

            var result = messages.GetRange(0, plan.head);
            result.Add(marker);
            result.AddRange(kept);
            last = new CompactionResult
            {
                messages = result,
                pre_token_count = before,
                post_token_count = Tokens.EstimateMessages(result),
                summarized_message_count = old.Count,
                kept_message_count = kept.Count,
                prior_summary = prior,
            };
            // 预算校验(§2.4.1 第 3 条):压完还在触发线以上、而且尾部**还有可继续收窄的余量**时,
            // 收窄一半再压一次(最多两次摘要调用)。尾部已经压到 keep_tail_min_messages 就不再白花一次摘要请求 ——
            // 那种情况多半是窗口本身设得比模型真实窗口大,收窄也救不回来(界面会提示去设置里调小)。
            int minKeep = (int)Math.Max(1, cfg.keep_tail_min_messages);
            if (last.post_token_count < threshold || kept.Count <= minKeep || attempt == 1)
            {
                return last;
            }
            keepOverride = Math.Max(minKeep, kept.Count / 2);
        }
        return last!;
    }

    /// <summary>
    /// 找出「已有的历史摘要」:最后一条 id 以 compact_ 开头的消息。
    /// 它的正文当既有摘要返回(剥掉 [历史摘要] / 说明行这些包装),其余 compact_* 标记从待摘要消息里摘掉。
    /// </summary>
    private static (string prior, List<object> fresh) SplitPriorSummary(List<object> old)
    {
        int lastIdx = -1;
        for (int i = 0; i < old.Count; i++)
        {
            if (old[i] is PyDict d
                && Py.S(d.Get("id")).StartsWith("compact_", StringComparison.Ordinal))
            {
                lastIdx = i;
            }
        }
        if (lastIdx < 0)
        {
            return ("", new List<object>(old));
        }
        string prior = MarkerBody(Py.S(((PyDict)old[lastIdx]).Get("content")));
        // 所有 compact_* 标记都不进待摘要消息(它们的正文已经由 prior 原样带过去)
        var fresh = new List<object>();
        foreach (object item in old)
        {
            if (item is PyDict d && Py.S(d.Get("id")).StartsWith("compact_", StringComparison.Ordinal))
            {
                continue;
            }
            fresh.Add(item);
        }
        return (prior, fresh);
    }

    /// <summary>剥掉摘要标记的包装行,只留摘要正文。</summary>
    internal static string MarkerBody(string? content)
    {
        string text = Py.Strip(content ?? "");
        if (text.StartsWith("[历史摘要]", StringComparison.Ordinal)) // i18n:ignore(摘要标记的固定前缀)
        {
            text = Py.Strip(text.Substring("[历史摘要]".Length)); // i18n:ignore(同上)
        }
        const string tail = "(以上是更早对话的摘要,继续当前任务。)"; // i18n:ignore(摘要标记里给模型看的固定尾巴)
        if (text.EndsWith(tail, StringComparison.Ordinal))
        {
            text = Py.Strip(text.Substring(0, text.Length - tail.Length));
        }
        return text;
    }
}