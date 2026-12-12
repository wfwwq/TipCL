using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher.Ai;

public static class Client
{
	private sealed class ToolSlot
	{
		public string id = "";

		public string name = "";

		public string arguments = "";
	}

	private static readonly string[] _OVERFLOW_KEYS = new string[11]
	{
		"maximum context length", "context length exceeded", "context_length_exceeded", "prompt too long", "too many input tokens", "input length exceeds", "上下文长度", "上下文过长", "输入过长", "请求过长",
		"超出长度"
	};

	internal static string Categorize(string message, int status)
	{
		string text = Py.Lower(message ?? "");
		if (status == 401 || status == 403 || text.Contains("令牌无效") || text.Contains("unauthorized"))
		{
			return "auth";
		}
		// 上下文溢出单列一类(反应式压缩按它判定)。必须排在 rate_limited 之前:
		// 中文溢出文案常常同时带「限制」二字,先判限流会把它误分类,反应式压缩永远触发不了。
		if (status == 413 || IsContextOverflow(message))
		{
			return "context_overflow";
		}
		if (status == 429 || text.Contains("rate limit") || text.Contains("限制") || text.Contains("额度"))
		{
			return "rate_limited";
		}
		if (text.Contains("timed out") || text.Contains("timeout") || text.Contains("超时"))
		{
			return "provider_timeout";
		}
		string[] array = new string[8] { "econnreset", "epipe", "etimedout", "connection", "连不上", "network", "getaddrinfo", "网络" };
		foreach (string value in array)
		{
			if (text.Contains(value))
			{
				return "provider_network_error";
			}
		}
		if (text.Contains("stream") || text.Contains("stalled") || text.Contains("sse"))
		{
			return "provider_stream_error";
		}
		return "unknown";
	}

	public static bool IsContextOverflow(string message)
	{
		string msg = Py.Lower(message ?? "");
		return _OVERFLOW_KEYS.Any((string k) => msg.Contains(Py.Lower(k)));
	}

	/// <summary>输出上限默认值:大部分 OpenAI 兼容模型都吃 8192。</summary>
	public const long DefaultMaxOutputTokens = 8192L;

	public const long MinMaxOutputTokens = 512L;

	public const long MaxMaxOutputTokens = 32768L;

	/// <summary>降级阶梯:8192 → 4096 → 2048。接口拒绝当前档位时往下走一格。</summary>
	private static readonly long[] _OUTPUT_LADDER = new long[3] { 8192L, 4096L, 2048L };

	/// <summary>(baseUrl, model) → 已经降到的档位。进程内记住:降级之后流式与非流式都用它。</summary>
	private static readonly Dictionary<string, long> _OUTPUT_CAPS = new Dictionary<string, long>();

	private static readonly object _OUTPUT_CAP_LOCK = new object();

	private static readonly string[] _MAX_TOKEN_KEYS = new string[6] { "max_tokens", "max_output_tokens", "too large", "must be less than", "exceeds", "最大" };

	/// <summary>用户要的输出上限:默认 8192,夹在 512–32768,再叠上「已经降级到的档位」。</summary>
	public static long MaxOutputTokens(PyDict settings)
	{
		long want = RequestedMaxTokens(settings);
		long cap = _output_cap(settings);
		if (cap > 0L && cap < want)
		{
			return cap;
		}
		return want;
	}

	/// <summary>设置里写的输出上限(不含降级记忆)。</summary>
	public static long RequestedMaxTokens(PyDict settings)
	{
		object a = (settings ?? new PyDict()).Get("ai_max_tokens");
		long v;
		try
		{
			v = Py.Int(Py.Or(a, DefaultMaxOutputTokens));
		}
		catch (TypeError)
		{
			return DefaultMaxOutputTokens;
		}
		catch (ValueError)
		{
			return DefaultMaxOutputTokens;
		}
		if (v < MinMaxOutputTokens)
		{
			return MinMaxOutputTokens;
		}
		if (v > MaxMaxOutputTokens)
		{
			return MaxMaxOutputTokens;
		}
		return v;
	}

	/// <summary>降级记忆的键:按 (baseUrl, model) 记,换端点或换模型就重新从设置值开始。</summary>
	public static string OutputCapKey(PyDict settings)
	{
		settings = settings ?? new PyDict();
		if (IsCustom(Mode(settings)))
		{
			return NormalizeBase(Py.S(settings.Get("ai_base_url"))) + "|" + CustomModel(settings);
		}
		return "builtin|" + Defaults.DEFAULT_MODEL;
	}

	private static long _output_cap(PyDict settings)
	{
		lock (_OUTPUT_CAP_LOCK)
		{
			return _OUTPUT_CAPS.TryGetValue(OutputCapKey(settings), out long cap) ? cap : 0L;
		}
	}

