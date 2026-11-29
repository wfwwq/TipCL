// AI6-A1(上下文管理):每会话一行「上下文账本」(新增文件)。
//
// 来源与兼容口径:照 Windows 树 windos/src/TipCL/Core/Launcher/Ai/ContextLedger.cs 的同名同语义实现
// (AI6 任务书 §2.2),并把 Windows 侧 Tokens.UpdateFromUsage 的既有校准逻辑搬进来 —— 两边都用
// provider 回传的 prompt_tokens 当真值锚点,锚点之后新增的消息才走本地估算。
//
// 为什么要有它:Linux 侧原来每个 AiAgent 实例各 new 一份 TokenState,而实例**每一轮都新建**
// ⇒ provider 回传的真值锚点每轮丢失,压缩触发只能退回整体估算(噪声大、偏大)。
// 账本按 chatId 记账,跨轮、跨重启(落进 ai_chats.json 的 chat 行 ctx 键)都保留。
//
// 老存档兼容:ctx 是**新增可选键**,缺省 = 无账本(全按本地估算),不动任何已有键的语义。
using System;
using System.Collections.Generic;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>一个对话的上下文占用账本:窗口 + 预留 + provider 真值锚点 + 溢出实测窗口。</summary>
public sealed class ContextLedger
{
    /// <summary>解析出的上下文窗口(tokens)。</summary>
    public long window = ContextWindow.DefaultCustomTokens;

    /// <summary>预留输出余量:占用到「有效窗口 − reserve」就该压缩。</summary>
    public long reserve;

    /// <summary>provider 回传的 prompt_tokens(真值锚点);0 = 还没有真值。</summary>
    public long anchor_tokens;

    /// <summary>真值对应的「已发送消息条数」(估算从这之后累加)。</summary>
    public long anchor_index;

    /// <summary>溢出实测出的更小窗口(0 = 未知);有效窗口 = min(window, learned_window)。</summary>
    public long learned_window;

    /// <summary>provider_usage(有真值锚点)/ estimate(纯本地估算)。</summary>
    public string source = "estimate";

    /// <summary>最后一次更新的 unix 秒。</summary>
    public long updated;

    /// <summary>上一次响应的输出 token(账本只观测、不参与预算)。</summary>
    public long last_output_tokens;

    /// <summary>命中缓存的输入 token(有真值时才有效)。</summary>
    public long cache_read;

    /// <summary>有效窗口:溢出实测过的更小窗口优先(夹到最小 8192,免得被压到不可用)。</summary>
    public long EffectiveWindow
    {
        get
        {
            long w = learned_window > 0 ? Math.Min(window, learned_window) : window;
            return Math.Max(ContextWindow.MinTokens, w);
        }
    }

    /// <summary>当前占用:有锚点 = 锚点真值 + 锚点之后新增消息的估算;无锚点 = 整体估算。</summary>
    public long Used(List<object>? messages)
    {
        messages ??= new List<object>();
        if (source == "provider_usage" && anchor_tokens > 0 && anchor_index >= 0 && anchor_index <= messages.Count)
        {
            int start = (int)anchor_index;
            return anchor_tokens + Tokens.EstimateMessages(messages.GetRange(start, messages.Count - start));
        }
        return Tokens.EstimateMessages(messages);
    }

    /// <summary>还剩多少 token 可用(负数表示已经超出)。</summary>
    public long Remaining(List<object>? messages) => EffectiveWindow - Used(messages);

    /// <summary>占用比(0..1),界面占用环读它。</summary>
    public double Ratio(List<object>? messages)
    {
        long w = EffectiveWindow;
        if (w <= 0)
        {
            return 0;
        }
        return Math.Clamp((double)Used(messages) / w, 0, 1);
    }

    /// <summary>按设置解析窗口与预留(内置网关强制 258K,自定义按用户值)。</summary>
    public ContextLedger Configure(PyDict? settings)
    {
        window = ContextWindow.Resolve(settings);
        reserve = ContextWindow.Reserve(settings);
        return this;
    }

    /// <summary>用 provider 回传的 usage 校准真值锚点(OpenAI / Anthropic 两种键名都认,含缓存命中)。</summary>
    public void Observe(PyDict? usage, long messageCount)
    {
        usage ??= new PyDict();
        long input = Tokens.UsageInt(usage, "prompt_tokens", "input_tokens");
        long output = Tokens.UsageInt(usage, "completion_tokens", "output_tokens");
        long cacheRead = Py.Int(Py.Or(Slot(usage, "prompt_tokens_details", "cached_tokens"), Slot(usage, "cache_read_input_tokens", null), 0L));
        if (input > 0)
        {
            anchor_tokens = input;
            anchor_index = messageCount;
            cache_read = cacheRead;
            source = "provider_usage";
        }
        last_output_tokens = output;
        updated = (long)Py.Time();
    }

