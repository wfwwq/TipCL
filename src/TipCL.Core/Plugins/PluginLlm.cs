// i18n:ignore-file（宿主↔扩展的协议错误文案；界面文案一律走 Tr）
// 扩展 LLM 服务（Linux）：DESIGN §6 llm.providers / llm.models / llm.stream / llm.abort。
//
// 供应商只有一个 tipcl = 用户当前的 AI 设置（Config.CONFIG 的 ai_mode / ai_base_url / ai_api_key /
// ai_model），与启动器自己的 AI 回合共用同一份配置和同一个 Client.ChatStream 实现；不另造一套 HTTP。
// 密钥永远不出现在返回值里：providers 只给 hasKey，错误消息统一过 Redact。
//
// 并发：每个 requestId 一个 HttpCancel，可以并发；abort 只影响自己的 requestId。Windows 版同样的结构。
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;

namespace TipCL.Core.Plugins;

/// <summary>一个扩展的 LLM 调用服务。宿主 API 持有一个（全局共享，按 requestId 隔离）。</summary>
public sealed class PluginLlm
{
	private readonly ConcurrentDictionary<string, HttpCancel> _active = new ConcurrentDictionary<string, HttpCancel>(StringComparer.Ordinal);

	/// <summary>正在跑的请求数（诊断/测试用）。</summary>
	public int ActiveCount => _active.Count;

    internal bool Busy(string id) => _active.Keys.Any(k => k.StartsWith(id + "\n", StringComparison.Ordinal));

	public static string DefaultProviderId => "tipcl";

	/// <summary>providers 列表：只有 tipcl（Linux 侧没有额外供应商注册表）。不含任何密钥字段。</summary>
	public List<object> Providers()
	{
		PyDict cfg = Config.CONFIG.data;
		string mode = Client.Mode(cfg);
		string model = Client.EffectiveModel(cfg);
		string baseUrl = "";
		if (mode == "custom")
		{
			try
			{
				baseUrl = Redact(Client.NormalizeBase(Py.S(cfg.Get("ai_base_url"))), cfg);
			}
			catch (Exception)
			{
				baseUrl = "";
			}
		}
		bool hasKey = mode == "custom"
			? Py.Strip(Py.S(cfg.Get("ai_api_key"))).Length > 0
			: Defaults.DEFAULT_API_KEY.Length > 0;
		return new List<object>
		{
			PyDict.Of(
				"id", DefaultProviderId,
				"name", I18nCore.Tr("TipCL（当前 AI 设置）"),
				"mode", mode,
				"baseUrl", baseUrl,
				"model", model,
				"hasKey", hasKey,
				"models", ConfiguredModels())
		};
	}

	/// <summary>配置里能直接拿到的模型（主模型 + 备用模型），给 models 打底、给 providers 预览。</summary>
	public static List<object> ConfiguredModels()
	{
		PyDict cfg = Config.CONFIG.data;
		List<object> rows = new List<object>();
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (string key in new[] { "ai_model", "ai_fallback_model" })
		{
			string id = Py.Strip(Py.S(cfg.Get(key)));
			if (id.Length > 0 && seen.Add(id))
			{
				rows.Add(PyDict.Of("id", id, "name", id));
			}
		}
		return rows;
	}

	/// <summary>给某个供应商拼出 Client 能用的设置。provider 只认 tipcl / 空。</summary>
	public PyDict SettingsFor(string provider, string model)
	{
		string id = Py.Strip(provider ?? "");
		if (id.Length > 0 && !string.Equals(id, DefaultProviderId, StringComparison.Ordinal))
		{
			throw new PluginRpcException("llm_error", "Linux 版只有 " + DefaultProviderId + " 这一个模型供应商（当前 AI 设置），没有：" + id);
		}
		PyDict settings = Config.CONFIG.data.Copy();
		if (!string.IsNullOrEmpty(model))
		{
			settings["ai_model"] = model;
		}
		return settings;
	}

