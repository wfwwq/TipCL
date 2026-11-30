// i18n:ignore-file（宿主↔插件的协议错误文案；界面文案一律走 Tr）
// 插件驱动 AI 对话（Linux）：DESIGN §4 ai.chats.* / §5 并发规则。
//
// 与界面的关系：
//   · 对话存档只有一份：TipCL.Core.Launcher.Ai.Store（ai_chats.json），插件 create/list/state
//     读写的都是用户界面里那份，不另存一套；
//   · 回合引擎复用 Linux 的 AiAgent（工具循环 / 上下文压缩 / 会话事件日志都走同一条路径），
//     App 通过 RunnerFactory 注入真实 ToolRunner（IApi 后端）；没有注入时用一个「工具不可用」的
//     空后端，纯文本对话照常。
//
// 并发：同一时间只跑一个插件回合（与 Windows 版一致）。同一对话再发：
//   · auto  —— Linux 的 AiAgent 没有「中途插话」，按 queue 处理（下一回合自动发出），如实返回 mode:"queue"；
//   · queue —— 排队；
//   · steer —— 返回 {ok:false, error:"unsupported"}（不假装能插话）。
// 正在跑**别的**对话时一律 busy。
//
// 事件：每个对话一条递增 seq 的环形缓冲（2000 条），同时以 ai.event 推给订阅的插件。
// 事件名/载荷照 Windows 版 PluginAgentBridge：turn/start、user/message、assistant/delta、
// assistant/reasoning、assistant/message、tool/start、tool/result、turn/end。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Core.Plugins;

/// <summary>插件侧 AI 会话服务。宿主 API 持有一个；App 通过 <see cref="RunnerFactory"/> 注入真实工具后端。</summary>
public sealed class PluginSessions
{
	public const int EventCapacity = 2000;

	public const int DeltaFlushChars = 120;

	public const int DeltaFlushMs = 120;

	private sealed class Queued
	{
		public string Text = "";

		public List<object>? Images;

		public string Plugin = "";
	}

	private readonly IPluginHostApiHost _host;

	private readonly object _lock = new object();

	private readonly object _eventLock = new object();

	private readonly Dictionary<string, ChatLog> _logs = new Dictionary<string, ChatLog>(StringComparer.Ordinal);

	/// <summary>当前对话的排队消息（同一时间只有一个回合，所以一份队列就够）。</summary>
	private readonly List<Queued> _queue = new List<Queued>();

	private string _runningChat = "";

	private CancellationTokenSource? _cts;

	/// <summary>App 注入：真实 ToolRunner（IApi 后端）。null 时用纯文本空后端。</summary>
	public Func<ToolRunner>? RunnerFactory;

	/// <summary>App 注入：写操作确认（plugin, label, reason）→ 是否允许。null = 一律拒绝（安全兜底）。</summary>
	public Func<string, string, string, bool>? Confirm;

	/// <summary>App 注入：在界面里聚焦对话（plugin, chatId, view）。</summary>
	public Action<string, string, string>? Open;

	public PluginSessions(IPluginHostApiHost host)
	{
		_host = host ?? throw new ArgumentNullException(nameof(host));
	}

	public string RunningChat()
	{
		lock (_lock)
		{
			return _runningChat;
		}
	}

	public bool Exists(string chatId)
	{
		if (string.IsNullOrEmpty(chatId))
		{
			return false;
		}
		return Store.GetChat(Store.Load(), chatId) != null;
	}

	/// <summary>新建对话（写进界面同一份 ai_chats.json）。open=false 时不改 active_id。</summary>
	public string CreateChat(string preset, string view, string title, bool makeActive)
	{
		PyDict data = Store.Load();
		object? prevActive = data.Get("active_id");
		PyDict chat = Store.NewChat(data);
		chat["preset"] = preset ?? "";
		chat["view"] = view ?? "";
		if (!string.IsNullOrEmpty(title))
		{
			chat["title"] = Py.Slice(title, null, 40);
		}
		if (!makeActive && prevActive != null && Store.GetChat(data, prevActive) != null)
		{
			data["active_id"] = prevActive;
		}
		Store.Save(data);
		return Py.S(chat.Get("id"));
	}