    /// <summary>实测溢出:把「这次失败的占用」的九成当成模型真实窗口(下次触发线随之下降)。</summary>
    public void ObserveOverflow(long usedAtFailure)
    {
        if (usedAtFailure <= 0)
        {
            return;
        }
        long learned = usedAtFailure * 9 / 10;
        learned_window = Math.Max(ContextWindow.MinTokens, learned);
        updated = (long)Py.Time();
    }

    /// <summary>消息被重写(压缩 / 撤回 / 重载)后真值锚点不再对应,丢掉它退回本地估算。</summary>
    public void InvalidateAnchor()
    {
        anchor_tokens = 0;
        anchor_index = 0;
        source = "estimate";
        updated = (long)Py.Time();
    }

    /// <summary>给 Compact / Tokens 旧签名用的只读视图(过渡期两套口径共存,值完全一致)。</summary>
    public TokenState View() => new()
    {
        base_tokens = anchor_tokens,
        base_msg_index = anchor_index,
        cache_read = cache_read,
        last_output_tokens = last_output_tokens,
        source = source,
    };

    /// <summary>存档行(交给 Store 写进 chat 的 ctx 键)。</summary>
    public PyDict ToDict() => PyDict.Of(
        "window", window,
        "reserve", reserve,
        "anchor_tokens", anchor_tokens,
        "anchor_index", anchor_index,
        "learned_window", learned_window,
        "source", source,
        "updated", updated);

    /// <summary>从存档行恢复(键可缺省;非法值一律按缺省处理,老存档照常)。</summary>
    public static ContextLedger FromDict(PyDict? saved)
    {
        var ledger = new ContextLedger();
        if (saved == null || saved.Count == 0)
        {
            return ledger;
        }
        ledger.window = IntOr(saved, "window", ledger.window);
        ledger.reserve = IntOr(saved, "reserve", 0);
        ledger.anchor_tokens = IntOr(saved, "anchor_tokens", 0);
        ledger.anchor_index = IntOr(saved, "anchor_index", 0);
        ledger.learned_window = IntOr(saved, "learned_window", 0);
        ledger.last_output_tokens = IntOr(saved, "last_output_tokens", 0);
        ledger.cache_read = IntOr(saved, "cache_read", 0);
        ledger.updated = IntOr(saved, "updated", 0);
        string src = Py.S(saved.Get("source"));
        ledger.source = src.Length > 0 ? src : (ledger.anchor_tokens > 0 ? "provider_usage" : "estimate");
        return ledger;
    }

    private static object? Slot(PyDict usage, string outer, string? inner)
    {
        object? v = usage.Get(outer);
        if (inner == null)
        {
            return v;
        }
        return v is PyDict d ? d.Get(inner) : null;
    }

    private static long IntOr(PyDict row, string key, long fallback)
    {
        object? raw = row.Get(key);
        if (raw == null)
        {
            return fallback;
        }
        try
        {
            return Py.Int(raw);
        }
        catch (Exception ex) when (ex is TypeError || ex is ValueError)
        {
            return fallback;
        }
    }
}

/// <summary>chatId → 账本(内存),并负责落进 ai_chats.json 的 chat 行。</summary>
public static class ContextBook
{
    private static readonly object Lock = new();

    private static readonly Dictionary<string, ContextLedger> Rows = new();

    /// <summary>取(必要时新建)某个对话的账本。窗口按缺省;要按设置解析就再调 <see cref="ContextLedger.Configure"/>。</summary>
    public static ContextLedger For(string? chatId)
    {
        string id = Key(chatId);
        lock (Lock)
        {
            if (!Rows.TryGetValue(id, out ContextLedger? row) || row == null)
            {
                row = Rows[id] = new ContextLedger();
            }
            return row;
        }
    }

    /// <summary>取账本并按设置解析窗口与预留(内置网关强制 258K)。</summary>
    public static ContextLedger For(string? chatId, PyDict? settings) => For(chatId).Configure(settings);

    /// <summary>从存档恢复一个对话的账本(还没有就建;键可缺省)。</summary>
    public static void Load(string? chatId, PyDict? saved)
    {
        ContextLedger ledger = ContextLedger.FromDict(saved);
        lock (Lock)
        {
            Rows[Key(chatId)] = ledger;
        }
    }

    /// <summary>导出某个对话的账本(没有 / 空账本返回空字典,交给 Store 写盘)。</summary>
    public static PyDict Save(string? chatId)
    {
        string id = Key(chatId);
        lock (Lock)
        {
            if (!Rows.TryGetValue(id, out ContextLedger? row) || row == null)
            {
                return new PyDict();
            }
            return row.ToDict();
        }
    }

    /// <summary>忘掉某个对话的账本(删对话 / 清空对话时用)。</summary>
    public static void Forget(string? chatId)
    {
        lock (Lock)
        {
            Rows.Remove(Key(chatId));
        }
    }

    /// <summary>清空全部账本(测试用;进程内单例不该被上个用例污染)。</summary>
    public static void Clear()
    {
        lock (Lock)
        {
            Rows.Clear();
        }
    }

    private static string Key(string? chatId) => string.IsNullOrEmpty(chatId) ? "active" : chatId!;
}
