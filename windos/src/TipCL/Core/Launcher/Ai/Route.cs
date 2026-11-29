// 内置线路择优:出口 IP 多来源探测 → 按归属地选线。
//
// 内置网关有两条线(**同一套令牌、同一批模型**,只是入口不同):
//   * direct —— 国内直连线路:大陆出口走它最近;
//   * cf     —— Cloudflare 线路:国际出口(人在海外,或挂着代理/VPN)走它最近。
//
// 为什么按「出口 IP 的归属」判,而不是「哪条连得通」:两条一般都能连上,选错线**不报错**,
// 只是慢、偶尔断(跨境回源)。所以判据取归属地。
//
// 多来源:一次并发问多个 IP 归属服务(国内外都有 —— 单独一家被封 / 超时 / 返回垃圾都不影响结论),
// 第一个给出国家码的就是结论。结论缓存 30 分钟;探测失败 2 分钟后再试,期间沿用上一次结论。
//
// 三条纪律:
//   1. Base()/LineId() **从不发网络请求** —— 它们在 UI 线程上被调用(AI 页刷新标签、
//      设置页填状态行),不能被网络拖住;真去探测的只有 Warmup(),且跑在后台线程上;
//   2. Warmup() 只在明确的时机被调用:应用启动、AI 页出现、设置页出现;
//   3. 判错还能自纠:连接层失败时换另一条线重试一次(见 Client.ChatStream / ChatOnce 里的
//      Alternate 调用),换成功的那条线会被记住。HTTP 4xx/5xx 是服务端的真答复,不换线。
//
// 覆盖手段(排障 / 客服,不必改代码):
//   * 配置项 ai_route = auto(默认)/ cf / direct;
//   * 环境变量 TIPCL_AI_ROUTE 同上(优先于配置项)。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace TipCL.Core.Launcher.Ai;

public static class Route
{
	/// <summary>Cloudflare 线路(国际出口)。</summary>
	public const string CF = "cf";

	/// <summary>国内直连线路(也是历史默认线)。</summary>
	public const string DIRECT = "direct";

	public const string AUTO = "auto";

	/// <summary>探测结论有效期(秒)。</summary>
	private const int TTL_SECONDS = 1800;

	/// <summary>探测失败后的重试间隔(秒):失败期间沿用上一次结论。</summary>
	private const int RETRY_SECONDS = 120;

	/// <summary>连接层失败换线成功后,这条选择先钉住多久(秒),省得和还在飞的探测打架。</summary>
	private const int KEEP_SECONDS = 600;

	/// <summary>单个 IP 来源的读超时(秒)。</summary>
	private const int SOURCE_TIMEOUT_SEC = 3;

	/// <summary>一整轮探测的总预算(毫秒):到点就用已有结论/回落,不能把后台线程挂太久。</summary>
	private const int PROBE_BUDGET_MS = 3500;

	/// <summary>IP 归属来源表。混着国内好使的(ip-api 走明文 HTTP,国内一般能通)与海外好使的(HTTPS 那几家):
	/// 用户无论在大陆还是海外,总有一家答得上来。字段名见 TrySource。</summary>
	private static readonly string[] _SOURCES = new string[5]
	{
		"http://ip-api.com/json/?fields=status,countryCode,query",
		"https://api.myip.com",
		"https://ipwho.is/",
		"https://api.ip.sb/geoip",
		"https://ipinfo.io/json"
	};

	private static readonly object _lock = new object();

	private static string _lineId;

	private static string _ip = "";

	private static string _country = "";

	private static bool _detected;

	private static DateTime _expiresAt = DateTime.MinValue;

	private static Task _inflight;

	private static int _generation;

	/// <summary>探测用的 HTTP 取文本钩子(测试打桩用;生产为 null = 真发请求)。</summary>
	public static Func<string, string>? ProbeFetchHook;

	private sealed class ProbeHit
	{
		public string Ip = "";

		public string Country = "";
	}

	/// <summary>当前线路是不是「探测判出来的」(false = 还没探过 / 用户强制指定 / 刚因连接失败换过线)。</summary>
	public static bool Detected
	{
		get
		{
			lock (_lock)
			{
				return _detected;
			}
		}
	}

	/// <summary>当前该走哪条线的 id。**不发网络请求**:有结论用结论,没有就先按历史默认线走,
	/// 后台探完下一轮自己换(见 Warmup)。</summary>
	public static string LineId(PyDict settings)
	{
		string text = Override(settings);
		if (text.Length > 0)
		{
			return text;
		}
		lock (_lock)
		{
			if (!string.IsNullOrEmpty(_lineId))
			{
				return _lineId;
			}
		}
		return DIRECT;
	}

	/// <summary>线路的 base_url(带 /v1);取不到地址返回 ""。</summary>
	public static string Base(PyDict settings)
	{
		string text = Gateway(LineId(settings));
		if (text.Length <= 0)
		{
			return "";
		}
		return text + "/v1";
	}

