// 内置双线 + 出口 IP 择优(AI 线路)。
//
// 钉住五件事:
//   1. 两条内置线都在(国内直连 / Cloudflare),判「是不是内置地址」时带不带 /v1、带不带尾斜杠都认;
//   2. 出口归属 → 线路:CN 走直连线、其它(含港澳台)走 CF 线;判不出来时回落到历史默认的直连线;
//   3. **端点解析本身不发网络请求**(它在 UI 线程上被刷新标签调用),探测只发生在 Route.Warmup();
//   4. ai_route / TIPCL_AI_ROUTE 能强制指定;强制之后连接层失败也**不会**被偷偷换线;
//   5. 没强制时,连接层失败换线会记住新线路(比探测结论可信:它是实测连上的)。
//
// 探测走 Route.ProbeFetchHook 打桩(测试进程里不出网);钩子是**进程级静态字段**,
// 按本仓规矩挂串行集合(见 GlobalStateCollection 的说明)。
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class AiRouteTests
{
    /// <summary>每个用例收尾:撤掉桩、丢掉结论,别让全局状态漏给别的用例。</summary>
    private static void Cleanup()
    {
        Route.ProbeFetchHook = null;
        Route.Reset();
    }

    private static async Task<string> DetectWith(string json)
    {
        Route.Reset();
        Route.ProbeFetchHook = _ => json;
        await Route.Warmup();
        return Route.LineId(new PyDict());
    }

    // ————— 1. 两条线都在,内置地址判定宽容 —————

    [Fact]
    public void BothBuiltinLinesAreConfigured()
    {
        string[] lines = Defaults.BUILTIN_GATEWAYS;
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.False(string.IsNullOrWhiteSpace(l)));
        // 两条不能写成同一条(同一条 = 择优没意义)
        Assert.Equal(2, lines.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        // CF 线必须走 TLS;直连线是明文 HTTP
        Assert.StartsWith("https://", Defaults.GatewayCfUrl(), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("http://", Defaults.GatewayDirectUrl(), StringComparison.OrdinalIgnoreCase);
        // 历史默认线仍然是直连线:配置迁移/清洗拿 DEFAULT_API_BASE 比对,它不能随探测结果变
        Assert.Equal(Defaults.GatewayDirectUrl(), Defaults.DEFAULT_GATEWAY_URL);
        Assert.Equal(Defaults.GatewayDirectUrl() + "/v1", Defaults.DEFAULT_API_BASE);
    }

    [Fact]
    public void BuiltinModelNameMatchesTheBuiltinKey()
    {
        // 内置令牌只有这一个模型的权限(换名字会在服务端拿到 "This token has no access to model ...")
        Assert.Equal("deepseek-v4.1-flash:free", Defaults.DEFAULT_MODEL);
    }

    [Fact]
    public void IsBuiltinBaseAcceptsEveryBuiltinSpelling()
    {
        foreach (string line in Defaults.BUILTIN_GATEWAYS)
        {
            Assert.True(Defaults.IsBuiltinBase(line));
            Assert.True(Defaults.IsBuiltinBase(line + "/"));
            Assert.True(Defaults.IsBuiltinBase(line + "/v1"));
            Assert.True(Defaults.IsBuiltinBase(line + "/v1/"));
            Assert.True(Defaults.IsBuiltinBase("  " + line + "  "));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://api.openai.com/v1")]
    [InlineData("http://127.0.0.1:11434")]
    public void IsBuiltinBaseRejectsForeignAddresses(string url)
    {
        Assert.False(Defaults.IsBuiltinBase(url));
    }

    // ————— 2. 出口归属 → 线路 —————

    [Fact]
    public async Task ChineseEgressPicksDirectLine()
    {
        try
        {
            Route.Reset();
            Route.ProbeFetchHook = _ => "{\"status\":\"success\",\"countryCode\":\"CN\",\"query\":\"203.0.113.9\"}";
            await Route.Warmup();

            Assert.Equal(Route.DIRECT, Route.LineId(new PyDict()));
            Assert.True(Route.Detected);
            Assert.Contains("203.0.113.9", Route.Summary(new PyDict()), StringComparison.Ordinal);
            Assert.StartsWith(Defaults.GatewayDirectUrl(), Route.Base(new PyDict()), StringComparison.Ordinal);
        }
        finally
        {
            Cleanup();
        }
    }

    [Fact]
    public async Task InternationalEgressPicksCfLine()
    {
        try
        {
            Route.Reset();
            Route.ProbeFetchHook = _ => "{\"countryCode\":\"US\",\"query\":\"198.51.100.7\"}";
            await Route.Warmup();

            Assert.Equal(Route.CF, Route.LineId(new PyDict()));
            Assert.True(Route.Detected);
            Assert.Equal(Defaults.GatewayCfUrl() + "/v1", Route.Base(new PyDict()));
        }
        finally
        {
            Cleanup();
        }
    }

    [Theory]
    [InlineData("CN", Route.DIRECT)]
    [InlineData("US", Route.CF)]
    [InlineData("JP", Route.CF)]
    [InlineData("SG", Route.CF)]
    // 港澳台不算大陆出口:它们本来就不在大陆直连线的最优路径上
    [InlineData("HK", Route.CF)]
    [InlineData("TW", Route.CF)]
    public async Task CountryCodeMapsToLine(string code, string expect)
    {
        try
        {
            Assert.Equal(expect, await DetectWith("{\"countryCode\":\"" + code + "\"}"));
        }
        finally
        {
            Cleanup();
        }
    }

    [Theory]
    [InlineData("China", Route.DIRECT)]
    [InlineData("Japan", Route.CF)]
    [InlineData("United States", Route.CF)]
    public async Task CountryNameIsAccepted(string name, string expect)
    {
        try
        {
            // 各家来源字段不同:有的回国别码,有的回全名(country / cc / country_code 都认)
            Assert.Equal(expect, await DetectWith("{\"country\":\"" + name + "\"}"));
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
            // 一个来源都答不上来(全被挡/全超时/返回垃圾):按历史默认线走,不抛、不空转
            Route.Reset();
            Route.ProbeFetchHook = _ => null!;
            await Route.Warmup();

            Assert.Equal(Route.DIRECT, Route.LineId(new PyDict()));
            Assert.False(Route.Detected);
            // 摘要给的是「直连 · 未知」:结论没探到时不许假装知道出口 IP 在哪
            Assert.Contains(Route.LineText(Route.DIRECT), Route.Summary(new PyDict()), StringComparison.Ordinal);
        }
        finally
        {
            Cleanup();
        }
    }

    [Fact]
    public async Task GarbageBodyDoesNotPoisonTheConclusion()
    {
        try
        {
            Route.Reset();
            Route.ProbeFetchHook = _ => "<html>blocked</html>";
            await Route.Warmup();

            Assert.Equal(Route.DIRECT, Route.LineId(new PyDict()));
            Assert.False(Route.Detected);
        }
        finally
        {
            Cleanup();
        }
    }

    // ————— 3. 端点解析不发请求;探测只在 Warmup —————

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

            // 解析是在 UI 线程上跑的(刷新 AI 页标签 / 设置页状态行),一旦顺手发请求就是卡界面
            Assert.Equal(0, Volatile.Read(ref hits));
            // 还没结论时按历史默认线解析
            Assert.Equal("builtin", Py.S(ep.Get("mode")));
            Assert.Equal(Route.DIRECT, Py.S(ep.Get("route")));
            Assert.Equal(Defaults.GatewayDirectUrl() + "/v1/chat/completions", Py.S(ep.Get("url")));
            Assert.Equal(Defaults.GatewayDirectUrl() + "/v1/models", Py.S(ep.Get("models_url")));
        }
        finally
        {
            Cleanup();
        }
    }

    [Fact]
    public async Task WarmupCachesTheConclusion()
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

            await Route.Warmup();
            int first = Volatile.Read(ref hits);
            Assert.True(first > 0);

            await Route.Warmup();   // 结论没过期:再叫也不重探
            Assert.Equal(first, Volatile.Read(ref hits));
            Assert.Equal(Route.CF, Route.LineId(new PyDict()));
        }
        finally
        {
            Cleanup();
        }
    }

    // ————— 4/5. 强制指定与换线 —————

    [Fact]
    public async Task ManualOverrideBeatsDetection()
    {
        try
        {
            Route.Reset();
            Route.ProbeFetchHook = _ => "{\"countryCode\":\"US\"}";
            await Route.Warmup();
            Assert.Equal(Route.CF, Route.LineId(new PyDict()));

            Assert.Equal(Route.DIRECT, Route.LineId(PyDict.Of("ai_route", "direct")));
            Assert.Equal(Route.CF, Route.LineId(PyDict.Of("ai_route", "cf")));
            Assert.Equal(Route.DIRECT, Route.LineId(PyDict.Of("ai_route", "cn")));
            Assert.Equal(Route.CF, Route.LineId(PyDict.Of("ai_route", "cloudflare")));
            // 认不出来的写法 = 不强制,回到自动结论
            Assert.Equal(Route.CF, Route.LineId(PyDict.Of("ai_route", "whatever")));
        }
        finally
        {
            Cleanup();
        }
    }

    [Fact]
    public async Task EnvOverrideBeatsConfigOption()
    {
        string? before = Environment.GetEnvironmentVariable("TIPCL_AI_ROUTE");
        try
        {
            Route.Reset();
            Route.ProbeFetchHook = _ => "{\"countryCode\":\"CN\"}";
            await Route.Warmup();
            Assert.Equal(Route.DIRECT, Route.LineId(new PyDict()));

            // 排障时用环境变量临时改线,不必改用户配置(且优先于配置项)
            Environment.SetEnvironmentVariable("TIPCL_AI_ROUTE", "cf");
            Assert.Equal(Route.CF, Route.LineId(new PyDict()));
            Assert.Equal(Route.CF, Route.LineId(PyDict.Of("ai_route", "direct")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_AI_ROUTE", before);
            Cleanup();
        }
    }

    [Fact]
    public void ResolveEndpointUsesTheForcedLine()
    {
        try
        {
            Route.Reset();
            PyDict ep = Client.ResolveEndpoint(PyDict.Of("ai_route", "cf"));

            Assert.Equal("builtin", Py.S(ep.Get("mode")));
            Assert.Equal(Route.CF, Py.S(ep.Get("route")));
            Assert.Equal(Defaults.DEFAULT_MODEL, Py.S(ep.Get("model")));
            Assert.Equal(Defaults.GatewayCfUrl() + "/v1/chat/completions", Py.S(ep.Get("url")));
            Assert.Equal(Defaults.GatewayCfUrl() + "/v1/models", Py.S(ep.Get("models_url")));
            // 两条线同一套凭据:换线只换入口,不换令牌
            PyDict headers = (PyDict)ep.Get("headers")!;
            Assert.Equal("Bearer " + Defaults.DEFAULT_API_KEY, Py.S(headers.Get("Authorization")));
            Assert.Equal(Defaults.CLIENT_HEADER, Py.S(headers.Get("X-TipCL-Client")));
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

            PyDict ep = Client.ResolveEndpoint(new PyDict());   // 判成直连线
            Assert.Equal(Route.DIRECT, Py.S(ep.Get("route")));

            PyDict alt = Route.Alternate(ep, new PyDict());
            Assert.NotNull(alt);
            Assert.Equal(Route.CF, Py.S(alt.Get("route")));
            Assert.Equal(Defaults.GatewayCfUrl() + "/v1/chat/completions", Py.S(alt.Get("url")));
            Assert.Equal(Py.S(ep.Get("model")), Py.S(alt.Get("model")));
            Assert.Same(ep.Get("headers"), alt.Get("headers"));
            // Alternate 只算「该换到哪条」,**不动状态**:重试若也失败,不该把另一条同样不通的线钉住
            Assert.Equal(Route.DIRECT, Route.LineId(new PyDict()));

            // 换线请求真拿到响应后才记住(Route.KeepLine),之后解析直接走 CF(实测优先于探测结论)
            Route.KeepLine(Py.S(alt.Get("route")));
            Assert.Equal(Route.CF, Route.LineId(new PyDict()));
            Assert.False(Route.Detected);
        }
        finally
        {
            Cleanup();
        }
    }

    [Fact]
    public async Task AlternateNeverTouchesACustomEndpoint()
    {
        try
        {
            Route.Reset();
            Route.ProbeFetchHook = _ => "{\"countryCode\":\"US\"}";
            await Route.Warmup();

            PyDict settings = PyDict.Of("ai_mode", "custom", "ai_base_url", "https://api.example.com/v1", "ai_api_key", "sk-user", "ai_model", "m1");
            PyDict ep = Client.ResolveEndpoint(settings);
            Assert.Equal("custom", Py.S(ep.Get("mode")));
            // 自定义端点的地址是用户自己填的:连不上也不许偷偷把请求发到内置线上去
            Assert.Null(Route.Alternate(ep, settings));
        }
        finally
        {
            Cleanup();
        }
    }

    [Fact]
    public async Task ForcedLineIsNotSwitchedBehindTheUsersBack()
    {
        try
        {
            Route.Reset();
            Route.ProbeFetchHook = _ => "{\"countryCode\":\"US\"}";
            await Route.Warmup();

            PyDict settings = PyDict.Of("ai_route", "cf");
            PyDict ep = Client.ResolveEndpoint(settings);
            Assert.Equal(Route.CF, Py.S(ep.Get("route")));
            // 用户指定走 CF:连不上也别换到直连线上去(换了就是不听话)
            Assert.Null(Route.Alternate(ep, settings));
        }
        finally
        {
            Cleanup();
        }
    }
}