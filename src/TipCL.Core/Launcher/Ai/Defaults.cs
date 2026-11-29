// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/Ai/Defaults.cs(M1-A4 搬运,仅改跨平台适配;Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫)
//
// 内置 AI 网关的地址与令牌一律**混淆存放**(单字节 XOR 的字节数组,文件名与数组名都不写域名/令牌):
//   1. 机器人扫仓库 / 扫二进制时抓不到明文 URL 与 sk- 令牌(明文写死的位置是爬虫最爱);
//   2. 轮换地址或令牌只改这两段字节数组,不必动任何调用点。
// 想要重新生成字节数组:让 tools/ai-endpoint-mask.py 现算(它只吃命令行参数,不存任何密钥)。
using System;
using System.Collections.Generic;
using System.Text;

namespace TipCL.Core.Launcher.Ai;

public static class Defaults
{
	private const int _GW_MASK = 90;

	/// <summary>国内直连线路(gateway,不含 /v1)。</summary>
	private static readonly byte[] _GW_DIRECT_BYTES = new byte[18]
	{
		50, 46, 46, 42, 96, 117, 117, 52, 63,
		45, 116, 105, 43, 116, 50, 59, 51, 40
	};

	/// <summary>Cloudflare 线路(gateway,不含 /v1):国际出口走它。</summary>
	private static readonly byte[] _GW_CF_BYTES = new byte[30]
	{
		50, 46, 46, 42, 41, 96, 117, 117, 59, 42,
		51, 116, 54, 47, 55, 51, 52, 59, 59, 51,
		116, 62, 42, 62, 52, 41, 116, 53, 40, 61
	};

	private const int _TOK_MASK = 55;

	private static readonly byte[] _TOK_BYTES = new byte[51]
	{
		68, 92, 26, 6, 7, 117, 1, 95, 93, 6,
		95, 103, 99, 83, 127, 126, 103, 88, 82, 124,
		71, 120, 15, 101, 102, 7, 80, 102, 95, 79,
		94, 99, 96, 97, 65, 80, 99, 70, 122, 82,
		98, 77, 2, 103, 120, 98, 4, 66, 109, 125,
		123
	};

	/// <summary>两条内置线路(去尾斜杠、不含 /v1)。顺序有意义:第 0 条是历史默认线。</summary>
	public static readonly string[] BUILTIN_GATEWAYS = new string[2] { GatewayDirectUrl(), GatewayCfUrl() };

	/// <summary>历史默认网关 = 国内直连线。配置迁移 / 清洗拿它判断「用户填的是不是内置地址」,
	/// 所以它**必须稳定**(不能随出口 IP 探测结果变):真正该走哪条线由 Route 决定。</summary>
	public static readonly string DEFAULT_GATEWAY_URL = BUILTIN_GATEWAYS[0];

	public static readonly string DEFAULT_API_BASE = DefaultApiBase();

	public static readonly string DEFAULT_API_KEY = DefaultApiKey();

	/// <summary>内置网关默认模型。这个 key 只有 deepseek-v4.1-flash:free 的权限(见内置令牌所属网关的 /v1/models),
	/// 改回别的名字会在服务端拿到 "This token has no access to model ..."。</summary>
	public const string DEFAULT_MODEL = "deepseek-v4.1-flash:free";

	public static readonly string CLIENT_HEADER = "TipCL/" + TipCL.Core.Launcher.AppInfo.APP_VERSION;

	public const int MAX_TOOL_ROUNDS_MAIN = 20;

	public const int MAX_TOOL_ROUNDS_SUBAGENT = 4;

	public const int MAX_TOOL_ROUNDS = 20;

	public const int MAX_HISTORY = 24;

	public const int MAX_TOOL_RESULT = 8000;

	public const int STREAM_CONNECT_TIMEOUT = 15;

	public const int STREAM_READ_TIMEOUT = 90;

	public const int ONCE_TIMEOUT = 90;

	private static string Unmask(byte[] data, int mask)
	{
		byte[] array = new byte[data.Length];
		for (int i = 0; i < data.Length; i++)
		{
			array[i] = (byte)((data[i] ^ mask) & 0xFF);
		}
		return Encoding.UTF8.GetString(array);
	}

	public static string GatewayDirectUrl()
	{
		try
		{
			return Py.RStrip(Py.Strip(Unmask(_GW_DIRECT_BYTES, 90)), "/");
		}
		catch (Exception)
		{
			return "";
		}
	}

	public static string GatewayCfUrl()
	{
		try
		{
			return Py.RStrip(Py.Strip(Unmask(_GW_CF_BYTES, 90)), "/");
		}
		catch (Exception)
		{
			return "";
		}
	}

	public static string DefaultGatewayUrl()
	{
		return GatewayDirectUrl();
	}

	public static string DefaultApiBase()
	{
		string text = DefaultGatewayUrl();
		if (text.Length <= 0)
		{
			return "";
		}
		return text + "/v1";
	}

	/// <summary>这条地址是不是内置线(含带 /v1 的写法,尾斜杠宽容)。用户填成内置地址 = 没填,
	/// 配置迁移/清洗靠它把「内置地址」与「用户自己的网关」分开。</summary>
	public static bool IsBuiltinBase(string url)
	{
		string text = Py.RStrip(Py.Strip(url ?? ""), "/");
		if (text.Length == 0)
		{
			return false;
		}
		foreach (string text2 in BuiltinBaseVariants())
		{
			if (text == text2)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>内置线的全部写法(gateway 与 gateway/v1),去尾斜杠。</summary>
	public static string[] BuiltinBaseVariants()
	{
		List<string> list = new List<string>();
		foreach (string item in BUILTIN_GATEWAYS)
		{
			string text = Py.RStrip(Py.Strip(item ?? ""), "/");
			if (text.Length <= 0)
			{
				continue;
			}
			list.Add(text);
			list.Add(text + "/v1");
		}
		return list.ToArray();
	}

	public static string DefaultApiKey()
	{
		try
		{
			return Py.Strip(Unmask(_TOK_BYTES, 55));
		}
		catch (Exception)
		{
			return "";
		}
	}
}