	/// <summary>模型列表：配置里的主/备用模型在前，再合并端点 /models 的结果（失败时有配置就回配置）。</summary>
	public List<object> Models(string provider)
	{
		PyDict settings = SettingsFor(provider, null);
		List<object> rows = new List<object>();
		HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (object row in ConfiguredModels())
		{
			if (row is PyDict d && seen.Add(Py.S(d.Get("id"))))
			{
				rows.Add(d);
			}
		}
		try
		{
			foreach (object raw in Client.ListModels(settings))
			{
				string id = Py.S(raw);
				if (id.Length > 0 && seen.Add(id))
				{
					rows.Add(PyDict.Of("id", id, "name", id));
				}
			}
		}
		catch (Exception ex)
		{
			if (rows.Count == 0)
			{
				throw LlmError("拉取模型列表失败", ex, settings);
			}
		}
		return rows;
	}

	/// <summary>停掉某个扩展所有在跑的请求（扩展卸载 / 宿主退出时用）。</summary>
	public void AbortAll(string plugin)
	{
		string prefix = (plugin ?? "") + "\n";
		foreach (KeyValuePair<string, HttpCancel> kv in _active)
		{
			if (kv.Key.StartsWith(prefix, StringComparison.Ordinal))
			{
				kv.Value.Abort();
			}
		}
	}

	public void Abort(string plugin, string requestId)
	{
		if (string.IsNullOrEmpty(requestId))
		{
			return;
		}
		if (_active.TryGetValue(Key(plugin, requestId), out HttpCancel? hc))
		{
			hc.Abort();
		}
	}

	/// <summary>
	/// 流式调用。onChunk 收到 DESIGN §4 llm.chunk 的 chunk：text-delta / reasoning-delta / tool-call / finish。
	/// 返回 {text, reasoning, finish:{kind}, usage?, toolCalls?}。中途失败时 finish.kind = error（载荷带 error），
	/// abort 时 finish.kind = aborted（不抛错）。设置/端点/模型这类「还没开始流」的错误抛 llm_error。
	/// </summary>
	public PyDict Stream(string plugin, PyDict req, Action<PyDict>? onChunk, Func<string, string?>? resolveAttachment = null)
	{
		string requestId = Py.S(req.Get("requestId"));
		if (requestId.Length == 0)
		{
			requestId = Guid.NewGuid().ToString("N");
		}
		if (requestId.Length > 200)
		{
			throw new PluginRpcException("invalid_args", "requestId 太长（最多 200 个字符）");
		}
		string key = Key(plugin, requestId);
		HttpCancel hc = new HttpCancel();
		if (!_active.TryAdd(key, hc))
		{
			throw new PluginRpcException("invalid_args", "requestId 重复：" + requestId);
		}
		PyDict settings = new PyDict();
		try
		{
			settings = SettingsFor(Py.S(req.Get("provider")), Py.S(req.Get("model")));
			if (req.Get("maxTokens") != null)
			{
				long maxTokens;
				try
				{
					maxTokens = Math.Max(1L, Py.IntOr(req.Get("maxTokens"), 8192L));
				}
				catch (Exception)
				{
					throw new PluginRpcException("invalid_args", "maxTokens 必须是整数");
				}
				settings["ai_max_tokens"] = maxTokens;
			}
			double temperature = 0.7;
			if (req.Get("temperature") != null)
			{
				try
				{
					temperature = Py.Float(req.Get("temperature"));
				}
				catch (Exception)
				{
					throw new PluginRpcException("invalid_args", "temperature 必须是数字");
				}
				if (temperature < 0 || temperature > 2)
				{
					throw new PluginRpcException("invalid_args", "temperature 必须在 0~2 之间");
				}
			}
			List<object> messages;
			List<object>? tools;
			try
			{
				messages = ToOpenAiMessages(Py.S(req.Get("system")), Py.ListOr(req.Get("messages")), resolveAttachment);
				tools = ToOpenAiTools(req.Get("tools"));
			}
			catch (PluginRpcException)
			{
				throw;
			}
			catch (Exception ex)
			{
				throw new PluginRpcException("invalid_args", "messages 形状不对：" + Py.ExcStr(ex));
			}
			if (messages.Count == 0)
			{
				throw new PluginRpcException("invalid_args", "messages 不能为空");
			}
			// 开流之前把端点/模型解析掉：这类错误不该伪装成「流到一半失败」
			PyDict ep;
			try
			{
				ep = Client.ResolveEndpoint(settings);
			}
			catch (Exception ex)
			{
				throw LlmError("模型端点还没有配置好", ex, settings);
			}
			if (Py.S(ep.Get("model")).Length == 0)
			{
				throw new PluginRpcException("llm_error", "还没选模型：到「设置 → AI 助手」刷新模型列表后选一个");
			}
			PyDict extra = ReasoningExtra(Py.S(req.Get("reasoningEffort")));
			if (extra != null)
			{
				settings["ai_extra_body"] = extra;
			}
			try
			{
				return RunOnce(settings, messages, tools, temperature, hc, onChunk);
			}
			catch (AIClientError ex) when (extra != null && ex.Status == 400 && !hc.Cancelled())
			{
				// 端点不认识思考开关参数：去掉再试一次（与 Windows 版同一口径）
				settings.Remove("ai_extra_body");
				return RunOnce(settings, messages, tools, temperature, hc, onChunk);
			}
		}
		catch (PluginRpcException)
		{
			throw;
		}
		catch (AIClientError ex)
		{
			if (hc.Cancelled())
			{
				return Finish(onChunk, "", "", "aborted", null, null);
			}
			PyDict fin = Finish(onChunk, "", "", "error", null, null);
			string message = Redact(ex.Message, settings);
			fin["error"] = message;
			((PyDict)fin["finish"])["error"] = message;
			return fin;
		}
		catch (Exception ex)
		{
			if (hc.Cancelled())
			{
				return Finish(onChunk, "", "", "aborted", null, null);
			}
			PyDict fin = Finish(onChunk, "", "", "error", null, null);
			string message = Redact(Py.ExcStr(ex), settings);
			fin["error"] = message;
			((PyDict)fin["finish"])["error"] = message;
			return fin;
		}
		finally
		{
			_active.TryRemove(key, out _);
		}
	}

