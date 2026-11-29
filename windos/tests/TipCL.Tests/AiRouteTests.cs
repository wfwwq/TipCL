using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests;

/// <summary>
/// 本文件的用例会改进程级全局状态(Route 的探测桩与结论缓存),而且别的用例(AiModeTests)
/// 会**读**同一份状态 —— 所以整类挂在一个禁并行的集合上,别和别的类同时跑。
/// </summary>
[CollectionDefinition("AI 线路全局状态", DisableParallelization = true)]
public sealed class AiRouteCollection
{
}

/// <summary>
/// 内置双线(国内直连 / Cloudflare)+ 出口 IP 择优。
/// 与 Linux 侧 tests/TipCL.Tests/Core/AiRouteTests.cs 同一批不变量:
/// 两条线都在、CN 走直连其余走 CF、判不出来回落直连、解析端点不发请求、
/// ai_route / TIPCL_AI_ROUTE 可强制指定且强制后不换线。
/// </summary>
[Collection("AI 线路全局状态")]
public class AiRouteTests
{
	private static void Cleanup()
	{
		Route.ProbeFetchHook = null;
		Route.Reset();
	}

	[Fact]
	public void BothBuiltinLinesAreConfigured()
	{
		string[] lines = Defaults.BUILTIN_GATEWAYS;
		Assert.Equal(2, lines.Length);
		Assert.Equal(2, lines.Distinct(StringComparer.OrdinalIgnoreCase).Count());
		Assert.StartsWith("https://", Defaults.GatewayCfUrl(), StringComparison.OrdinalIgnoreCase);
		Assert.StartsWith("http://", Defaults.GatewayDirectUrl(), StringComparison.OrdinalIgnoreCase);
		// 历史默认线仍然是直连线:配置迁移/清洗拿它比对,不能随探测结果变
		Assert.Equal(Defaults.GatewayDirectUrl(), Defaults.DEFAULT_GATEWAY_URL);
		Assert.Equal(Defaults.GatewayDirectUrl() + "/v1", Defaults.DEFAULT_API_BASE);
	}

	[Fact]
	public void IsBuiltinBaseAcceptsEveryBuiltinSpelling()
	{
		foreach (string line in Defaults.BUILTIN_GATEWAYS)
		{
			Assert.True(Defaults.IsBuiltinBase(line));
			Assert.True(Defaults.IsBuiltinBase(line + "/"));
			Assert.True(Defaults.IsBuiltinBase(line + "/v1"));
		}
		Assert.False(Defaults.IsBuiltinBase("https://api.openai.com/v1"));
		Assert.False(Defaults.IsBuiltinBase(""));
	}

	[Theory]
	[InlineData("CN", Route.DIRECT)]
	[InlineData("US", Route.CF)]
	[InlineData("JP", Route.CF)]
	[InlineData("HK", Route.CF)]
	public async Task EgressCountryPicksLine(string code, string expect)
	{
		try
		{
			Route.Reset();
			Route.ProbeFetchHook = _ => "{\"countryCode\":\"" + code + "\",\"query\":\"203.0.113.9\"}";
			await Route.Warmup();

			Assert.Equal(expect, Route.LineId(new PyDict()));
			Assert.True(Route.Detected);
			Assert.Equal((expect == Route.CF) ? Defaults.GatewayCfUrl() + "/v1" : Defaults.GatewayDirectUrl() + "/v1", Route.Base(new PyDict()));
		}
		finally
		{
			Cleanup();
		}
	}

	[Fact]
	public async Task AllSourcesFailingFallsBackToDirectLine()
	{
		try
		{
			Route.Reset();
			Route.ProbeFetchHook = _ => null;
			await Route.Warmup();

			Assert.Equal(Route.DIRECT, Route.LineId(new PyDict()));
			Assert.False(Route.Detected);
		}
		finally
		{
			Cleanup();
		}
	}

	[Fact]
	public void ResolveEndpointNeverTouchesTheNetwork()
	{
		try
		{
			Route.Reset();
			int hits = 0;
			Route.ProbeFetchHook = _ =>
			{
				Interlocked.Increment(ref hits);
				return "{\"countryCode\":\"US\"}";
			};

			PyDict ep = Client.ResolveEndpoint(new PyDict());

			// 解析在 UI 线程上跑(刷新标签/状态行):一旦顺手发请求就是卡界面
			Assert.Equal(0, Volatile.Read(ref hits));
			Assert.Equal(Route.DIRECT, ep["route"]);
			Assert.Equal(Defaults.DEFAULT_API_BASE + "/chat/completions", ep["url"]);
			Assert.Equal("Bearer " + Defaults.DEFAULT_API_KEY, ((PyDict)ep["headers"])["Authorization"]);
		}
		finally
		{
			Cleanup();
		}
	}

	[Fact]
	public void ForcedLineIsUsedAndNeverSwapped()
	{
		try
		{
			Route.Reset();
			PyDict settings = PyDict.Of("ai_route", "cf");
			PyDict ep = Client.ResolveEndpoint(settings);
			Assert.Equal(Route.CF, ep["route"]);
			Assert.Equal(Defaults.GatewayCfUrl() + "/v1/chat/completions", ep["url"]);
			// 用户指定走 CF:连不上也别偷偷换成直连线
			Assert.Null(Route.Alternate(ep, settings));
			// 自定义端点同样不换线(地址是用户自己填的)
			PyDict customSettings = PyDict.Of("ai_mode", "custom", "ai_base_url", "https://api.example.com/v1", "ai_model", "m1");
			Assert.Null(Route.Alternate(Client.ResolveEndpoint(customSettings), customSettings));
		}
		finally
		{
			Cleanup();
		}
	}

	[Fact]
	public async Task AlternateSwapsBuiltinLineAndRemembersIt()
	{
		try
		{
			Route.Reset();
			Route.ProbeFetchHook = _ => "{\"countryCode\":\"CN\"}";
			await Route.Warmup();

			PyDict ep = Client.ResolveEndpoint(new PyDict());
			Assert.Equal(Route.DIRECT, ep["route"]);

			PyDict alt = Route.Alternate(ep, new PyDict());
			Assert.NotNull(alt);
			Assert.Equal(Route.CF, alt["route"]);
			Assert.Equal(Defaults.GatewayCfUrl() + "/v1/chat/completions", alt["url"]);
			Assert.Same(ep["headers"], alt["headers"]);
			// Alternate 只算「该换到哪条」,**不动状态**:重试若也失败,不该把另一条同样不通的线钉住
			Assert.Equal(Route.DIRECT, Route.LineId(new PyDict()));
			// 换线请求真拿到响应后才由 KeepLine 记住:之后解析直接走 CF(实测优先于探测结论)
			Route.KeepLine(Py.S(alt["route"]));
			Assert.Equal(Route.CF, Route.LineId(new PyDict()));
			Assert.False(Route.Detected);
		}
		finally
		{
			Cleanup();
		}
	}
}