	/// <summary>
	/// 这个错误是不是「接口不接受这个 max_tokens」(HTTP 400/422 + 文案匹配)且**不是**上下文溢出。
	/// 溢出要压上下文,降输出上限没用,所以显式排除。
	/// </summary>
	public static bool IsMaxTokensRejected(int status, string message)
	{
		if (status != 400 && status != 422)
		{
			return false;
		}
		string msg = Py.Lower(message ?? "");
		if (msg.Length == 0 || IsContextOverflow(msg))
		{
			return false;
		}
		string[] keys = _MAX_TOKEN_KEYS;
		foreach (string k in keys)
		{
			if (msg.Contains(Py.Lower(k)))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>
	/// 降到阶梯的下一档并在进程内记住。返回新档位;返回 0 = 这次不降(不是这个原因,或者已经到底了)。
	/// </summary>
	public static long DowngradeMaxTokens(PyDict settings, int status, string message)
	{
		if (!IsMaxTokensRejected(status, message))
		{
			return 0L;
		}
		long current = MaxOutputTokens(settings);
		long next = 0L;
		for (int i = 0; i < _OUTPUT_LADDER.Length; i++)
		{
			if (_OUTPUT_LADDER[i] < current)
			{
				next = _OUTPUT_LADDER[i];
				break;
			}
		}
		if (next <= 0L)
		{
			return 0L;
		}
		lock (_OUTPUT_CAP_LOCK)
		{
			_OUTPUT_CAPS[OutputCapKey(settings)] = next;
		}
		return next;
	}

	/// <summary>清掉降级记忆(测试隔离用)。</summary>
	public static void ResetOutputCaps()
	{
		lock (_OUTPUT_CAP_LOCK)
		{
			_OUTPUT_CAPS.Clear();
		}
	}

	public static string NormalizeBase(string url)
	{
		string text = Py.RStrip(Py.Strip(url ?? ""), "/");
		if (text.Length == 0)
		{
			return "";
		}
		if (text.EndsWith("/v1", StringComparison.Ordinal))
		{
			return text;
		}
		return text + "/v1";
	}

	/// <summary>AI 接入只有两种模式：builtin（内置网关，什么都不让用户改）和 custom（自定义 OpenAI 兼容端点）。
	/// 旧值 public（自建网关）并入 builtin；newapi / 自定义 并入 custom；custom 但没填地址也按 builtin 走。</summary>
	public static string Mode(PyDict s)
	{
		string text = Py.Lower(Py.Strip(Py.S(s?.Get("ai_mode"))));
		if (text == "custom" || text == "newapi" || text == "自定义")
		{
			return (Py.Strip(Py.S(s.Get("ai_base_url"))).Length > 0) ? "custom" : "builtin";
		}
		return "builtin";
	}

	private static bool IsCustom(string mode)
	{
		return mode == "custom";
	}

	private static string CustomModel(PyDict settings)
	{
		return Py.Strip(Py.S(settings.Get("ai_model")));
	}

	public static PyDict ModelCaps(PyDict settings)
	{
		string mode = Mode(settings);
		string text;
		string baseUrl;
		if (IsCustom(mode))
		{
			text = CustomModel(settings);
			baseUrl = NormalizeBase(Py.S(settings.Get("ai_base_url")));
		}
		else
		{
			text = Defaults.DEFAULT_MODEL;
			baseUrl = Route.Base(settings);
		}
		return TipCL.Core.Launcher.Ai.ModelCaps.Resolve(text, TipCL.Core.Launcher.Ai.ModelCaps.ApiTypeForMode(mode), baseUrl, settings);
	}

	public static string CurrentModel(PyDict settings)
	{
		bool custom = IsCustom(Mode(settings));
		return Modules.Models.Model(custom, custom ? CustomModel(settings) : "", Defaults.DEFAULT_MODEL);
	}

	public static bool SupportsImage(PyDict settings)
	{
		try
		{
			return VisionCaps.Supports(settings);
		}
		catch (Exception)
		{
			return false;
		}
	}

	public static PyDict ResolveEndpoint(PyDict settings)
	{
		if (IsCustom(Mode(settings)))
		{
			string text = NormalizeBase(Py.S(settings.Get("ai_base_url")));
			string text2 = Py.Strip(Py.S(settings.Get("ai_api_key")));
			if (string.IsNullOrEmpty(text))
			{
				throw new AIClientError("请在设置里填写「自定义 OpenAI 兼容端点」的地址（到 /v1 为止）");
			}
			// 不再拿内置令牌兜底：用户填的是别人的地址，令牌不能发过去。本地端点（如 Ollama）不需要令牌时可以留空。
			PyDict headers = PyDict.Of("Content-Type", "application/json");
			if (text2.Length > 0)
			{
				headers["Authorization"] = "Bearer " + text2;
			}
			return PyDict.Of("mode", "custom", "url", text + "/chat/completions", "models_url", text + "/models", "headers", headers, "model", CustomModel(settings), "public", false, "builtin", false);
		}
		// 内置网关有两条线(国内直连 / Cloudflare),同一套令牌、同一批模型,只是入口不同:
		// 该走哪条由 Route 按**出口 IP 归属**择优(国际出口走 CF 线,大陆出口走直连线)。
		string lineId = Route.LineId(settings);
		string text3 = Route.Base(settings);
		if (string.IsNullOrEmpty(text3))
		{
			throw new AIClientError("这个版本没有内置 AI 网关，请到「设置 → AI 助手」切到「自定义 OpenAI 兼容端点」");
		}
		PyDict headers2 = PyDict.Of("Content-Type", "application/json", "X-TipCL-Client", Defaults.CLIENT_HEADER);
		if (!string.IsNullOrEmpty(Defaults.DEFAULT_API_KEY))
		{
			headers2["Authorization"] = "Bearer " + Defaults.DEFAULT_API_KEY;
		}
		return PyDict.Of("mode", "builtin", "url", text3 + "/chat/completions", "models_url", text3 + "/models", "headers", headers2, "model", Defaults.DEFAULT_MODEL, "public", false, "builtin", true, "route", lineId);
	}

	public static AiSession _Session()
	{
		return new AiSession();
	}

	private static object JsonOf(AiResponse r)
	{
		return PyJson.Loads(r.Text);
	}

	private static object DGet(object d, string k)
	{
		if (d is PyDict pyDict)
		{
			return pyDict.Get(k);
		}
		throw new AttributeError("'" + Py.TypeName(d) + "' object has no attribute 'get'");
	}

	public static string TestConnection(PyDict settings)
	{
		PyDict pyDict = ResolveEndpoint(settings);
		using AiSession aiSession = _Session();
		AiResponse aiResponse;
		try
		{
			aiResponse = aiSession.Get((string)pyDict["models_url"], (PyDict)pyDict["headers"], 15);
		}
		catch (AiRequestException ex)
		{
			throw new PyException("ConnectionError", ex.Message, ex);
		}
		if (aiResponse.StatusCode >= 400)
		{
			throw new AIClientError(_ErrText(aiResponse), aiResponse.StatusCode);
		}
		object d;
		try
		{
			d = JsonOf(aiResponse);
		}
		catch (Exception)
		{
			return "已连通";
		}
		if ((bool)pyDict["builtin"])
		{
			return "内置网关正常，模型 " + Py.Str(pyDict["model"]);
		}
		List<string> list2 = ModelNames(Py.Or(DGet(d, "data"), new List<object>()));
		if (list2.Count > 0)
		{
			return "自定义端点正常，可用模型 " + list2.Count + " 个，例如 " + list2[0];
		}
		return "自定义端点已连通";
	}

	private static List<string> ModelNames(object models)
	{
		List<string> list = new List<string>();
		if (models is List<object> list2)
		{
			foreach (object item in list2)
			{
				if (item is PyDict pyDict && Py.Truthy(pyDict.Get("id")))
				{
					list.Add(Py.Str(pyDict.Get("id")));
				}
			}
		}
		return list;
	}

	public static List<object> ListModels(PyDict settings)
	{
		PyDict pyDict = ResolveEndpoint(settings);
		using AiSession aiSession = _Session();
		AiResponse aiResponse;
		try
		{
			aiResponse = aiSession.Get((string)pyDict["models_url"], (PyDict)pyDict["headers"], 15);
		}
		catch (AiRequestException ex)
		{
			throw new PyException("ConnectionError", ex.Message, ex);
		}
		if (aiResponse.StatusCode >= 400)
		{
			throw new AIClientError(_ErrText(aiResponse), aiResponse.StatusCode);
		}
		object obj;
		try
		{
			obj = JsonOf(aiResponse);
		}
		catch (Exception inner)
		{
			throw new AIClientError("模型列表接口返回的不是 JSON（可能网关未启用该接口）", 0, inner);
		}
		if (!(obj is PyDict pyDict2))
		{
			throw new AIClientError("模型列表接口返回格式不对");
		}
		object obj2 = pyDict2.Get("data");
		if (obj2 == null)
		{
			obj2 = pyDict2.Get("models");
		}
		List<string> list = new List<string>();
		HashSet<string> hashSet = new HashSet<string>();
		if (obj2 is List<object> list2)
		{
			foreach (object item in list2)
			{
				if (((item is PyDict pyDict3) ? pyDict3.Get("id") : ((item is string) ? item : null)) is string text && Py.Strip(text).Length > 0 && hashSet.Add(text))
				{
					list.Add(text);
				}
			}
		}
		else if (obj2 is PyDict pyDict4)
		{
			foreach (string key in pyDict4.Keys)
			{
				if (Py.Strip(key).Length > 0 && hashSet.Add(key))
				{
					list.Add(key);
				}
			}
		}
		list.Sort(string.CompareOrdinal);
		return list.Cast<object>().ToList();
	}

	public static string _ErrText(AiResponse resp)
	{
		int num = resp?.StatusCode ?? 0;
		string prefix = ((num != 0) ? ("HTTP " + num + " ") : "");
		string text = resp.Text;
		object obj;
		try
		{
			obj = PyJson.Loads(text);
		}
		catch (Exception)
		{
			return Out(Py.Truthy(text) ? text : "接口错误");
		}
		object obj2 = ((obj is PyDict pyDict) ? pyDict.Get("error") : null);
		if (obj2 is PyDict pyDict2)
		{
			object o = Py.Or(pyDict2.Get("message"), pyDict2.Get("msg"), Py.Or(pyDict2.Get("code"), ""));
			object o2 = Py.Or(pyDict2.Get("type"), pyDict2.Get("code"), "");
			string text2 = "";
			string[] array = new string[3] { "request_id", "requestId", "id" };
			foreach (string key in array)
			{
				PyDict pyDict3 = (PyDict)obj;
				if (Py.Truthy(pyDict3.Get(key)) || Py.Truthy(pyDict2.Get(key)))
				{
					text2 = Py.Str(Py.Or(pyDict3.Get(key), pyDict2.Get(key)));
					break;
				}
			}
			List<string> list = new List<string> { Py.Strip(Py.Str(o)) };
			if (Py.Truthy(o2) && !list[0].Contains(Py.Str(o2)))
			{
				list.Add(Py.Str(o2));
			}
			if (text2.Length > 0 && !list[0].Contains(text2))
			{
				list.Add("request id: " + text2);
			}
			string text3 = string.Join(" ", list.Where((string p) => p.Length > 0));
			return Out((text3.Length > 0) ? text3 : PyJson.Dumps(obj2, null, ensureAscii: false));
		}
		if (obj2 is string text4 && Py.Strip(text4).Length > 0)
		{
			return Out(text4);
		}
		if (obj is PyDict pyDict4)
		{
			object o3 = Py.Or(pyDict4.Get("message"), pyDict4.Get("msg"));
			if (Py.Truthy(o3))
			{
				return Out(Py.Str(o3));
			}
		}
		return Out(Py.Truthy(text) ? text : "接口错误");
		string Out(string text5)
		{
			return Py.Slice(prefix + DecodeSseLine(Py.Truthy(text5) ? text5 : "接口错误"), null, 800);
		}
	}

	public static string DecodeSseLine(string raw)
	{
		if (raw == null)
		{
			return "";
		}
		if (raw.Length == 0 || raw.Any((char ch) => ch > 'ÿ') || raw.All((char ch) => ch < '\u0080'))
		{
			return raw;
		}
		string text;
		try
		{
			text = Utils.DecodeUtf8Strict(raw.Select((char ch) => (byte)ch).ToArray());
		}
		catch (Exception)
		{
			return raw;
		}
		if (!raw.Any((char ch) => ch >= '\u0080' && ch <= '\u009f') && !text.Any((char ch) => ch >= '一' && ch <= '鿿'))
		{
			return raw;
		}
		return text;
	}

	public static string DecodeSseLine(byte[] raw)
	{
		if (raw != null)
		{
			return Encoding.UTF8.GetString(raw);
		}
		return "";
	}

	private static bool ArgsComplete(string raw)
	{
		string text = Py.Strip(raw ?? "");
		if (text.Length == 0)
		{
			return true;
		}
		try
		{
			PyJson.Loads(text);
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static List<object> FlushTools(SortedDictionary<long, ToolSlot> acc)
	{
		List<object> list = new List<object>();
		foreach (KeyValuePair<long, ToolSlot> item in acc)
		{
			ToolSlot value = item.Value;
			list.Add(PyDict.Of("id", (value.id.Length > 0) ? value.id : ("call_" + item.Key), "type", "function", "function", PyDict.Of("name", value.name, "arguments", (value.arguments.Length > 0) ? value.arguments : "{}")));
		}
		return list;
	}

	private static List<object> FlushCompleteTools(SortedDictionary<long, ToolSlot> acc)
	{
		List<object> list = FlushTools(acc);
		if (list.Count == 0)
		{
			return null;
		}
		if (list.All((object t) => ArgsComplete(Py.S(Py.DictOr(((PyDict)t).Get("function")).Get("arguments")))))
		{
			return list;
		}
		return null;
	}

	private static PyDict Ev(string type, string k = null, object v = null)
	{
		PyDict pyDict = PyDict.Of("type", type);
		if (k != null)
		{
			pyDict[k] = v;
		}
		return pyDict;
	}

	public static IEnumerable<PyDict> AssembleStream(IEnumerable<byte[]> lineSource, bool expectUsage = false)
	{
		SortedDictionary<long, ToolSlot> toolAcc = new SortedDictionary<long, ToolSlot>();
		bool gotDelta = false;
		bool inReasoning = false;
		PyDict pendingDone = null;
		List<object> pendingTools = null;
		object lastUsage = null;
		new List<PyDict>();
		IEnumerator<byte[]> it = lineSource.GetEnumerator();
		while (true)
		{
			bool flag = false;
			bool flag2;
			try
			{
				flag2 = it.MoveNext();
			}
			catch (AiStreamBroken)
			{
				flag2 = false;
				flag = true;
			}
			if (flag)
			{
				List<object> tools = ((toolAcc.Count > 0) ? FlushCompleteTools(toolAcc) : null);
				if (tools != null || pendingTools != null)
				{
					if (Py.Truthy(lastUsage))
					{
						yield return Ev("usage", "usage", lastUsage);
					}
					yield return Ev("tool_calls", "tool_calls", tools ?? pendingTools);
				}
				else
				{
					yield return Ev("error", "message", "接口超时，正在换一次非流式");
				}
				yield break;
			}
			if (!flag2)
			{
				break;
			}
			byte[] current = it.Current;
			if (current == null || current.Length == 0)
			{
				continue;
			}
			string text = Py.Strip(DecodeSseLine(current));
			if (text.StartsWith("data:", StringComparison.Ordinal))
			{
				text = Py.Strip(text.Substring(5));
			}
			if (text.Length == 0)
			{
				continue;
			}
			if (text == "[DONE]")
			{
				string text2 = CloseReasoning();
				if (text2.Length > 0)
				{
					yield return Ev("delta", "text", text2);
				}
				List<object> list = ((toolAcc.Count > 0) ? FlushCompleteTools(toolAcc) : null);
				if (list != null)
				{
					pendingTools = list;
				}
				else if (toolAcc.Count > 0)
				{
					yield return Ev("error", "message", "工具参数不完整，正在换一次非流式");
					yield break;
				}
				if (Py.Truthy(lastUsage))
				{
					yield return Ev("usage", "usage", lastUsage);
				}
				if (pendingTools != null)
				{
					yield return Ev("tool_calls", "tool_calls", pendingTools);
				}
				else
				{
					yield return pendingDone ?? Ev("done");
				}
				yield break;
			}
			object obj;
			try
			{
				obj = PyJson.Loads(text);
			}
			catch (Exception)
			{
				continue;
			}
			if (!(obj is PyDict pyDict))
			{
				throw new AttributeError("'" + Py.TypeName(obj) + "' object has no attribute 'get'");
			}
			if (Py.Truthy(pyDict.Get("error")))
			{
				object obj2 = pyDict["error"];
				yield return Ev("error", "message", (obj2 is PyDict pyDict2) ? pyDict2.Get("message") : Py.Str(obj2));
				yield break;
			}
			object obj3 = pyDict.Get("usage");
			if (obj3 is PyDict { Count: >0 })
			{
				lastUsage = obj3;
			}
			if (!(Py.Or(pyDict.Get("choices"), new List<object>()) is List<object> { Count: not 0 } list2))
			{
				continue;
			}
			PyDict choice = (PyDict)list2[0];
			PyDict delta = (Py.Or(choice.Get("delta"), new PyDict()) as PyDict) ?? new PyDict();
			object obj4 = delta.Get("reasoning_content");
			if (obj4 is string { Length: >0 } rc)
			{
				if (!inReasoning)
				{
					inReasoning = true;
					gotDelta = true;
					yield return Ev("delta", "text", "<think>");
				}
				yield return Ev("delta", "text", DecodeSseLine(rc));
			}
			object text3 = delta.Get("content");
			if (Py.Truthy(text3))
			{
				string text4 = CloseReasoning();
				if (text4.Length > 0)
				{
					yield return Ev("delta", "text", text4);
				}
				gotDelta = true;
				yield return Ev("delta", "text", (text3 is string raw) ? DecodeSseLine(raw) : text3);
			}
			foreach (PyDict item in Py.ListOr(delta.Get("tool_calls")))
			{
				long key = (item.ContainsKey("index") ? Py.Int(item["index"]) : 0);
				if (!toolAcc.TryGetValue(key, out ToolSlot value))
				{
					ToolSlot toolSlot = (toolAcc[key] = new ToolSlot());
					value = toolSlot;
				}
				if (Py.Truthy(item.Get("id")))
				{
					value.id = Py.Str(item["id"]);
				}
				PyDict pyDict5 = (Py.Or(item.Get("function"), new PyDict()) as PyDict) ?? new PyDict();
				if (Py.Truthy(pyDict5.Get("name")))
				{
					value.name = Py.Str(pyDict5["name"]);
				}
				if (Py.Truthy(pyDict5.Get("arguments")))
				{
					value.arguments += Py.Str(pyDict5["arguments"]);
				}
			}
			object reason = choice.Get("finish_reason");
			if (Py.Eq(reason, "tool_calls"))
			{
				string text5 = CloseReasoning();
				if (text5.Length > 0)
				{
					yield return Ev("delta", "text", text5);
				}
				List<object> list3 = FlushCompleteTools(toolAcc);
				if (list3 == null)
				{
					yield return Ev("error", "message", "工具参数不完整，正在换一次非流式");
					yield break;
				}
				pendingTools = list3;
			}
			else if (Py.Eq(reason, "stop") || Py.Eq(reason, "length"))
			{
				string text6 = CloseReasoning();
				if (text6.Length > 0)
				{
					yield return Ev("delta", "text", text6);
				}
				if (!expectUsage)
				{
					yield return PyDict.Of("type", "done", "finish_reason", reason);
					yield break;
				}
				pendingDone = PyDict.Of("type", "done", "finish_reason", reason);
			}
		}
		string text7 = CloseReasoning();
		if (text7.Length > 0)
		{
			yield return Ev("delta", "text", text7);
		}
		List<object> list4 = ((toolAcc.Count > 0) ? FlushCompleteTools(toolAcc) : null);
		if (list4 != null)
		{
			pendingTools = list4;
		}
		else if (toolAcc.Count > 0)
		{
			yield return Ev("error", "message", "工具参数不完整，正在换一次非流式");
			yield break;
		}
		if (pendingTools != null)
		{
			if (Py.Truthy(lastUsage))
			{
				yield return Ev("usage", "usage", lastUsage);
			}
			yield return Ev("tool_calls", "tool_calls", pendingTools);
		}
		else if (pendingDone != null)
		{
			if (Py.Truthy(lastUsage))
			{
				yield return Ev("usage", "usage", lastUsage);
			}
			yield return pendingDone;
		}
		else if (gotDelta)
		{
			yield return Ev("done");
		}
		else
		{
			yield return Ev("error", "message", "接口没有返回内容");
		}
		string CloseReasoning()
		{
			if (inReasoning)
			{
				inReasoning = false;
				return "</think>";
			}
			return "";
		}
	}

	/// <summary>
	/// 测试用的可替换传输(AI5-T 假模型回放框架的唯一注入点)。
	/// 不为 null 时 <see cref="ChatStream" /> / <see cref="ChatOnce" /> 不再真的发 HTTP,
	/// 改为调用这个函数拿到响应;参数依次是(解析好的端点、请求体、是否流式)。
	/// 生产环境恒为 null,行为与加这个字段之前逐字一致。
	/// <para>约定:返回的流式响应仍旧走 <see cref="AiResponse.IterLines" /> + <see cref="AssembleStream" /> 的 SSE 解析,
	/// 非流式响应仍旧走 <see cref="AiResponse.Text" /> + JSON 解析 —— 这个字段只把「网线」换成脚本,不绕开任何解析路径。</para>
	/// <para>internal:仓库的 Windows 树没有 InternalsVisibleTo(见 PluginManager.cs 里那条刻意的 public),
	/// 所以测试工程用反射挂载(见 windos/tests/TipCL.Tests/AiReplay/AiReplayHarness.cs)。</para>
	/// </summary>
	internal static Func<PyDict, PyDict, bool, AiResponse> TestTransport;

	private static AIClientError HttpError(Exception exc, HttpCancel httpCancel)
	{
		if (httpCancel != null && httpCancel.Cancelled())
		{
			return new AIClientError("已停止");
		}
		return new AIClientError("连不上接口: " + exc.Message);
	}

	public static List<object> PrepareMessages(PyDict settings, List<object> messages)
	{
		if (messages == null || messages.Count == 0)
		{
			return messages;
		}
		// 摘要标记的内部字段（keep / reused / id）不发给上游，严格的 OpenAI 兼容端点会因为未知字段报 400
		if (messages.Any((object m) => m is PyDict d && Py.Eq(d.Get("role"), "user") && (d.Get("keep") != null || d.Get("reused") != null || d.Get("id") != null)))
		{
			messages = messages.Select(delegate(object m)
			{
				if (m is PyDict d && Py.Eq(d.Get("role"), "user") && (d.Get("keep") != null || d.Get("reused") != null || d.Get("id") != null))
				{
					PyDict c = d.Copy();
					c.Remove("keep");
					c.Remove("reused");
					c.Remove("id");
					return c;
				}
				return m;
			}).ToList();
		}
		if (!messages.Any((object m) => m is PyDict pyDict3 && Py.Truthy(pyDict3.Get("images"))))
		{
			return messages;
		}
		bool flag = SupportsImage(settings);
		List<object> list = new List<object>();
		foreach (object message in messages)
		{
			if (!(message is PyDict pyDict) || !Py.Truthy(pyDict.Get("images")))
			{
				list.Add(message);
				continue;
			}
			List<object> list2 = Py.ListOr(Py.Or(pyDict.Get("images"), new List<object>())).Where(Py.Truthy).ToList();
			PyDict pyDict2 = pyDict.Copy();
			pyDict2.Remove("images");
			if (list2.Count == 0)
			{
				list.Add(pyDict2);
				continue;
			}
			object o = pyDict2.Get("content");
			if (flag)
			{
				List<object> list3 = new List<object>();
				List<string> list4 = new List<string>();
				foreach (object item in list2.Take(4))
				{
					try
					{
						list3.Add(Images.EncodeFile(Py.Str(item)));
					}
					catch (ImageError imageError)
					{
						list4.Add(new PPath(Py.Str(item)).Name + "：" + imageError.Message);
					}
					catch (Exception e)
					{
						list4.Add(new PPath(Py.Str(item)).Name + "：" + Py.Slice(Py.ExcStr(e), null, 80));
					}
				}
				if (list3.Count > 0)
				{
					pyDict2["content"] = Images.BuildUserContent(Py.S(o), list3);
				}
				if (list4.Count > 0)
				{
					string text = "（这些图片没能附上：" + string.Join("；", list4) + "）";
					if (pyDict2["content"] is List<object> list5)
					{
						list5.Add(PyDict.Of("type", "text", "text", text));
					}
					else
					{
						pyDict2["content"] = Py.Strip(Py.Str(pyDict2.Req("content")) + "\n" + text);
					}
				}
			}
			else
			{
				string text2 = "（用户附了 " + list2.Count + " 张图片，但当前模型不支持看图，已省略。如需识别图片，请在设置里换成支持图片的模型。）";
				pyDict2["content"] = Py.Strip(Py.Str(o) + "\n" + text2);
			}
			list.Add(pyDict2);
		}
		return list;
	}

	private static PyDict Body(PyDict ep, PyDict settings, List<object> messages, List<object> tools, double temperature, bool stream)
	{
		if (Py.S(ep["model"]).Length == 0)
		{
			throw new AIClientError("还没选模型：到「设置 → AI 助手」刷新模型列表后选一个");
		}
		PyDict pyDict = PyDict.Of("model", ep["model"], "messages", PrepareMessages(settings, messages), "temperature", temperature, "stream", stream, "max_tokens", MaxOutputTokens(settings));
		if (tools != null && tools.Count > 0)
		{
			pyDict["tools"] = tools;
			pyDict["tool_choice"] = "auto";
		}
		// 插件 LLM 服务用：额外请求字段（如 reasoning_effort / thinking），覆盖进请求体
		if ((settings ?? new PyDict()).Get("ai_extra_body") is PyDict extraBody)
		{
			foreach (KeyValuePair<string, object> kv in extraBody)
			{
				pyDict[kv.Key] = kv.Value;
			}
		}
		return pyDict;
	}

	public static IEnumerable<PyDict> ChatStream(PyDict settings, List<object> messages, List<object> tools = null, double temperature = 0.3, HttpCancel httpCancel = null)
	{
		PyDict pyDict = ResolveEndpoint(settings);
		PyDict pyDict2 = Body(pyDict, settings, messages, tools, temperature, stream: true);
		pyDict2["stream_options"] = PyDict.Of("include_usage", true);
		bool expectUsage = true;
		AiSession aiSession = _Session();
		if (httpCancel != null)
		{
			httpCancel.Bind(aiSession);
			if (httpCancel.Cancelled())
			{
				throw new AIClientError("已停止");
			}
		}
		AiResponse aiResponse;
		try
		{
			// 回放框架挂上 TestTransport 后,这里不再发真实请求(生产为 null → 走原来的 HTTP 路径)
			aiResponse = ((TestTransport != null) ? TestTransport(pyDict, pyDict2, true) : aiSession.Post((string)pyDict["url"], (PyDict)pyDict["headers"], pyDict2, 15, 90, stream: true));
		}
		catch (AiRequestException exc)
		{
			// 内置线路择优偶尔会判错(探测源自身被挡、出口刚切换等):**连接层**失败就换另一条线再试一次,
			// 换线请求真拿到响应后由 Route.KeepLine 记住这条(重试也失败就不记,免得钉住另一条同样不通的线)。
			// HTTP 4xx/5xx 不在这里换 —— 那是服务端的真答复。
			PyDict pyDictAlt = Route.Alternate(pyDict, settings);
			if (pyDictAlt == null)
			{
				throw HttpError(exc, httpCancel);
			}
			try
			{
				aiResponse = aiSession.Post((string)pyDictAlt["url"], (PyDict)pyDictAlt["headers"], pyDict2, 15, 90, stream: true);
				Route.KeepLine(Py.S(pyDictAlt["route"]));
			}
			catch (AiRequestException exc2)
			{
				throw HttpError(exc2, httpCancel);
			}
		}
		if (httpCancel != null)
		{
			httpCancel.Bind(aiSession, aiResponse);
			if (httpCancel.Cancelled())
			{
				throw new AIClientError("已停止");
			}
		}
		if (aiResponse.StatusCode >= 400)
		{
			throw new AIClientError(_ErrText(aiResponse), aiResponse.StatusCode);
		}
		return AssembleStream(aiResponse.IterLines(), expectUsage);
	}

	public static PyDict ChatOnce(PyDict settings, List<object> messages, List<object> tools = null, double temperature = 0.3, HttpCancel httpCancel = null)
	{
		PyDict pyDict = ResolveEndpoint(settings);
		PyDict jsonBody = Body(pyDict, settings, messages, tools, temperature, stream: false);
		AiSession aiSession = _Session();
		if (httpCancel != null)
		{
			httpCancel.Bind(aiSession);
			if (httpCancel.Cancelled())
			{
				throw new AIClientError("已停止");
			}
		}
		AiResponse aiResponse;
		try
		{
			// 回放框架挂上 TestTransport 后,这里不再发真实请求(生产为 null → 走原来的 HTTP 路径)
			aiResponse = ((TestTransport != null) ? TestTransport(pyDict, jsonBody, false) : aiSession.Post((string)pyDict["url"], (PyDict)pyDict["headers"], jsonBody, 90, 90, stream: false));
		}
		catch (AiRequestException exc)
		{
			// 与 ChatStream 同一套:内置线连接层失败换另一条线再试一次(HTTP 4xx/5xx 不换)
			PyDict pyDictAlt = Route.Alternate(pyDict, settings);
			if (pyDictAlt == null)
			{
				throw HttpError(exc, httpCancel);
			}
			try
			{
				aiResponse = aiSession.Post((string)pyDictAlt["url"], (PyDict)pyDictAlt["headers"], jsonBody, 90, 90, stream: false);
				Route.KeepLine(Py.S(pyDictAlt["route"]));
			}
			catch (AiRequestException exc2)
			{
				throw HttpError(exc2, httpCancel);
			}
		}
		if (aiResponse.StatusCode >= 400)
		{
			throw new AIClientError(_ErrText(aiResponse), aiResponse.StatusCode);
		}
		object obj;
		try
		{
			obj = PyJson.Loads(aiResponse.Text);
		}
		catch (Exception inner)
		{
			string text = Py.Slice(DecodeSseLine(Py.Strip(aiResponse.Text ?? "")), null, 200);
			throw new AIClientError("接口返回的不是 JSON（HTTP " + aiResponse.StatusCode + "）：" + ((text.Length > 0) ? text : "空响应"), aiResponse.StatusCode, inner);
		}
		if (!(obj is PyDict pyDict2))
		{
			throw new AIClientError("接口返回格式异常（HTTP " + aiResponse.StatusCode + "）", aiResponse.StatusCode);
		}
		PyDict pyDict3 = (((Py.Or(pyDict2.Get("choices"), Py.L(new PyDict())) is List<object> { Count: >0 } list) ? list[0] : new PyDict()) as PyDict) ?? new PyDict();
		PyDict pyDict4 = (Py.Or(pyDict3.Get("message"), new PyDict()) as PyDict) ?? new PyDict();
		object obj2 = Py.Or(pyDict4.Get("content"), "");
		if (pyDict4.Get("reasoning_content") is string { Length: >0 } text2)
		{
			obj2 = "<think>" + text2 + "</think>" + Py.Str(obj2);
		}
		return PyDict.Of("content", obj2, "tool_calls", Py.Or(pyDict4.Get("tool_calls"), new List<object>()), "finish_reason", Py.Or(pyDict3.Get("finish_reason"), "stop"), "usage", Py.Or(pyDict2.Get("usage"), new PyDict()));
	}
}