	private static string Key(string plugin, string requestId) => (plugin ?? "") + "\n" + requestId;

	private static PluginRpcException LlmError(string prefix, Exception ex, PyDict settings)
	{
		string message = ex is PyException && !string.IsNullOrEmpty(ex.Message) ? ex.Message : Py.ExcStr(ex);
		return new PluginRpcException("llm_error", prefix + "：" + Redact(message, settings));
	}

	/// <summary>把错误消息里可能回显的密钥换成 ***；空密钥时原样返回。</summary>
	public static string Redact(string text, PyDict settings)
	{
		string s = text ?? "";
		foreach (string secret in new[] { Py.S(settings?.Get("ai_api_key")), Defaults.DEFAULT_API_KEY })
		{
			if (!string.IsNullOrEmpty(secret) && secret.Length >= 6)
			{
				s = s.Replace(secret, "***", StringComparison.Ordinal);
			}
		}
		return s;
	}

	private static PyDict Finish(Action<PyDict>? onChunk, string text, string reasoning, string kind, PyDict? usage, List<object>? toolCalls)
	{
		PyDict reason = PyDict.Of("kind", kind);
		PyDict chunk = PyDict.Of("type", "finish", "reason", reason);
		if (usage != null)
		{
			chunk["usage"] = usage;
		}
		try
		{
			onChunk?.Invoke(chunk);
		}
		catch (Exception)
		{
		}
		PyDict r = PyDict.Of("text", text, "reasoning", reasoning, "finish", reason);
		if (usage != null)
		{
			r["usage"] = usage;
		}
		if (toolCalls != null && toolCalls.Count > 0)
		{
			r["toolCalls"] = toolCalls;
		}
		return r;
	}