	/// <summary>
	/// ai.chats.create：建对话（可选带预设/标题/视图），prompt 非空时立刻发一条。
	/// open 的「在界面里聚焦」由 PluginHostApi 走 ui 后端，不在这里。
	/// </summary>
	public PyDict Create(string plugin, string preset, string title, string view, string prompt, bool open, object images)
	{
		string full = AiPresets.ResolveId(plugin, preset);
		AiPreset? p = full.Length > 0 ? AiPresets.Get(full) : null;
		if (string.IsNullOrEmpty(view) && p != null)
		{
			view = p.View;
		}
		string chatId = CreateChat(full, view ?? "", title, open);
		_host.PublishEvent("ai.chat.created", PyDict.Of("chatId", chatId, "preset", full, "view", view ?? "", "plugin", plugin ?? ""));
		PyDict result = PyDict.Of("chatId", chatId);
		if (!string.IsNullOrEmpty(prompt))
		{
			result["send"] = Send(plugin, chatId, prompt, "auto", images);
		}
		if (open)
		{
			Open?.Invoke(plugin, chatId, view ?? "");
		}
		return result;
	}

	/// <summary>ai.chats.list：全部对话（与界面共用），带 running / active。</summary>
	public List<object> List()
	{
		PyDict data = Store.Load();
		string running = RunningChat();
		List<object> r = new List<object>();
		foreach (PyDict c in Py.ListOr(data.Get("chats")).OfType<PyDict>())
		{
			string id = Py.S(c.Get("id"));
			r.Add(PyDict.Of(
				"chatId", id,
				"title", Py.S(c.Get("title")),
				"preset", Py.S(c.Get("preset")),
				"view", Py.S(c.Get("view")),
				"updatedAt", Py.IntOr(c.Get("updated"), 0L) * 1000,
				"running", id == running && id.Length > 0,
				"active", Py.Eq(data.Get("active_id"), id)));
		}
		return r;
	}

	/// <summary>ai.chats.events：seq &gt; from 的事件。</summary>
	public PyDict Events(string chatId, long from)
	{
		if (string.IsNullOrEmpty(chatId))
		{
			throw new PluginRpcException("invalid_args", "缺少 chatId");
		}
		if (from < 0)
		{
			throw new PluginRpcException("invalid_args", "from 不能是负数");
		}
		lock (_eventLock)
		{
			if (!_logs.TryGetValue(chatId, out ChatLog? log))
			{
				return PyDict.Of("seq", 0L, "events", new List<object>());
			}
			List<object> events = log.Events.Where((PyDict e) => Py.Int(e["seq"]) > from).Select((PyDict e) => (object)e.Copy()).ToList();
			return PyDict.Of("seq", log.Seq, "events", events);
		}
	}

	public PyDict StateOf(string chatId)
	{
		if (string.IsNullOrEmpty(chatId))
		{
			throw new PluginRpcException("invalid_args", "缺少 chatId");
		}
		long seq;
		lock (_eventLock)
		{
			seq = _logs.TryGetValue(chatId, out ChatLog? log) ? log.Seq : 0L;
		}
		return PyDict.Of("running", RunningChat() == chatId, "seq", seq);
	}

	/// <summary>ai.chats.send。规则见文件头。</summary>
	public PyDict Send(string plugin, string chatId, string text, string mode, object images)
	{
		text = (text ?? "").Trim();
		mode = string.IsNullOrEmpty(mode) ? "auto" : mode;
		if (mode != "auto" && mode != "queue" && mode != "steer")
		{
			throw new PluginRpcException("invalid_args", "mode 只能是 auto / queue / steer");
		}
		if (text.Length == 0)
		{
			return PyDict.Of("ok", false, "mode", mode, "error", "empty");
		}
		if (string.IsNullOrEmpty(chatId) || !Exists(chatId))
		{
			return PyDict.Of("ok", false, "mode", mode, "error", "not_found");
		}
		List<object>? paths = ToImagePaths(plugin, images);
		CancellationTokenSource? startCts = null;
		lock (_lock)
		{
			string running = _runningChat;
			if (running.Length > 0 && running != chatId)
			{
				return PyDict.Of("ok", false, "mode", mode, "error", "busy");
			}
			if (running.Length > 0)
			{
				if (mode == "steer")
				{
					return PyDict.Of("ok", false, "mode", "steer", "error", "unsupported", "message", "Linux 版不支持中途插话，请用 queue 或等这一轮结束");
				}
				_queue.Add(new Queued { Text = text, Images = paths, Plugin = plugin });
				return PyDict.Of("ok", true, "mode", "queue", "queued", (long)_queue.Count);
			}
			_runningChat = chatId;
			startCts = _cts = new CancellationTokenSource();
		}
		_ = Task.Run(() => RunTurnAsync(plugin, chatId, text, paths, startCts!));
		return PyDict.Of("ok", true, "mode", "start");
	}