	public static string Gateway(string id)
	{
		return (id == CF) ? Defaults.GatewayCfUrl() : Defaults.GatewayDirectUrl();
	}

	/// <summary>线路名(界面用):CF 是专有名词不翻,直连走词表。</summary>
	public static string LineText(string id)
	{
		return (id == CF) ? "CF" : I18nCore.Tr("直连");
	}

	/// <summary>界面用的一行摘要:「CF · 203.0.113.7 (US)」;还没探到出口 IP 就是「直连 · 未知」。</summary>
	public static string Summary(PyDict settings)
	{
		string text = LineText(LineId(settings));
		string text2;
		string text3;
		lock (_lock)
		{
			text2 = _ip;
			text3 = _country;
		}
		if (text2.Length == 0)
		{
			return text + " · " + I18nCore.Tr("未知");
		}
		return (text3.Length == 0) ? (text + " · " + text2) : (text + " · " + text2 + " (" + text3 + ")");
	}

	/// <summary>用户在设置里强制指定了哪条线(空 = 自动)。环境变量优先于配置项(排障时不用改用户配置)。</summary>
	public static string Override(PyDict settings)
	{
		try
		{
			string text = Normalize(Environment.GetEnvironmentVariable("TIPCL_AI_ROUTE"));
			if (text.Length > 0)
			{
				return text;
			}
		}
		catch (Exception)
		{
		}
		try
		{
			return Normalize(Py.S((settings ?? new PyDict()).Get("ai_route")));
		}
		catch (Exception)
		{
			return "";
		}
	}

	/// <summary>把 ai_route / TIPCL_AI_ROUTE 的写法收成两个 id(认不出来的当自动)。</summary>
	private static string Normalize(string value)
	{
		string text = Py.Lower(Py.Strip(value ?? ""));
		if (text == CF || text == "cloudflare" || text == "intl" || text == "international")
		{
			return CF;
		}
		if (text == DIRECT || text == "cn" || text == "china")
		{
			return DIRECT;
		}
		return "";
	}

	/// <summary>在后台探一轮出口 IP(同期只跑一个;结论没过期就直接返回)。
	/// 返回这轮(或正在飞的那轮)的 Task —— 测试 await 它就能确定性等结论,生产调用点忽略返回值。</summary>
	public static Task Warmup()
	{
		lock (_lock)
		{
			if (_inflight != null && !_inflight.IsCompleted)
			{
				return _inflight;
			}
			if (!string.IsNullOrEmpty(_lineId) && DateTime.UtcNow < _expiresAt)
			{
				return Task.CompletedTask;
			}
			int num = _generation;
			Task task = Task.Run(() => ProbeAndStore(num));
			_inflight = task;
			return task;
		}
	}

	/// <summary>丢弃已有结论(测试与排障用:下一轮 Warmup 会重新探)。</summary>
	public static void Reset()
	{
		lock (_lock)
		{
			_generation++;
			_lineId = null;
			_ip = "";
			_country = "";
			_detected = false;
			_expiresAt = DateTime.MinValue;
			_inflight = null;
		}
	}

	/// <summary>另一条线路的端点描述(给连接层失败后换线用);不该换线返回 null。
	/// 令牌与请求头与当前线路完全一样(两条线同一套凭据),所以直接沿用 ep 里的 headers;
	/// 自定义端点**不换线**:地址是用户自己填的,换掉就是把请求发到别处去了。
	/// 本方法**不改状态** —— 换线请求真拿到响应后,调用方再调 <see cref="KeepLine"/> 把这条记住
	/// (不然重试也失败时,反而把一条同样不通的线钉住了)。</summary>
	public static PyDict Alternate(PyDict ep, PyDict settings)
	{
		if (ep == null || !Py.Truthy(ep.Get("builtin")))
		{
			return null;
		}
		string text = Normalize(Py.S(ep.Get("route")));
		if (text.Length == 0)
		{
			return null;
		}
		if (Override(settings).Length > 0)
		{
			return null;   // 用户就是指定走这条的:连不上也别偷偷换
		}
		string text2 = ((text == CF) ? DIRECT : CF);
		string text3 = Gateway(text2);
		if (text3.Length <= 0)
		{
			return null;
		}
		string text4 = text3 + "/v1";
		return PyDict.Of("mode", "builtin", "url", text4 + "/chat/completions", "models_url", text4 + "/models", "headers", ep.Get("headers"), "model", ep.Get("model"), "public", false, "builtin", true, "route", text2);
	}

