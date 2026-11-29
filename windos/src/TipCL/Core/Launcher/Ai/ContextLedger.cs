using System;
using System.Collections.Generic;

namespace TipCL.Core.Launcher.Ai;

/// <summary>
/// 每会话一行上下文账。provider 回传的 usage 是真值锚点,锚点之后新增的消息按估算累加;
/// 没有锚点时整体估算。改造前每个 <c>AiAgent</c> 实例各持一份 <c>TokenState</c>,实例每轮新建 ⇒
/// 真值锚点每轮丢失,占用退化成「整段字符启发式估算」。
/// 账本按 chatId 挂在 <see cref="ContextBook"/> 上,跨轮、跨重启(落进 ai_chats.json 的可选键 ctx)保留。
/// </summary>
public sealed class ContextLedger
{
	/// <summary>留给输出的余量:压缩触发线 = EffectiveWindow − (ai_max_tokens + 这个值)。</summary>
	public const long ReserveMargin = 1024L;

	/// <summary>解析出的窗口(由 <see cref="Configure"/> 按设置刷新)。</summary>
	public long window;

	/// <summary>预留给输出与余量的 token 数 = ai_max_tokens + <see cref="ReserveMargin"/>。</summary>
	public long reserve;

	/// <summary>provider 回传的 prompt_tokens(真值锚点),0 = 还没有真值。</summary>
	public long anchor_tokens;

	/// <summary>真值对应「已发送消息条数」。</summary>
	public long anchor_index;

	/// <summary>溢出实测出的更小窗口(0 = 未知);有效窗口 = min(window, learned_window)。</summary>
	public long learned_window;

	/// <summary>"provider_usage" | "estimate"。</summary>
	public string source = "estimate";

	/// <summary>最后一次校准的 unix 秒。</summary>
	public long updated;

	/// <summary>provider 报的缓存命中 token(只用于说明,不参与判定)。</summary>
	public long cached_tokens;

	/// <summary>沿用 <see cref="Tokens.UpdateFromUsage"/> 的既有校准逻辑,避免大面积改签名。</summary>
	internal readonly TokenState state = new TokenState();

	/// <summary>有效窗口:学到的更小窗口优先(溢出实测),否则用解析出的窗口。</summary>
	public long EffectiveWindow
	{
		get
		{
			long w = ((window > 0L) ? window : ContextWindow.DefaultCustomTokens);
			if (learned_window > 0L && learned_window < w)
			{
				w = learned_window;
			}
			return w;
		}
	}

	/// <summary>当前占用:有锚点 = 锚点 + 锚点之后新增消息的估算;无锚点 = 整体估算。</summary>
	public long Used(List<object> messages)
	{
		return Tokens.CurrentInputTokens(messages, state);
	}

	/// <summary>还剩多少(有效窗口 − 当前占用),不小于 0。</summary>
	public long Remaining(List<object> messages)
	{
		long left = EffectiveWindow - Used(messages);
		return (left > 0L) ? left : 0L;
	}

	/// <summary>当前占用 / 有效窗口,夹在 0..1(界面的占用环用)。</summary>
	public double Ratio(List<object> messages)
	{
		long w = EffectiveWindow;
		if (w <= 0L)
		{
			return 0.0;
		}
		double r = (double)Used(messages) / (double)w;
		if (r < 0.0)
		{
			return 0.0;
		}
		if (r > 1.0)
		{
			return 1.0;
		}
		return r;
	}

	/// <summary>按设置刷新窗口与预留。每回合入口调一次。</summary>
	public void Configure(PyDict settings)
	{
		window = ContextWindow.Resolve(settings);
		reserve = Client.MaxOutputTokens(settings ?? new PyDict()) + ReserveMargin;
		updated = (long)Py.Time();
	}

	/// <summary>
	/// 丢掉真值锚点(压缩 / 裁剪把消息表换掉之后调):锚点对应的是旧的消息表,
	/// 继续用它会把占用算大;下一次 provider usage 回来会重新锚上。
	/// </summary>
	public void ResetAnchor()
	{
		state.base_tokens = 0L;
		state.base_msg_index = 0L;
		state.source = "estimate";
		anchor_tokens = 0L;
		anchor_index = 0L;
		source = "estimate";
	}

	/// <summary>校准真值锚点。键名 OpenAI / Anthropic 都认(含 prompt_tokens_details.cached_tokens),见 Tokens.UpdateFromUsage。</summary>
	public void Observe(PyDict usage, long messageCount)
	{
		usage = usage ?? new PyDict();
		long prompt = Tokens.UsageInt(usage, "prompt_tokens", "input_tokens");
		Tokens.UpdateFromUsage(state, usage, messageCount);
		cached_tokens = state.cache_read;
		if (prompt > 0L)
		{
			anchor_tokens = prompt;
			anchor_index = messageCount;
			source = "provider_usage";
		}
		updated = (long)Py.Time();
	}

	/// <summary>溢出实测:把有效窗口压到这次的 90%(不小于 8,192),下轮按更小的窗口算。</summary>
	public void ObserveOverflow(long usedAtFailure)
	{
		long learned = usedAtFailure * 9L / 10L;
		learned_window = Math.Max(ContextWindow.MinTokens, learned);
		updated = (long)Py.Time();
	}