	/// <summary>ai.chats.cancel：停当前回合（只停插件发起的；界面自己跑的回合这里看不见）。</summary>
	public PyDict Cancel(string chatId)
	{
		if (string.IsNullOrEmpty(chatId))
		{
			throw new PluginRpcException("invalid_args", "缺少 chatId");
		}
		lock (_lock)
		{
			if (_runningChat == chatId && _cts != null)
			{
				_cts.Cancel();
				_queue.Clear();
				return PyDict.Of("ok", true);
			}
			_queue.Clear();
		}
		return PyDict.Of("ok", false, "error", "not_running");
	}

	// ───────────────────────────── 回合 ─────────────────────────────

	private async Task RunTurnAsync(string plugin, string chatId, string text, List<object>? images, CancellationTokenSource cts)
	{
		string turnId = "t" + DateTime.Now.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
		string instance = SafeInstance();
		StringBuilder visible = new StringBuilder();
		ThinkSplitter splitter = new ThinkSplitter();
		bool finalSent = false;
		string lastToolText = "";
		string error = "";
		string stopReason = "";
		bool done = false;
		List<object> history = new List<object>();
		try
		{
			PyDict data = Store.Load();
			PyDict? chat = Store.GetChat(data, chatId);
			if (chat == null)
			{
				return;
			}
			string presetId = Py.S(chat.Get("preset"));
			AiPreset? preset = presetId.Length > 0 ? AiPresets.Get(presetId) : null;
			history.Add(AiAgent.SystemMessage(instance, "", preset));
			history.AddRange(Store.ApiMessages(Py.ListOr(chat.Get("messages"))));
			PyDict user = PyDict.Of("role", "user", "content", text);
			if (images != null && images.Count > 0)
			{
				user["images"] = images.Cast<object>().ToList();
			}
			history.Add(user);

			AppendEvent(chatId, "turn/start", PyDict.Of("turnId", turnId, "preset", preset?.FullId ?? ""));
			AppendEvent(chatId, "user/message", PyDict.Of("text", text, "source", "plugin", "images", (long)(images?.Count ?? 0)));

			ToolRunner runner = RunnerFactory != null ? RunnerFactory() : new ToolRunner(new UnavailableBackend());
			runner.Instance = instance;
			runner.ChatId = chatId;
			if (Confirm != null)
			{
				runner.Confirm = (call, label, reason, preview) => Task.FromResult((Confirm(plugin, label, reason), false));
			}
			AiAgent agent = new AiAgent(runner, OnAgentEvent)
			{
				ChatId = chatId,
				Preset = preset,
				MaxRounds = (int)Math.Max(1L, AiPresets.EffectiveMaxRounds(preset, Py.IntOr(Config.CONFIG.Get("ai_max_rounds"), 20L))),
			};
			try
			{
				await agent.RunAsync(history, instance, cts.Token).ConfigureAwait(false);
				done = error.Length == 0 && !cts.IsCancellationRequested;
				stopReason = agent.stop_reason;
			}
			catch (OperationCanceledException)
			{
				done = false;
				stopReason = StopReason.CANCELLED;
			}
			catch (Exception ex)
			{
				done = false;
				error = Py.ExcStr(ex);
			}

			FlushDelta(chatId);
			string visibleText = visible.ToString();
			if (!finalSent && visibleText.Trim().Length > 0 && visibleText != lastToolText)
			{
				AppendEvent(chatId, "assistant/message", PyDict.Of("message", PyDict.Of("role", "assistant", "content", TextParts(visibleText))));
				finalSent = true;
			}
			try
			{
				PyDict fresh = Store.Load();
				Store.UpsertMessages(fresh, chatId, history);
			}
			catch (Exception)
			{
				// 存档失败不吞这一轮的事件；下一轮会再写
			}
		}
		catch (Exception ex)
		{
			error = Py.ExcStr(ex);
			done = false;
		}
		finally
		{
			try
			{
				FlushDelta(chatId);
			}
			catch (Exception)
			{
			}
			string reason = done ? "stop" : (cts.IsCancellationRequested || stopReason == StopReason.CANCELLED ? "cancelled" : "error");
			AppendEvent(chatId, "turn/end", PyDict.Of(
				"reason", reason,
				"stopReason", stopReason.Length > 0 ? stopReason : (done ? StopReason.NO_TOOL_CALL : StopReason.ERROR),
				"error", PluginLlm.Redact(error, Config.CONFIG.data)));
			Queued? next = null;
			CancellationTokenSource? nextCts = null;
			lock (_lock)
			{
				_runningChat = "";
				_cts = null;
				if (_queue.Count > 0)
				{
					next = _queue[0];
					_queue.RemoveAt(0);
					_runningChat = chatId;
					nextCts = _cts = new CancellationTokenSource();
				}
			}
			if (next != null)
			{
				_ = Task.Run(() => RunTurnAsync(next.Plugin, chatId, next.Text, next.Images, nextCts!));
			}
			cts.Dispose();
		}

		void OnAgentEvent(AiAgentEvent ev)
		{
			switch (ev.Kind)
			{
			case "delta":
			case "think":
				splitter.Feed(ev.Text, delegate(string t, string s)
				{
					if (t == "assistant/reasoning")
					{
						AppendDelta(chatId, "assistant/reasoning", s);
					}
					else
					{
						visible.Append(s);
						AppendDelta(chatId, "assistant/delta", s);
					}
				});
				break;
			case "tool":
			{
				FlushDelta(chatId);
				string current = visible.ToString();
				List<object> content = TextParts(current);
				if (ev.Call != null)
				{
					content.Add(PyDict.Of("type", "tool-call", "id", ev.Call.id, "name", ev.Call.name, "args", (ev.Call.args ?? new PyDict()).Copy()));
				}
				AppendEvent(chatId, "assistant/message", PyDict.Of("message", PyDict.Of("role", "assistant", "content", content)));
				lastToolText = current;
				// 下一轮模型请求从空的正文与推理状态开始（Windows 的 NewRequest 同一口径）
				visible.Clear();
				splitter.Reset();
				AppendEvent(chatId, "tool/start", PyDict.Of("callId", ev.Call?.id ?? "", "name", ev.Name, "label", ev.Text.Length > 0 ? ev.Text : ev.Name));
				break;
			}
			case "tool_done":
			{
				string result = ev.Call?.result ?? "";
				if (result.Length > 4000)
				{
					result = result.Substring(0, 4000) + "…";
				}
				bool failed = ev.Call != null && ev.Call.status != ToolCallStatus.COMPLETED;
				AppendEvent(chatId, "tool/result", PyDict.Of("callId", ev.Call?.id ?? "", "name", ev.Name, "content", Py.L(PyDict.Of("type", "text", "text", result)), "isError", failed));
				break;
			}
			case "error":
				error = ev.Error.Length > 0 ? ev.Error : ev.Text;
				stopReason = ev.StopReason;
				break;
			case "done":
				done = !cts.IsCancellationRequested;
				stopReason = ev.StopReason;
				break;
			}
		}
	}