	/// <summary>换线后的那条线真的拿到响应了:记住它(比探测结论更可信 —— 它是实测连上的),并把 TTL 钉住。
	/// 调用点:Client.ChatStream / ChatOnce 的换线重试(拿到响应、不论 HTTP 状态)之后。</summary>
	public static void KeepLine(string id)
	{
		string text = Normalize(id);
		if (text.Length == 0)
		{
			return;
		}
		lock (_lock)
		{
			_generation++;   // 还在飞的探测结果作废,别把刚实测可用的选择又覆盖回去
			_lineId = text;
			_detected = false;
			_expiresAt = DateTime.UtcNow.AddSeconds(KEEP_SECONDS);
		}
	}

	private static void ProbeAndStore(int gen)
	{
		ProbeHit probeHit = null;
		try
		{
			probeHit = ProbeOnce();
		}
		catch (Exception)
		{
		}
		lock (_lock)
		{
			_inflight = null;
			if (gen != _generation)
			{
				return;   // 探测期间被 Reset / 换线了:这轮结果作废
			}
			if (probeHit != null && probeHit.Country.Length > 0)
			{
				_lineId = LineForCountry(probeHit.Country);
				_ip = probeHit.Ip;
				_country = probeHit.Country;
				_detected = true;
				_expiresAt = DateTime.UtcNow.AddSeconds(TTL_SECONDS);
			}
			else
			{
				// 一个来源都没答上来:沿用已有结论(哪怕没有结论也别乱翻),过 RETRY_SECONDS 再试
				_expiresAt = DateTime.UtcNow.AddSeconds(RETRY_SECONDS);
			}
		}
	}

	/// <summary>并发问各个来源,拿第一个有国别的结果;预算用完就返回 null(剩下的任务自己结束)。</summary>
	private static ProbeHit ProbeOnce()
	{
		List<Task<ProbeHit>> list = new List<Task<ProbeHit>>(_SOURCES.Length);
		foreach (string item in _SOURCES)
		{
			string url = item;
			list.Add(Task.Run(() => TrySource(url)));
		}
		DateTime dateTime = DateTime.UtcNow.AddMilliseconds(PROBE_BUDGET_MS);
		while (list.Count > 0)
		{
			int millisecondsTimeout = (int)Math.Max(1.0, (dateTime - DateTime.UtcNow).TotalMilliseconds);
			int num = Task.WaitAny(list.Cast<Task>().ToArray(), millisecondsTimeout);
			if (num < 0)
			{
				return null;
			}
			Task<ProbeHit> task = list[num];
			list.RemoveAt(num);
			ProbeHit result = null;
			try
			{
				result = task.GetAwaiter().GetResult();
			}
			catch (Exception)
			{
			}
			if (result != null)
			{
				return result;
			}
		}
		return null;
	}

	private static ProbeHit TrySource(string url)
	{
		string text = Fetch(url);
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		object obj;
		try
		{
			obj = PyJson.Loads(text);
		}
		catch (Exception)
		{
			return null;
		}
		if (!(obj is PyDict pyDict))
		{
			return null;
		}
		ProbeHit probeHit = new ProbeHit();
		string[] array = new string[4] { "ip", "query", "ip_address", "ipAddress" };
		foreach (string text2 in array)
		{
			string text3 = Py.Strip(Py.S(pyDict.Get(text2)));
			if (text3.Length > 0)
			{
				probeHit.Ip = text3;
				break;
			}
		}
		// 国别字段各家叫法不同,按「码优先、名字兜底」的顺序认(见文件头来源表)
		string[] array2 = new string[4] { "country_code", "countryCode", "cc", "country" };
		foreach (string text4 in array2)
		{
			string text5 = Py.Strip(Py.S(pyDict.Get(text4)));
			if (text5.Length > 0)
			{
				probeHit.Country = text5;
				break;
			}
		}
		if (probeHit.Country.Length == 0)
		{
			return null;
		}
		return probeHit;
	}

	/// <summary>只有 CN 算国内出口;港澳台与其它国家一律按国际出口走 CF 线
	/// (它们本来就不在大陆直连线的最优路径上)。</summary>
	private static string LineForCountry(string country)
	{
		string text = Py.Upper(Py.Strip(country ?? ""));
		if (text.Length == 2)
		{
			return (text == "CN") ? DIRECT : CF;
		}
		return text.Contains("CHINA") ? DIRECT : CF;
	}

	private static string Fetch(string url)
	{
		Func<string, string>? func = ProbeFetchHook;
		if (func != null)
		{
			try
			{
				return func(url);
			}
			catch (Exception)
			{
				return null;
			}
		}
		try
		{
			using AiSession aiSession = new AiSession();
			AiResponse aiResponse = aiSession.Get(url, PyDict.Of("Accept", "application/json"), SOURCE_TIMEOUT_SEC);
			if (aiResponse.StatusCode >= 400)
			{
				return null;
			}
			return aiResponse.Text;
		}
		catch (Exception)
		{
			return null;
		}
	}
}
