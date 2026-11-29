using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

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
		// AI6-A1(任务书 §2.4):上下文溢出单独成一类 —— 以前落在 unknown,既不重试也没人处理,
		// 于是一句「超出模型窗口」就只是把这一轮判死;现在由 AiAgent 认出这一类去做反应式压缩。
		if (IsContextOverflow(message))
		{
			return "context_overflow";
		}
		// AI6-A1(任务书 §2.5):输出上限被端点拒(400/422 + max_tokens 文案)单独成一类,
		// 由 AiAgent 走「降一档 8192 → 4096 → 2048 再重发」,不再当普通失败。
		if (IsOutputLimitRejection(message, status))
		{
			return "output_limit";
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

	/// <summary>AI6-A1:「端点拒绝了这个 max_tokens」的文案特征(照任务书 §2.5 的匹配表)。</summary>
	private static readonly string[] _OUTPUT_LIMIT_KEYS = new string[6]
	{
		"max_tokens", "max_output_tokens", "too large", "must be less than", "exceeds", "最大" // i18n:ignore(内部匹配串:比对上游报文,不能翻译)
	};

	/// <summary>400/422 且文案说输出上限太大(且**不是**上下文溢出)= 该把输出上限降一档。</summary>
	public static bool IsOutputLimitRejection(string message, int status)
	{
		if (status != 400 && status != 422)
		{
			return false;
		}
		if (IsContextOverflow(message))
		{
			return false;
		}
		string text = Py.Lower(message ?? "");
		return _OUTPUT_LIMIT_KEYS.Any((string k) => text.Contains(Py.Lower(k)));
	}

	/// <summary>默认 8192,夹在 512–32768(任务书 §2.5;以前只有下限,用户填多大都照发)。</summary>
	public static long MaxOutputTokens(PyDict settings)
	{
		object a = (settings ?? new PyDict()).Get("ai_max_tokens");
		try
		{
			return Math.Clamp(Py.Int(Py.Or(a, 8192L)), 512L, 32768L);
		}
		catch (TypeError)
		{
			return 8192L;
		}
		catch (ValueError)
		{
			return 8192L;
		}
	}

	// ——————— AI6-A1(任务书 §2.5):输出上限的进程内降级阶梯 8192 → 4096 → 2048 ———————

	private static readonly object OutputLadderLock = new();

	/// <summary>(baseUrl|model) → 降级后允许的上限;进程内记住,之后流式与非流式都用它。</summary>
	private static readonly Dictionary<string, long> OutputLadder = new();

	internal static void ResetOutputLadder()
	{
		lock (OutputLadderLock)
		{
			OutputLadder.Clear();
		}
	}

	private static string LadderKey(PyDict ep)
		=> Py.S(ep.Get("url")) + "|" + Py.S(ep.Get("model"));

	/// <summary>这次请求实际要发的 max_tokens(命中降级阶梯时取更小的那一档)。</summary>
	public static long EffectiveMaxOutputTokens(PyDict settings, PyDict ep)
	{
		long baseValue = MaxOutputTokens(settings);
		if (ep == null)
		{
			return baseValue;
		}
		lock (OutputLadderLock)
		{
			if (OutputLadder.TryGetValue(LadderKey(ep), out long cap) && cap > 0 && cap < baseValue)
			{
				return cap;
			}
		}
		return baseValue;
	}

	/// <summary>
	/// 端点拒绝了当前输出上限 → 记住下一档并返回 true(8192 → 4096 → 2048,到底了返回 false)。
	/// 键是 (baseUrl, model):换模型 / 换端点各算各的。
	/// </summary>
	public static bool TryDegradeOutput(PyDict settings, out long next)
	{
		next = 0;
		PyDict ep;
		try
		{
			ep = ResolveEndpoint(settings);
		}
		catch (AIClientError)
		{
			return false;
		}
		long current = EffectiveMaxOutputTokens(settings, ep);
		long step = current > 4096 ? 4096 : (current > 2048 ? 2048 : 0);
		if (step <= 0)
		{
			return false;
		}
		lock (OutputLadderLock)
		{
			OutputLadder[LadderKey(ep)] = step;
		}
		next = step;
		return true;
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

	/// <summary>
	/// 这一档**实际会发出去**的模型名。
	/// AI5-A8 / D-89(2026-11-28 用户裁决):内置网关(builtin)档**也**认 `ai_model` ——
	/// 以前这里一律写死 <see cref="Defaults.DEFAULT_MODEL"/>,于是「备用模型(可选)」这一档设置在
	/// 内置网关下完全空转,还会出现「界面说切到备用模型、实际发的还是内置默认模型」的假承诺。
	/// 向后兼容:`ai_model` 为空时逐字节等于旧行为(`Defaults.DEFAULT_MODEL`)。
	/// ⚠ 风险:内置网关是否接受非默认的模型名**没有验证手段**(它指向后端服务,本轮不许联网实测);
	/// 若网关只认自己的模型名,用户设了别的名字会让请求失败 —— 这是用户已知并接受的代价(见 D-89),
	/// 失败时 <see cref="TipCL.Core.Launcher.Ai.AiAgent"/> 会尽量给一句可读提示。
	/// </summary>
	public static string EffectiveModel(PyDict settings)
	{
		if (IsCustom(Mode(settings)))
		{
			return CustomModel(settings);
		}
		string custom = Py.Strip(Py.S((settings ?? new PyDict()).Get("ai_model")));
		return (custom.Length > 0) ? custom : Defaults.DEFAULT_MODEL;
	}

	public static PyDict ModelCaps(PyDict settings)
	{
		string mode = Mode(settings);
		string text = EffectiveModel(settings);
		string baseUrl = IsCustom(mode)
			? NormalizeBase(Py.S(settings.Get("ai_base_url")))
			: Route.Base(settings);   // builtin:两条内置线里当前该走的那条(出口 IP 择优)
		return TipCL.Core.Launcher.Ai.ModelCaps.Resolve(text, TipCL.Core.Launcher.Ai.ModelCaps.ApiTypeForMode(mode), baseUrl, settings);
	}

	/// <summary>当前生效的模型名(与请求里实际发的那一个同源,见 <see cref="EffectiveModel"/>)。</summary>
	public static string CurrentModel(PyDict settings) => EffectiveModel(settings);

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
		// AI5-A8 / D-89:内置网关的模型名不再写死 —— 设置里有 ai_model 就用它,否则与旧行为逐字节一致
		return PyDict.Of("mode", "builtin", "url", text3 + "/chat/completions", "models_url", text3 + "/models", "headers", headers2, "model", EffectiveModel(settings), "public", false, "builtin", true, "route", lineId);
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

	/// <summary>
	/// AI5-T:一次出站请求的快照(工具集与模型名都从 <see cref="Body"/> 里读,不再另存一份)。
	/// 生产路径不会构造它,只有测试注入点会用。
	/// </summary>
	internal sealed class TestRequest
	{
		/// <summary>请求地址(生产里是 `&lt;base&gt;/chat/completions`)。</summary>
		public string Url = "";

		/// <summary>true = 流式(ChatStream 发起的);false = 非流式(ChatOnce 发起的)。</summary>
		public bool Stream;

		/// <summary>实际发出去的请求体:model / messages / tools / stream / max_tokens ...</summary>
		public PyDict Body = new();
	}

	/// <summary>
	/// AI5-T 假模型回放:可替换传输的注入点。非 null 时 <see cref="ChatStream"/> 与
	/// <see cref="ChatOnce"/> **不再建 AiSession、不走网络**,改由它按请求体造一个 <see cref="AiResponse"/>;
	/// 响应体的消费路径一个字都不变 —— 流式仍走 <see cref="AssembleStream"/> 的 SSE 装配,
	/// 非流式仍走原来的 JSON 解析,所以回放测试验的就是生产那条路径。
	/// 生产恒为 null(行为不变);测试里由 tests/TipCL.Tests/Ai5T 的 FakeModel 装上,用完必须还原。
	/// </summary>
	internal static Func<TestRequest, AiResponse>? TestTransport;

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
		// AI6-A1(§2.5):max_tokens 走「有效输出上限」—— 端点拒过 8192 之后就按阶梯用 4096 / 2048,
		// 流式与非流式共用同一个 Body,所以两边必定一致。
		PyDict pyDict = PyDict.Of("model", ep["model"], "messages", PrepareMessages(settings, messages), "temperature", temperature, "stream", stream, "max_tokens", EffectiveMaxOutputTokens(settings, ep));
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
		// AI5-T 注入点:假响应照样喂给 AssembleStream,SSE 装配路径不变(见 TestTransport 的说明)
		if (TestTransport != null)
		{
			if (httpCancel != null && httpCancel.Cancelled())
			{
				throw new AIClientError("已停止");
			}
			AiResponse fake = TestTransport(new TestRequest { Url = (string)pyDict["url"], Stream = true, Body = pyDict2 });
			if (fake == null)
			{
				throw new AIClientError("测试传输没有返回响应");
			}
			if (fake.StatusCode >= 400)
			{
				throw new AIClientError(_ErrText(fake), fake.StatusCode);
			}
			return GuardStream(fake, null, AssembleStream(fake.IterLines(), expectUsage));
		}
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
			aiResponse = aiSession.Post((string)pyDict["url"], (PyDict)pyDict["headers"], pyDict2, 15, 90, stream: true);
		}
		catch (AiRequestException exc)
		{
			// 内置线路择优偶尔会判错(探测源自身被挡、出口刚切换等):**连接层**失败就换另一条线再试一次,
			// 换线请求真拿到响应后由 Route.KeepLine 记住这条(重试也失败就不记,免得钉住另一条同样不通的线)。
			// HTTP 4xx/5xx 不在这里换 —— 那是服务端的真答复。
			PyDict pyDict3 = Route.Alternate(pyDict, settings);
			if (pyDict3 == null)
			{
				throw HttpError(exc, httpCancel);
			}
			try
			{
				aiResponse = aiSession.Post((string)pyDict3["url"], (PyDict)pyDict3["headers"], pyDict2, 15, 90, stream: true);
				Route.KeepLine(Py.S(pyDict3["route"]));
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
		return GuardStream(aiResponse, aiSession, AssembleStream(aiResponse.IterLines(), expectUsage));
	}

	/// <summary>
	/// 把「这次请求的响应 + 会话」绑到事件流上:枚举结束 / 提前 break / 抛异常时一起释放。
	/// 以前 ChatStream 只是 new 了 AiSession 与 AiResponse 却从不释放 —— 每轮对话漏一个
	/// HttpClient+Handler 和一条连接(handler 不从 GC 里回收连接池),长时间聊天后表现为
	/// 「AI 越用越慢、忽然连不上接口」。ChatStream 返回的是惰性序列,只能在枚举真正结束时释放,
	/// 所以用这层包装而不是 using。会话 Dispose 会 Cancel 掉 CTS,进而把已注册的响应一并释放。
	/// </summary>
	private static IEnumerable<PyDict> GuardStream(AiResponse resp, AiSession sess, IEnumerable<PyDict> inner)
	{
		try
		{
			foreach (PyDict ev in inner)
			{
				yield return ev;
			}
		}
		finally
		{
			try
			{
				resp?.Dispose();
			}
			catch (Exception)
			{
			}
			try
			{
				sess?.Dispose();
			}
			catch (Exception)
			{
			}
		}
	}

	public static PyDict ChatOnce(PyDict settings, List<object> messages, List<object> tools = null, double temperature = 0.3, HttpCancel httpCancel = null)
	{
		PyDict pyDict = ResolveEndpoint(settings);
		PyDict jsonBody = Body(pyDict, settings, messages, tools, temperature, stream: false);
		// AI5-T 注入点:假响应照样走下面的 OnceReply(非流式解析路径不变,见 TestTransport 的说明)
		if (TestTransport != null)
		{
			if (httpCancel != null && httpCancel.Cancelled())
			{
				throw new AIClientError("已停止");
			}
			return OnceReply(TestTransport(new TestRequest { Url = (string)pyDict["url"], Stream = false, Body = jsonBody }));
		}
		// using:非流式这条路以前也不释放会话 → 每次调用漏一个 HttpClient(连接池随之泄漏)
		using AiSession aiSession = _Session();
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
			aiResponse = aiSession.Post((string)pyDict["url"], (PyDict)pyDict["headers"], jsonBody, 90, 90, stream: false);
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
		return OnceReply(aiResponse);
	}

	/// <summary>把一次非流式响应解析成 {content, tool_calls, finish_reason, usage}(生产与假传输共用这一份)。</summary>
	private static PyDict OnceReply(AiResponse aiResponse)
	{
		if (aiResponse == null)
		{
			throw new AIClientError("测试传输没有返回响应");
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