	private static List<object> TextParts(string text)
	{
		List<object> content = new List<object>();
		if (!string.IsNullOrEmpty(text))
		{
			content.Add(PyDict.Of("type", "text", "text", text));
		}
		return content;
	}

	private static string SafeInstance()
	{
		try
		{
			return Py.S(Instances.EffectiveDefault());
		}
		catch (Exception)
		{
			return "";
		}
	}

	/// <summary>插件给的图片：路径原样；att_xxx / {attachment:{id}} / {data,mediaType} 转成本地文件。</summary>
	private List<object>? ToImagePaths(string plugin, object images)
	{
		List<object> list = Py.ListOr(images);
		if (list.Count == 0)
		{
			return null;
		}
		List<object> r = new List<object>();
		foreach (object im in list.Take(Images.MAX_PER_TURN))
		{
			if (im is string s)
			{
				string path = PluginAttachments.Resolve(_host.Dirs, plugin, s) ?? s;
				if (path.Length > 0)
				{
					r.Add(path);
				}
			}
			else if (im is PyDict d)
			{
				string? path = null;
				if (d.Get("attachment") is PyDict att)
				{
					path = PluginAttachments.Resolve(_host.Dirs, plugin, Py.S(att.Get("id")));
				}
				else if (d.Get("id") is string aid)
				{
					path = PluginAttachments.Resolve(_host.Dirs, plugin, aid);
				}
				else if (d.Get("data") is string b64)
				{
					try
					{
						byte[] bytes = Convert.FromBase64String(PluginAttachments.StripDataUrl(b64));
						PyDict saved = PluginAttachments.Save(_host.Dirs, plugin, bytes, Py.S(d.Get("mediaType")), Py.S(d.Get("name")));
						path = Py.S(saved.Get("path"));
					}
					catch (Exception ex)
					{
						throw new PluginRpcException("invalid_args", "图片 data 不是合法的 base64：" + ex.Message);
					}
				}
				if (!string.IsNullOrEmpty(path))
				{
					r.Add(path!);
				}
			}
		}
		return r.Count > 0 ? r : null;
	}

	// ───────────────────────────── 会话事件 ─────────────────────────────

	private sealed class ChatLog
	{
		public long Seq;

		public readonly LinkedList<PyDict> Events = new LinkedList<PyDict>();

		public readonly StringBuilder PendingDelta = new StringBuilder();