	private static PyDict RunOnce(PyDict settings, List<object> messages, List<object>? tools, double temperature, HttpCancel hc, Action<PyDict>? onChunk)
	{
		StringBuilder text = new StringBuilder();
		StringBuilder reasoning = new StringBuilder();
		PyDict? usage = null;
		List<object> calls = new List<object>();
		string kind = "stop";
		ThinkSplitter splitter = new ThinkSplitter();
		try
		{
			foreach (PyDict ev in Client.ChatStream(settings, messages, tools, temperature, hc))
			{
				if (hc.Cancelled())
				{
					kind = "aborted";
					break;
				}
				string type = Py.S(ev.Get("type"));
				if (type == "delta")
				{
					splitter.Feed(Py.S(ev.Get("text")), delegate(string t, string s)
					{
						if (t == "assistant/reasoning")
						{
							reasoning.Append(s);
							Emit(PyDict.Of("type", "reasoning-delta", "text", s));
						}
						else
						{
							text.Append(s);
							Emit(PyDict.Of("type", "text-delta", "text", s));
						}
					});
				}
				else if (type == "tool_calls")
				{
					foreach (PyDict tc in Py.ListOr(ev.Get("tool_calls")).OfType<PyDict>())
					{
						PyDict fn = (tc.Get("function") as PyDict) ?? new PyDict();
						object args = PyJson.LoadsOr(Py.S(fn.Get("arguments")), Py.S(fn.Get("arguments")));
						PyDict call = PyDict.Of("type", "tool-call", "id", Py.S(tc.Get("id")), "name", Py.S(fn.Get("name")), "args", args);
						calls.Add(call);
						Emit(call);
					}
					kind = "tool-calls";
					break;
				}
				else if (type == "usage")
				{
					usage = ev.Get("usage") as PyDict;
				}
				else if (type == "done")
				{
					kind = Py.Eq(ev.Get("finish_reason"), "length") ? "length" : "stop";
					break;
				}
				else if (type == "error")
				{
					if (hc.Cancelled())
					{
						kind = "aborted";
						break;
					}
					throw new AIClientError(Py.S(ev.Get("message")));
				}
			}
		}
		catch (AIClientError)
		{
			throw;
		}
		if (hc.Cancelled())
		{
			kind = "aborted";
		}
		return Finish(onChunk, text.ToString(), reasoning.ToString(), kind, usage, calls);

		void Emit(PyDict c)
		{
			try
			{
				onChunk?.Invoke(c);
			}
			catch (Exception)
			{
			}
		}
	}

	/// <summary>reasoningEffort → 额外请求字段（照 Windows 版 PluginLlm.ReasoningExtra）。</summary>
	public static PyDict ReasoningExtra(string effort)
	{
		switch ((effort ?? "").Trim().ToLowerInvariant())
		{
		case "":
		case "default":
		case "auto":
			return null;
		case "off":
		case "none":
		case "disabled":
			return PyDict.Of("thinking", PyDict.Of("type", "disabled"));
		case "minimal":
		case "low":
		case "medium":
		case "high":
			return PyDict.Of("reasoning_effort", effort.Trim().ToLowerInvariant());
		default:
			return null;
		}
	}