	/// <summary>落盘用的字典(缺省键可省,老存档照常读)。</summary>
	public PyDict Save()
	{
		PyDict d = PyDict.Of("window", window, "reserve", reserve, "anchor_tokens", anchor_tokens, "anchor_index", anchor_index, "source", ((source == null) ? "estimate" : source), "updated", updated);
		if (learned_window > 0L)
		{
			d["learned_window"] = learned_window;
		}
		if (cached_tokens > 0L)
		{
			d["cached_tokens"] = cached_tokens;
		}
		return d;
	}

	/// <summary>从存档恢复。键可缺省:一个都没有就当「没有账本」,按估算走。</summary>
	public static ContextLedger FromSaved(PyDict saved)
	{
		ContextLedger l = new ContextLedger();
		if (saved == null)
		{
			return l;
		}
		l.window = _Int(saved, "window");
		l.reserve = _Int(saved, "reserve");
		l.anchor_tokens = _Int(saved, "anchor_tokens");
		l.anchor_index = _Int(saved, "anchor_index");
		l.learned_window = _Int(saved, "learned_window");
		l.cached_tokens = _Int(saved, "cached_tokens");
		l.updated = _Int(saved, "updated");
		string src = Py.Strip(Py.S(saved.Get("source")));
		l.source = ((src.Length > 0) ? src : "estimate");
		if (l.anchor_tokens > 0L)
		{
			l.state.base_tokens = l.anchor_tokens;
			l.state.base_msg_index = l.anchor_index;
			l.state.cache_read = l.cached_tokens;
			l.state.source = "provider_usage";
			l.source = "provider_usage";
		}
		return l;
	}

	private static long _Int(PyDict d, string k)
	{
		object o = d.Get(k);
		if (o == null)
		{
			return 0L;
		}
		try
		{
			return Py.Int(o);
		}
		catch (Exception)
		{
			return 0L;
		}
	}
}

/// <summary>
/// chatId → <see cref="ContextLedger"/>。进程内一份,按最近访问淘汰(容量 <see cref="MAX_CHATS"/>);
/// 落盘交给 <see cref="Store"/>(ai_chats.json 的 chat 行可选键 ctx)。
/// 这是「跨轮真值不丢」的关键:<c>Agent</c> 不再自己 <c>new TokenState()</c>,改用 <see cref="For"/>。
/// </summary>
public static class ContextBook
{
	/// <summary>内存里最多同时留几个会话的账(超了淘汰最久没访问的)。</summary>
	public const int MAX_CHATS = 64;

	private static readonly object _GATE = new object();

	private static readonly Dictionary<string, ContextLedger> _BOOK = new Dictionary<string, ContextLedger>();

	private static readonly Dictionary<string, long> _TOUCH = new Dictionary<string, long>();

	private static long _TICK;

	private static string _Key(string chatId)
	{
		return string.IsNullOrEmpty(chatId) ? "active" : chatId;
	}

	/// <summary>取会话的账(没有就建一本空账)。</summary>
	public static ContextLedger For(string chatId)
	{
		string key = _Key(chatId);
		lock (_GATE)
		{
			if (!_BOOK.TryGetValue(key, out ContextLedger l))
			{
				if (_BOOK.Count >= MAX_CHATS)
				{
					_evict();
				}
				l = new ContextLedger();
				_BOOK[key] = l;
			}
			_TOUCH[key] = ++_TICK;
			return l;
		}
	}

	/// <summary>只看不建(不会把闲置会话挤进内存)。</summary>
	public static ContextLedger Peek(string chatId)
	{
		lock (_GATE)
		{
			return _BOOK.TryGetValue(_Key(chatId), out ContextLedger l) ? l : null;
		}
	}

	/// <summary>存档恢复。内存里已有这本账就用内存的(它更新),不拿旧存档覆盖。</summary>
	public static void Load(string chatId, PyDict saved)
	{
		if (string.IsNullOrEmpty(chatId) || saved == null || saved.Count == 0)
		{
			return;
		}
		lock (_GATE)
		{
			if (_BOOK.ContainsKey(chatId))
			{
				return;
			}
			_BOOK[chatId] = ContextLedger.FromSaved(saved);
			_TOUCH[chatId] = ++_TICK;
			if (_BOOK.Count > MAX_CHATS)
			{
				_evict();
			}
		}
	}

	/// <summary>交给 <see cref="Store"/> 写盘;没跟踪过这个会话就返回 null(不往存档里塞空账)。</summary>
	public static PyDict Save(string chatId)
	{
		if (string.IsNullOrEmpty(chatId))
		{
			return null;
		}
		lock (_GATE)
		{
			return _BOOK.TryGetValue(chatId, out ContextLedger l) ? l.Save() : null;
		}
	}

	/// <summary>删对话时一起丢掉。</summary>
	public static void Forget(string chatId)
	{
		if (string.IsNullOrEmpty(chatId))
		{
			return;
		}
		lock (_GATE)
		{
			_BOOK.Remove(chatId);
			_TOUCH.Remove(chatId);
		}
	}

	/// <summary>整表清空(测试隔离用)。</summary>
	public static void Clear()
	{
		lock (_GATE)
		{
			_BOOK.Clear();
			_TOUCH.Clear();
			_TICK = 0L;
		}
	}

	/// <summary>满了淘汰最久没访问的一本(调用方已持锁)。</summary>
	private static void _evict()
	{
		string oldest = null;
		long oldestTick = long.MaxValue;
		foreach (KeyValuePair<string, long> item in _TOUCH)
		{
			if (item.Value < oldestTick)
			{
				oldestTick = item.Value;
				oldest = item.Key;
			}
		}
		if (oldest != null)
		{
			_BOOK.Remove(oldest);
			_TOUCH.Remove(oldest);
		}
	}
}