		public string? PendingType;

		public double PendingSince;

		public bool Running;
	}

	private void AppendEvent(string chatId, string type, PyDict data)
	{
		List<PyDict> outgoing = new List<PyDict>();
		lock (_eventLock)
		{
			ChatLog log = GetLogLocked(chatId);
			PyDict? pending = FlushDeltaLocked(log);
			if (pending != null)
			{
				outgoing.Add(pending);
			}
			if (type == "turn/start")
			{
				log.Running = true;
			}
			else if (type == "turn/end")
			{
				log.Running = false;
			}
			outgoing.Add(AddLocked(log, type, data));
		}
		foreach (PyDict ev in outgoing)
		{
			PublishOne(chatId, ev);
		}
	}

	private void AppendDelta(string chatId, string type, string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return;
		}
		PyDict? ev = null;
		lock (_eventLock)
		{
			ChatLog log = GetLogLocked(chatId);
			if (log.PendingType != null && log.PendingType != type)
			{
				ev = FlushDeltaLocked(log);
			}
			if (log.PendingType == null)
			{
				log.PendingType = type;
				log.PendingSince = NowMs();
			}
			log.PendingDelta.Append(text);
			if (log.PendingDelta.Length >= DeltaFlushChars || NowMs() - log.PendingSince >= DeltaFlushMs)
			{
				PyDict? flushed = FlushDeltaLocked(log);
				ev = flushed ?? ev;
			}
		}
		Publish(chatId, ev);
	}

	private void FlushDelta(string chatId)
	{
		PyDict? ev = null;
		lock (_eventLock)
		{
			if (_logs.TryGetValue(chatId, out ChatLog? log))
			{
				ev = FlushDeltaLocked(log);
			}
		}
		Publish(chatId, ev);
	}

	private ChatLog GetLogLocked(string chatId)
	{
		if (!_logs.TryGetValue(chatId, out ChatLog? log))
		{
			_logs[chatId] = log = new ChatLog();
		}
		return log;
	}

	private static double NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

	private static PyDict AddLocked(ChatLog log, string type, PyDict data)
	{
		log.Seq++;
		PyDict ev = PyDict.Of("seq", log.Seq, "type", type, "data", data ?? new PyDict(), "at", (long)NowMs());
		log.Events.AddLast(ev);
		while (log.Events.Count > EventCapacity)
		{
			log.Events.RemoveFirst();
		}
		return ev;
	}

	private static PyDict? FlushDeltaLocked(ChatLog log)
	{
		if (log.PendingType == null)
		{
			return null;
		}
		string type = log.PendingType;
		string text = log.PendingDelta.ToString();
		log.PendingType = null;
		log.PendingDelta.Clear();
		return text.Length > 0 ? AddLocked(log, type, PyDict.Of("text", text)) : null;
	}

	private void PublishOne(string chatId, PyDict ev)
	{
		_host.PublishEvent("ai.event", PyDict.Of("chatId", chatId, "event", ev.Copy()));
	}

	private void Publish(string chatId, PyDict? ev)
	{
		if (ev != null)
		{
			PublishOne(chatId, ev);
		}
	}

	/// <summary>纯文本的空工具后端：任何内置工具调用都回「插件会话未接工具后端」，不会静默成功。</summary>
	private sealed class UnavailableBackend : ToolRunner.IBackend
	{
		public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
		{
			throw new NotSupportedException("插件 AI 会话没有接入启动器工具后端（" + method + "）");
		}
	}

	/// <summary>把 &lt;think&gt;…&lt;/think&gt; 拆成 reasoning / 正文（照 Windows ChatEventLog.ThinkSplitter）。</summary>
	private sealed class ThinkSplitter
	{
		private bool _inThink;

		public void Reset()
		{
			_inThink = false;
		}

		public void Feed(string piece, Action<string, string> emit)
		{
			string s = piece ?? "";
			while (s.Length > 0)
			{
				if (_inThink)
				{
					int end = s.IndexOf("</think>", StringComparison.Ordinal);
					if (end < 0)
					{
						emit("assistant/reasoning", s);
						return;
					}
					if (end > 0)
					{
						emit("assistant/reasoning", s.Substring(0, end));
					}
					_inThink = false;
					s = s.Substring(end + 8);
				}
				else
				{
					int start = s.IndexOf("<think>", StringComparison.Ordinal);
					if (start < 0)
					{
						emit("assistant/delta", s);
						return;
					}
					if (start > 0)
					{
						emit("assistant/delta", s.Substring(0, start));
					}
					_inThink = true;
					s = s.Substring(start + 7);
				}
			}
		}
	}
}