	/// <summary>
	/// DSH / AI SDK 风格消息 → OpenAI chat 消息（照 Windows 版 PluginLlm.ToOpenAiMessages）。
	/// content 可以是字符串或片段数组：text、image（data base64 + mediaType，或 url，或附件 id）、
	/// tool-call（assistant）、tool-result（role:tool）。
	/// </summary>
	public static List<object> ToOpenAiMessages(string system, List<object> msgs, Func<string, string?> resolveAttachment = null)
	{
		List<object> r = new List<object>();
		if (!string.IsNullOrEmpty(system))
		{
			r.Add(PyDict.Of("role", "system", "content", system));
		}
		foreach (PyDict m in msgs.OfType<PyDict>())
		{
			string role = Py.S(m.Get("role"));
			if (role.Length == 0)
			{
				role = "user";
			}
			if (role != "system" && role != "user" && role != "assistant" && role != "tool")
			{
				throw new PluginRpcException("invalid_args", "不认识的 role：" + role);
			}
			object content = m.Get("content");
			if (content is not List<object> parts)
			{
				PyDict simple = PyDict.Of("role", role, "content", (content is string cs) ? cs : ((content == null) ? "" : PyJson.Dumps(content, null, ensureAscii: false)));
				if (role == "tool")
				{
					simple["tool_call_id"] = Py.S(Py.Or(m.Get("toolCallId"), m.Get("tool_call_id")));
				}
				if (m.Get("tool_calls") is List<object> rawCalls)
				{
					simple["tool_calls"] = rawCalls;
				}
				r.Add(simple);
				continue;
			}
			List<object> oaParts = new List<object>();
			List<object> toolCalls = new List<object>();
			StringBuilder plain = new StringBuilder();
			bool hasImage = false;
			foreach (object p0 in parts)
			{
				if (p0 is string ps)
				{
					oaParts.Add(PyDict.Of("type", "text", "text", ps));
					plain.Append(ps);
					continue;
				}
				if (p0 is not PyDict p)
				{
					continue;
				}
				string t = Py.S(p.Get("type"));
				if (t == "text")
				{
					oaParts.Add(PyDict.Of("type", "text", "text", Py.S(p.Get("text"))));
					plain.Append(Py.S(p.Get("text")));
				}
				else if (t == "image" || t == "image_url")
				{
					string url = Py.S(p.Get("url"));
					if (p.Get("image_url") is PyDict iu)
					{
						url = Py.S(iu.Get("url"));
					}
					if (url.Length == 0 && p.Get("data") is string b64)
					{
						url = b64.StartsWith("data:", StringComparison.Ordinal) ? b64 : ("data:" + Py.S(Py.Or(p.Get("mediaType"), "image/png")) + ";base64," + b64);
					}
					if (url.Length == 0 && p.Get("attachment") is PyDict att)
					{
						string? path = resolveAttachment?.Invoke(Py.S(att.Get("id")));
						if (!string.IsNullOrEmpty(path))
						{
							url = Images.EncodeFile(path!);
						}
					}
					if (url.Length > 0)
					{
						oaParts.Add(Images.MakeBlock(url));
						hasImage = true;
					}
				}
				else if (t == "tool-call")
				{
					object args = p.Get("args") ?? p.Get("input") ?? new PyDict();
					toolCalls.Add(PyDict.Of("id", Py.S(Py.Or(p.Get("id"), p.Get("toolCallId"))), "type", "function", "function", PyDict.Of("name", Py.S(Py.Or(p.Get("name"), p.Get("toolName"))), "arguments", (args is string a) ? a : PyJson.Dumps(args, null, ensureAscii: false))));
				}
				else if (t == "tool-result")
				{
					object output = p.Get("output") ?? p.Get("result") ?? p.Get("content");
					r.Add(PyDict.Of("role", "tool", "tool_call_id", Py.S(Py.Or(p.Get("toolCallId"), p.Get("id"))), "content", (output is string os) ? os : PyJson.Dumps(output, null, ensureAscii: false)));
				}
			}
			if (oaParts.Count == 0 && toolCalls.Count == 0)
			{
				continue;
			}
			PyDict om = PyDict.Of("role", role, "content", hasImage ? ((object)oaParts) : plain.ToString());
			if (toolCalls.Count > 0)
			{
				om["tool_calls"] = toolCalls;
				if (plain.Length == 0)
				{
					om["content"] = null;
				}
			}
			r.Add(om);
		}
		return r;
	}

	/// <summary>tools：OpenAI 格式数组原样；DSH 风格 {name, description, parameters} 数组或 {name: {...}} 对象转 OpenAI 格式。</summary>
	public static List<object>? ToOpenAiTools(object tools)
	{
		if (tools == null)
		{
			return null;
		}
		List<object> r = new List<object>();
		IEnumerable<PyDict> items;
		if (tools is PyDict map)
		{
			items = map.Select(delegate(KeyValuePair<string, object> kv)
			{
				PyDict d = (kv.Value as PyDict)?.Copy() ?? new PyDict();
				d.SetDefault("name", kv.Key);
				return d;
			});
		}
		else
		{
			items = Py.ListOr(tools).OfType<PyDict>();
		}
		foreach (PyDict t in items)
		{
			if (Py.Eq(t.Get("type"), "function") && t.Get("function") is PyDict)
			{
				r.Add(t);
				continue;
			}
			r.Add(PyDict.Of("type", "function", "function", PyDict.Of("name", Py.S(t.Get("name")), "description", Py.S(t.Get("description")), "parameters", PluginTools.NormalizeParameters(t.Get("parameters") ?? t.Get("inputSchema")))));
		}
		return (r.Count > 0) ? r : null;
	}

	/// <summary>把 &lt;think&gt;…&lt;/think&gt; 拆成 reasoning-delta / text-delta（照 Windows ChatEventLog.ThinkSplitter）。</summary>
	private sealed class ThinkSplitter
	{
		private bool _inThink;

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
