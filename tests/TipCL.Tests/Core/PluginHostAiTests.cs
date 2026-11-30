// 插件宿主 AI 与凭据 API（Linux）用例：
//   · llm.providers / llm.models / llm.stream / llm.abort —— 本地假 OpenAI 兼容服务（HttpListener）验证真增量与 abort；
//   · credentials.resolve / set / status —— 文件后端 0600 + 日志无明文；secret-tool（libsecret）两条路径；
//   · ai.chats.* —— 与界面共用 ai_chats.json 的 Store，真跑一个 AiAgent 回合；
//   · presets.* —— 注册/反注册/持久化/系统提示词注入；
//   · host.hello 的 theme 字段。
//
// 这些用例会改 Config.CONFIG.data / Utils.ROOT / Store 的测试目录，按 GlobalStateCollection 串行跑。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;
using Xunit.Abstractions;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class PluginHostAiTests
{
	private readonly ITestOutputHelper _out;

	public PluginHostAiTests(ITestOutputHelper output)
	{
		_out = output;
	}

	// ───────────────────────────── 夹具 ─────────────────────────────

	private sealed class Env : IDisposable
	{
		public readonly string Home;
		public readonly PluginDirs Dirs;
		public readonly FakeHost Host;
		public readonly PluginHostApi Api;
		public readonly RecordingUi Ui = new RecordingUi();
		private readonly string _prevRoot;
		private readonly string _prevStore;
		private readonly string? _prevSessions;
		private readonly string? _prevPresets;

		public Env()
		{
			_prevRoot = Utils.ROOT;
			_prevStore = Store.StoreFileOverride;
			_prevSessions = Store.SessionsDir;
			_prevPresets = AiPresets.StoreFileOverride;
			Home = Path.Combine(Path.GetTempPath(), "tipcl-hostai-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Home);
			Utils.SetRoot(Home);
			Config.Reset();
			Store.StoreFileOverride = Path.Combine(Home, "ai_chats.json");
			Store.SessionsDir = Path.Combine(Home, "cache", "ai_sessions");
			AiPresets.StoreFileOverride = Path.Combine(Home, "ai_presets.json");
			AiPresets.Reset();
			Dirs = new PluginDirs(Home);
			Host = new FakeHost(Dirs);
			Api = new PluginHostApi(Host);
			Api.Ui = Ui;
		}

		public PluginManifest Install(string id, string[] permissions, string extraManifest = "")
		{
			string dir = Dirs.PluginDir(id);
			Directory.CreateDirectory(dir);
			string perms = string.Join(",", permissions.Select(p => "\"" + p + "\""));
			File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
				"{\"id\":\"" + id + "\",\"name\":\"" + id + "\",\"version\":\"1.2.3\",\"runtime\":\"node\"," +
				"\"main\":\"main.js\",\"permissions\":[" + perms + "]" + extraManifest + "}");
			File.WriteAllText(Path.Combine(dir, "main.js"), "export function apply(ctx) {}\n");
			PluginManifest m = PluginManifest.LoadDir(dir);
			Host.Manifests[id] = m;
			return m;
		}

		public void Configure(FakeOpenAi server, string model = "fake-a", string key = "test-key-123456")
		{
			Config.CONFIG.data["ai_mode"] = "custom";
			Config.CONFIG.data["ai_base_url"] = server.BaseUrl;
			Config.CONFIG.data["ai_api_key"] = key;
			Config.CONFIG.data["ai_model"] = model;
			Config.CONFIG.data["ai_max_tokens"] = 512L;
		}

		public void Dispose()
		{
			try
			{
				Directory.Delete(Home, recursive: true);
			}
			catch (Exception)
			{
			}
			Utils.SetRoot(_prevRoot);
			Config.Reset();
			Store.StoreFileOverride = _prevStore;
			Store.SessionsDir = _prevSessions;
			AiPresets.StoreFileOverride = _prevPresets;
			AiPresets.Reset();
		}
	}

	private sealed class FakeHost : IPluginHostApiHost
	{
		public readonly Dictionary<string, PluginManifest> Manifests = new(StringComparer.Ordinal);
		public readonly List<(string Plugin, string Level, string Text)> Logs = new();
		public readonly List<(string Topic, object Data, List<string> Plugins)> Emitted = new();
		public readonly List<(string Topic, object Data)> Published = new();

		public FakeHost(PluginDirs dirs)
		{
			Dirs = dirs;
		}

		public PluginDirs Dirs { get; }

		public PluginManifest RequireManifest(string plugin)
		{
			if (plugin == null || !Manifests.TryGetValue(plugin, out PluginManifest m))
			{
				throw new PluginRpcException("unknown_plugin", "未知插件：" + plugin);
			}
			return m;
		}

		public void RequirePermission(PluginManifest m, string permission)
		{
			if (!m.Permissions.Contains(permission))
			{
				throw PluginRpcException.Denied(m.Id, permission);
			}
		}

		public bool IsRunning(string plugin) => true;

		public string StateOf(string plugin) => "running";

		public void SubscribeTopic(string plugin, string topic) { }

		public void UnsubscribeTopic(string plugin, string topic) { }

		public void EmitToPlugins(string topic, object data, IList<string> plugins) => Emitted.Add((topic, data, plugins.ToList()));

		public void PublishEvent(string topic, object data) => Published.Add((topic, data));

		public PyDict ReloadPlugin(string plugin) => PyDict.Of("ok", true);

		public void LogPlugin(string plugin, string level, string text) => Logs.Add((plugin, level, text));

		public Func<PyDict, CancellationToken, object> CreateToolExecutor(string plugin) => (prm, ct) => null!;

		public Func<PyDict, CancellationToken, object> CreateHookHandler(string plugin, string hook) => (data, ct) => null!;
	}

	private sealed class RecordingUi : IPluginUiBackend
	{
		public readonly List<(string Plugin, string ChatId, string View)> OpenedChats = new();
		public readonly List<(string Plugin, PyDict Payload)> Confirms = new();
		public bool ConfirmAnswer = true;

		public void Toast(string plugin, string text, string kind) { }

		public bool Confirm(string plugin, PyDict payload)
		{
			Confirms.Add((plugin, payload));
			return ConfirmAnswer;
		}

		public string Prompt(string plugin, PyDict payload) => "";

		public void OpenExternal(string plugin, string url) { }

		public void OpenPage(string plugin, string page) { }

		public void OpenChat(string plugin, string chatId, string view) => OpenedChats.Add((plugin, chatId, view));
	}

	/// <summary>本地假 OpenAI 兼容服务：/v1/models + /v1/chat/completions（真 SSE、可延迟、可 abort）。</summary>
	private sealed class FakeOpenAi : IDisposable
	{
		private readonly HttpListener _listener = new HttpListener();
		private readonly CancellationTokenSource _cts = new CancellationTokenSource();
		private readonly Task _loop;

		public readonly int Port;
		public readonly List<string> RequestBodies = new();
		public List<string> Chunks = new List<string> { "你", "好" };

		/// <summary>非空时直接按这些 SSE data 行发送（用来造 tool_calls 等特殊形状）。</summary>
		public List<string>? RawChunks;
		public int DelayMs = 0;
		public int Status = 200;
		public string ErrorBody = "";
		public bool HoldAfterFirst;
		public volatile bool Aborted;
		public readonly ManualResetEventSlim FirstChunkSent = new ManualResetEventSlim(false);

		public FakeOpenAi()
		{
			TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
			probe.Start();
			Port = ((IPEndPoint)probe.LocalEndpoint).Port;
			probe.Stop();
			_listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
			_listener.Start();
			_loop = Task.Run(LoopAsync);
		}

		public string BaseUrl => "http://127.0.0.1:" + Port + "/v1";

		private async Task LoopAsync()
		{
			while (!_cts.IsCancellationRequested)
			{
				HttpListenerContext ctx;
				try
				{
					ctx = await _listener.GetContextAsync().ConfigureAwait(false);
				}
				catch (Exception)
				{
					return;
				}
				_ = Task.Run(() => Handle(ctx));
			}
		}

		private void Handle(HttpListenerContext ctx)
		{
			try
			{
				string path = ctx.Request.Url?.AbsolutePath ?? "";
				using StreamReader reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
				string body = reader.ReadToEnd();
				lock (RequestBodies)
				{
					RequestBodies.Add(body);
				}
				if (Status != 200)
				{
					WriteJson(ctx, Status, ErrorBody.Length > 0 ? ErrorBody : "{\"error\":{\"message\":\"upstream boom\"}}");
					return;
				}
				if (path.EndsWith("/models", StringComparison.Ordinal))
				{
					WriteJson(ctx, 200, "{\"data\":[{\"id\":\"fake-a\"},{\"id\":\"fake-b\"}]}");
					return;
				}
				ctx.Response.StatusCode = 200;
				ctx.Response.ContentType = "text/event-stream";
				ctx.Response.SendChunked = true;
				ctx.Response.KeepAlive = false;
				Stream output = ctx.Response.OutputStream;
				bool first = true;
				foreach (string chunk in RawChunks ?? Chunks.Select(c => PyJson.Dumps(PyDict.Of("choices", Py.L(PyDict.Of("delta", PyDict.Of("content", c)))))).ToList())
				{
					WriteSse(output, "data: " + chunk);
					if (first)
					{
						first = false;
						FirstChunkSent.Set();
					}
					if (DelayMs > 0)
					{
						Thread.Sleep(DelayMs);
					}
					if (HoldAfterFirst)
					{
						for (int i = 0; i < 100 && !_cts.IsCancellationRequested; i++)
						{
							Thread.Sleep(100);
							WriteSse(output, ": keepalive");
						}
					}
				}
				WriteSse(output, "data: " + PyJson.Dumps(PyDict.Of("choices", Py.L(PyDict.Of("delta", new PyDict(), "finish_reason", "stop")))));
				WriteSse(output, "data: [DONE]");
				ctx.Response.Close();
			}
			catch (Exception)
			{
				Aborted = true;
				try
				{
					ctx.Response.Abort();
				}
				catch (Exception)
				{
				}
			}
		}

		private static void WriteSse(Stream s, string line)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(line + "\n\n");
			s.Write(bytes, 0, bytes.Length);
			s.Flush();
		}

		private static void WriteJson(HttpListenerContext ctx, int status, string json)
		{
			byte[] bytes = Encoding.UTF8.GetBytes(json);
			ctx.Response.StatusCode = status;
			ctx.Response.ContentType = "application/json";
			ctx.Response.ContentLength64 = bytes.Length;
			ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
			ctx.Response.Close();
		}

		public void Dispose()
		{
			_cts.Cancel();
			try
			{
				_listener.Stop();
				_listener.Close();
			}
			catch (Exception)
			{
			}
			try
			{
				_loop.Wait(2000);
			}
			catch (Exception)
			{
			}
		}
	}

	private static string CodeOf(Func<object> f)
	{
		try
		{
			f();
			return "";
		}
		catch (PluginRpcException ex)
		{
			return Py.S(ex.Code);
		}
	}

	private static bool WaitUntil(Func<bool> cond, int timeoutMs = 8000)
	{
		DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		while (DateTime.UtcNow < deadline)
		{
			try
			{
				if (cond())
				{
					return true;
				}
			}
			catch (Exception)
			{
			}
			Thread.Sleep(40);
		}
		return cond();
	}

	private static List<PyDict> EventsOf(PluginHostApi api, string chatId, long from = 0)
	{
		PyDict r = (PyDict)api.Handle("test-plugin", "ai.chats.events", PyDict.Of("chatId", chatId, "from", from))!;
		return Py.ListOr(r.Get("events")).OfType<PyDict>().ToList();
	}

	// ───────────────────────────── llm.providers / llm.models ─────────────────────────────

	[Fact]
	public void ProvidersExposeNoSecrets()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi();
		env.Configure(server, "cfg-model", "super-secret-key-abcdef");

		List<object> rows = Py.ListOr(env.Api.Handle("test-plugin", "llm.providers", new PyDict()));
		Assert.Single(rows);
		PyDict row = (PyDict)rows[0];
		Assert.Equal("tipcl", Py.S(row.Get("id")));
		Assert.Equal("custom", Py.S(row.Get("mode")));
		Assert.Equal("cfg-model", Py.S(row.Get("model")));
		Assert.True(Py.Truthy(row.Get("hasKey")));
		Assert.Equal(server.BaseUrl, Py.S(row.Get("baseUrl")));
		Assert.DoesNotContain("super-secret-key-abcdef", PyJson.Dumps(row, null, ensureAscii: false));
		Assert.Null(row.Get("apiKey"));
		Assert.Null(row.Get("ai_api_key"));

		// builtin：不暴露内部网关地址，但仍如实说「有内置令牌」
		Config.CONFIG.data["ai_mode"] = "builtin";
		Config.CONFIG.data["ai_base_url"] = "";
		PyDict builtin = (PyDict)Py.ListOr(env.Api.Handle("test-plugin", "llm.providers", new PyDict()))[0];
		Assert.Equal("builtin", Py.S(builtin.Get("mode")));
		Assert.Equal("", Py.S(builtin.Get("baseUrl")));
		Assert.True(Py.Truthy(builtin.Get("hasKey")));
		Assert.DoesNotContain("super-secret-key-abcdef", PyJson.Dumps(builtin, null, ensureAscii: false));
	}

	[Fact]
	public void ProvidersRequirePermission()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.Launcher });
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("test-plugin", "llm.providers", new PyDict())));
	}

	[Fact]
	public void ModelsMergeConfigWithEndpoint()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi();
		env.Configure(server, "cfg-model");
		Config.CONFIG.data["ai_fallback_model"] = "cfg-fallback";

		List<object> rows = Py.ListOr(env.Api.Handle("test-plugin", "llm.models", PyDict.Of("provider", "tipcl")));
		List<string> ids = rows.OfType<PyDict>().Select(x => Py.S(x.Get("id"))).ToList();
		Assert.Equal(new[] { "cfg-model", "cfg-fallback", "fake-a", "fake-b" }, ids);
		Assert.All(rows.OfType<PyDict>(), x => Assert.Equal(Py.S(x.Get("id")), Py.S(x.Get("name"))));
	}

	[Fact]
	public void ModelsFallBackToConfigWhenEndpointFails()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi { Status = 500, ErrorBody = "{\"error\":{\"message\":\"boom\"}}" };
		env.Configure(server, "cfg-model");

		List<object> rows = Py.ListOr(env.Api.Handle("test-plugin", "llm.models", new PyDict()));
		Assert.Equal("cfg-model", Py.S(((PyDict)rows[0]).Get("id")));

		Config.CONFIG.data["ai_model"] = "";
		Assert.Equal("llm_error", CodeOf(() => env.Api.Handle("test-plugin", "llm.models", new PyDict())));
	}

	[Fact]
	public void ModelsRejectUnknownProviderAndPermission()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		Assert.Equal("llm_error", CodeOf(() => env.Api.Handle("test-plugin", "llm.models", PyDict.Of("provider", "openai"))));
		env.Install("no-perm", new[] { PluginPermissions.Launcher });
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("no-perm", "llm.models", new PyDict())));
	}

	// ───────────────────────────── llm.stream / llm.abort ─────────────────────────────

	[Fact]
	public async Task StreamDeliversRealIncrementalChunks()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi();
		env.Configure(server);
		List<PyDict> chunks = new List<PyDict>();
		PyDict result = await Task.Run(() => (PyDict)env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("requestId", "r1", "messages", Py.L(PyDict.Of("role", "user", "content", "hi"))),
			(name, data) =>
			{
				Assert.Equal("llm.chunk", name);
				Assert.Equal("r1", Py.S(data.Get("requestId")));
				Assert.Equal("test-plugin", Py.S(data.Get("plugin")));
				Assert.NotEqual("", Py.S(((PyDict)data.Get("chunk"))!.Get("type")));
				lock (chunks)
				{
					chunks.Add((PyDict)Py.DeepCopy(data.Get("chunk"))!);
				}
			})!);

		List<PyDict> got;
		lock (chunks)
		{
			got = chunks.ToList();
		}
		List<string> deltas = got.Where(c => Py.S(c.Get("type")) == "text-delta").Select(c => Py.S(c.Get("text"))).ToList();
		Assert.Equal(new[] { "你", "好" }, deltas);
		Assert.Equal("你好", Py.S(result.Get("text")));
		Assert.Equal("stop", Py.S(((PyDict)result.Get("finish"))!.Get("kind")));
		Assert.Single(got.Where(c => Py.S(c.Get("type")) == "finish"));
	}

	[Fact]
	public async Task StreamSeparatesReasoningFromText()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "<think>想一下</think>答案" } };
		env.Configure(server);
		List<PyDict> chunks = new List<PyDict>();
		PyDict result = await Task.Run(() => (PyDict)env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("requestId", "r-reason", "messages", Py.L(PyDict.Of("role", "user", "content", "hi"))),
			(name, data) =>
			{
				lock (chunks)
				{
					chunks.Add((PyDict)Py.DeepCopy(data.Get("chunk"))!);
				}
			})!);
		Assert.Contains(chunks, c => Py.S(c.Get("type")) == "reasoning-delta" && Py.S(c.Get("text")) == "想一下");
		Assert.Contains(chunks, c => Py.S(c.Get("type")) == "text-delta" && Py.S(c.Get("text")) == "答案");
		Assert.Equal("答案", Py.S(result.Get("text")));
		Assert.Equal("想一下", Py.S(result.Get("reasoning")));
	}

	[Fact]
	public async Task AbortStopsTheHttpRequest()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "一" }, HoldAfterFirst = true };
		env.Configure(server);
		List<PyDict> chunks = new List<PyDict>();
		Task<PyDict> run = Task.Run(() => (PyDict)env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("requestId", "r-abort", "messages", Py.L(PyDict.Of("role", "user", "content", "hi"))),
			(name, data) =>
			{
				lock (chunks)
				{
					chunks.Add((PyDict)Py.DeepCopy(data.Get("chunk"))!);
				}
			})!);
		Assert.True(server.FirstChunkSent.Wait(5000), "第一个增量没到");
		env.Api.Handle("test-plugin", "llm.abort", PyDict.Of("requestId", "r-abort"));
		Task done = await Task.WhenAny(run, Task.Delay(8000));
		Assert.Same(run, done);
		PyDict result = await run;
		Assert.Equal("aborted", Py.S(((PyDict)result.Get("finish"))!.Get("kind")));
		Assert.True(WaitUntil(() => server.Aborted, 6000), "abort 后服务端没有看到连接断开");
		Assert.Equal(0, env.Api.Llm.ActiveCount);
	}

	[Fact]
	public async Task StreamDuplicateRequestIdAndBadArgs()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "slow" }, HoldAfterFirst = true };
		env.Configure(server);
		Task<PyDict> first = Task.Run(() => (PyDict)env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("requestId", "dup", "messages", Py.L(PyDict.Of("role", "user", "content", "hi"))))!);
		Assert.True(server.FirstChunkSent.Wait(5000));
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("requestId", "dup", "messages", Py.L(PyDict.Of("role", "user", "content", "hi"))))));
		env.Api.Handle("test-plugin", "llm.abort", PyDict.Of("requestId", "dup"));
		await first;

		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("messages", "not-a-list"))));
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("messages", Py.L(PyDict.Of("role", "user", "content", "hi")), "temperature", "hot"))));
		Assert.Equal("llm_error", CodeOf(() => env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("provider", "nope", "messages", Py.L(PyDict.Of("role", "user", "content", "hi"))))));
	}

	[Fact]
	public async Task StreamErrorDoesNotLeakKey()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		const string key = "super-secret-key-abcdef";
		using FakeOpenAi server = new FakeOpenAi
		{
			Status = 401,
			ErrorBody = "{\"error\":{\"message\":\"bad key " + key + "\"}}",
		};
		env.Configure(server, "fake-a", key);
		PyDict result = await Task.Run(() => (PyDict)env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("messages", Py.L(PyDict.Of("role", "user", "content", "hi"))))!);
		Assert.Equal("error", Py.S(((PyDict)result.Get("finish"))!.Get("kind")));
		string error = Py.S(result.Get("error"));
		Assert.NotEqual("", error);
		Assert.DoesNotContain(key, error);
		Assert.DoesNotContain(key, PyJson.Dumps(result, null, ensureAscii: false));
	}

	[Fact]
	public void StreamRequiresPermission()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions });
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("messages", Py.L(PyDict.Of("role", "user", "content", "hi"))))));
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("test-plugin", "llm.abort", PyDict.Of("requestId", "x"))));
	}

	// ───────────────────────────── credentials ─────────────────────────────

	[Fact]
	public void CredentialsFileBackendIs0600AndLogsStayClean()
	{
		if (OperatingSystem.IsWindows())
		{
			return;
		}
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.Credentials },
			",\"contributes\":{\"credentials\":[{\"name\":\"API_TOKEN\",\"label\":\"令牌\"}]}");
		const string secret = "sk-credential-very-secret";
		// 强制文件后端：显式给空 secret-tool 路径，不依赖机器上有没有装 libsecret
		env.Api.SecretStoreFactory = id => new SecretStore(env.Dirs.PluginSecretsFile(id), id, "");

		env.Api.Handle("test-plugin", "credentials.set", PyDict.Of("name", "API_TOKEN", "value", secret));
		string file = env.Dirs.PluginSecretsFile("test-plugin");
		Assert.True(File.Exists(file));
		Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file) & (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite));
		Assert.False(File.GetUnixFileMode(file).HasFlag(UnixFileMode.GroupRead));
		Assert.False(File.GetUnixFileMode(file).HasFlag(UnixFileMode.OtherRead));

		object resolved = env.Api.Handle("test-plugin", "credentials.resolve", PyDict.Of("name", "API_TOKEN"))!;
		Assert.Equal(secret, Py.S(((PyDict)resolved).Get("value")));

		PyDict status = (PyDict)env.Api.Handle("test-plugin", "credentials.status", new PyDict())!;
		Assert.True(Py.Truthy(((PyDict)status.Get("API_TOKEN"))!.Get("configured")));

		// 日志里不能出现明文；config.json 里也不能
		Assert.DoesNotContain(env.Host.Logs, l => l.Text.Contains(secret, StringComparison.Ordinal));
		string cfg = Path.Combine(env.Home, "config.json");
		if (File.Exists(cfg))
		{
			Assert.DoesNotContain(secret, File.ReadAllText(cfg));
		}

		// 删除
		env.Api.Handle("test-plugin", "credentials.set", PyDict.Of("name", "API_TOKEN", "value", null));
		Assert.Null(env.Api.Handle("test-plugin", "credentials.resolve", PyDict.Of("name", "API_TOKEN")));
		Assert.False(Py.Truthy(((PyDict)((PyDict)env.Api.Handle("test-plugin", "credentials.status", new PyDict())!).Get("API_TOKEN"))!.Get("configured")));
		// 唯一一条删掉后文件也删掉（不留下空文件）
		Assert.False(File.Exists(file));
	}

	[Fact]
	public void CredentialsRejectBadNamesAndPermissions()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.Credentials });
		env.Api.SecretStoreFactory = id => new SecretStore(env.Dirs.PluginSecretsFile(id), id, "");
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "credentials.set", PyDict.Of("name", ""))));
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "credentials.set", PyDict.Of("name", "X", "value", 1L))));
		Assert.Null(env.Api.Handle("test-plugin", "credentials.resolve", PyDict.Of("name", "config:ai_api_key")));
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "credentials.set", PyDict.Of("name", "config:x", "value", "v"))));

		env.Install("no-perm", new[] { PluginPermissions.Launcher });
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("no-perm", "credentials.resolve", PyDict.Of("name", "X"))));
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("no-perm", "credentials.set", PyDict.Of("name", "X", "value", "v"))));
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("no-perm", "credentials.status", new PyDict())));
	}

	[Fact]
	public void CredentialsUpdatedEventIsTargeted()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.Credentials });
		env.Api.SecretStoreFactory = id => new SecretStore(env.Dirs.PluginSecretsFile(id), id, "");
		env.Api.Handle("test-plugin", "credentials.set", PyDict.Of("name", "K", "value", "v"));
		Assert.Contains(env.Host.Emitted, e => e.Topic == "credentials.updated" && e.Plugins.SequenceEqual(new[] { "test-plugin" }) && Py.S(((PyDict)e.Data).Get("name")) == "K");
	}

	[Fact]
	public void SecretStorePrefersLibsecretAndFallsBackToFile()
	{
		string dir = Path.Combine(Path.GetTempPath(), "tipcl-secret-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(dir);
		try
		{
			Dictionary<string, string> keyring = new Dictionary<string, string>(StringComparer.Ordinal);
			SecretToolResult Runner(string path, IReadOnlyList<string> args, string stdin)
			{
				string verb = args[0];
				string name = args[args.Count - 1];
				if (verb == "store")
				{
					keyring[name] = stdin;
					return new SecretToolResult(0, "", "");
				}
				if (verb == "lookup")
				{
					return keyring.TryGetValue(name, out string value) ? new SecretToolResult(0, value + "\n", "") : new SecretToolResult(1, "", "");
				}
				if (verb == "clear")
				{
					keyring.Remove(name);
					return new SecretToolResult(0, "", "");
				}
				return new SecretToolResult(1, "", "");
			}
			string file = Path.Combine(dir, "secrets.json");
			SecretStore store = new SecretStore(file, "p1", "/bin/true", Runner);
			Assert.True(store.UsesLibsecret);
			store.Set("TOKEN", "libsecret-value");
			Assert.Equal("libsecret-value", keyring["TOKEN"]);
			Assert.Equal("libsecret-value", store.Get("TOKEN"));
			// 文件只留名字索引，值不落盘
			Assert.True(File.Exists(file));
			Assert.DoesNotContain("libsecret-value", File.ReadAllText(file));
			Assert.Contains("TOKEN", store.Names());
			if (!OperatingSystem.IsWindows())
			{
				Assert.False(File.GetUnixFileMode(file).HasFlag(UnixFileMode.GroupRead));
				Assert.False(File.GetUnixFileMode(file).HasFlag(UnixFileMode.OtherRead));
			}

			// keyring 写失败 → 退回文件，值不能丢
			SecretStore broken = new SecretStore(Path.Combine(dir, "fallback.json"), "p2", "/bin/true",
				(path, args, stdin) => new SecretToolResult(1, "", "no secret service"));
			Assert.True(broken.UsesLibsecret);
			broken.Set("TOKEN", "fallback-value");
			Assert.Equal("fallback-value", broken.Get("TOKEN"));
			Assert.Contains("fallback-value", File.ReadAllText(Path.Combine(dir, "fallback.json")));
		}
		finally
		{
			try
			{
				Directory.Delete(dir, recursive: true);
			}
			catch (Exception)
			{
			}
		}
	}

	// ───────────────────────────── presets ─────────────────────────────

	[Fact]
	public void PresetsRegisterListUnregisterAndPersist()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiPresets });
		PyDict preset = PyDict.Of("id", "game", "name", "游戏助手", "systemPrompt", "只聊游戏。", "maxRounds", 3L, "view", "game");
		PyDict reg = (PyDict)env.Api.Handle("test-plugin", "presets.register", PyDict.Of("preset", preset))!;
		Assert.Equal("plugin:test-plugin/game", Py.S(reg.Get("id")));

		List<object> list = Py.ListOr(env.Api.Handle("test-plugin", "presets.list", new PyDict()));
		Assert.Contains(list.OfType<PyDict>(), p => Py.S(p.Get("id")) == "plugin:test-plugin/game" && Py.S(p.Get("name")) == "游戏助手");
		Assert.Equal("只聊游戏。", AiPresets.Get("plugin:test-plugin/game")!.SystemPrompt);

		// 持久化：清内存后从 ai_presets.json 读回来；maxRounds 与 -1（用全局设置）都要原样
		PyDict plain = (PyDict)env.Api.Handle("test-plugin", "presets.register", PyDict.Of("preset", PyDict.Of("id", "plain", "name", "P")))!;
		Assert.Equal("plugin:test-plugin/plain", Py.S(plain.Get("id")));
		AiPresets.Reset();
		AiPreset reloaded = AiPresets.Get("plugin:test-plugin/game")!;
		Assert.Equal(3L, reloaded.MaxRounds);
		Assert.Equal(-1L, AiPresets.Get("plugin:test-plugin/plain")!.MaxRounds);

		env.Api.Handle("test-plugin", "presets.unregister", PyDict.Of("id", "game"));
		Assert.Null(AiPresets.Get("plugin:test-plugin/game"));
	}

	[Fact]
	public void PresetsValidateAndRequirePermission()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiPresets });
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "presets.register", PyDict.Of("preset", PyDict.Of("name", "无 id")))));
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "presets.register", PyDict.Of("preset", PyDict.Of("id", "bad/id")))));
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "presets.register", PyDict.Of("preset", PyDict.Of("id", "x", "systemPromptFile", "../escape.txt")))));
		env.Install("no-perm", new[] { PluginPermissions.AiLlm });
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("no-perm", "presets.register", PyDict.Of("preset", PyDict.Of("id", "x")))));
	}

	[Fact]
	public void PresetAffectsSystemPrompt()
	{
		AiPreset append = AiPreset.FromDict("p", PyDict.Of("id", "a", "systemPrompt", "EXTRA-RULE"));
		string prompt = AiData.SystemPrompt(append);
		Assert.Contains(AiData.SYSTEM_PROMPT.Replace("__LANG_RULE__", "用用户的语言回答:用户说中文就用中文,说英文就用英文。"), prompt);
		Assert.EndsWith("EXTRA-RULE", prompt);

		AiPreset replace = AiPreset.FromDict("p", PyDict.Of("id", "r", "systemPrompt", "ONLY-THIS", "replaceSystemPrompt", true));
		Assert.Equal("ONLY-THIS", AiData.SystemPrompt(replace));
		Assert.Equal(AiData.SystemPrompt(), AiData.SystemPrompt((AiPreset?)null));
	}


	[Fact]
	public async Task StreamEmitsToolCallsInWindowsShape()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		using FakeOpenAi server = new FakeOpenAi();
		PyDict call1 = PyDict.Of("index", 0L, "id", "call_1", "function", PyDict.Of("name", "echo", "arguments", "{\"a\":"));
		PyDict call2 = PyDict.Of("index", 0L, "function", PyDict.Of("arguments", "1}"));
		PyDict delta1 = PyDict.Of("delta", PyDict.Of("tool_calls", Py.L(call1)));
		PyDict delta2 = PyDict.Of("delta", PyDict.Of("tool_calls", Py.L(call2)));
		PyDict delta3 = PyDict.Of("delta", new PyDict(), "finish_reason", "tool_calls");
		server.RawChunks = new List<string>
		{
			PyJson.Dumps(PyDict.Of("choices", Py.L(delta1))),
			PyJson.Dumps(PyDict.Of("choices", Py.L(delta2))),
			PyJson.Dumps(PyDict.Of("choices", Py.L(delta3))),
		};
		env.Configure(server);
		List<PyDict> chunks = new List<PyDict>();
		PyDict result = await Task.Run(() => (PyDict)env.Api.Handle("test-plugin", "llm.stream",
			PyDict.Of("requestId", "r-tool", "messages", Py.L(PyDict.Of("role", "user", "content", "hi")),
				"tools", Py.L(PyDict.Of("name", "echo", "description", "echo", "parameters", PyDict.Of("type", "object")))),
			(name, data) =>
			{
				lock (chunks)
				{
					chunks.Add((PyDict)Py.DeepCopy(data.Get("chunk"))!);
				}
			})!);
		PyDict call = chunks.Single(c => Py.S(c.Get("type")) == "tool-call");
		Assert.Equal("call_1", Py.S(call.Get("id")));
		Assert.Equal("echo", Py.S(call.Get("name")));
		Assert.Equal(1L, Py.Int(((PyDict)call.Get("args"))!.Get("a")));
		Assert.Equal("tool-calls", Py.S(((PyDict)result.Get("finish"))!.Get("kind")));
		Assert.Single(Py.ListOr(result.Get("toolCalls")));
	}

	[Fact]
	public void PresetDrivesTheAgentSystemPrompt()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions, PluginPermissions.AiPresets });
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "ok" } };
		env.Configure(server);
		env.Api.Handle("test-plugin", "presets.register", PyDict.Of("preset", PyDict.Of(
			"id", "only", "systemPrompt", "ONLY-PRESET-PROMPT", "replaceSystemPrompt", true)));
		string chatId = Py.S(((PyDict)env.Api.Handle("test-plugin", "ai.chats.create",
			PyDict.Of("preset", "only", "open", false)))!.Get("chatId"));
		env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", chatId, "text", "hello"));
		Assert.True(WaitUntil(() => EventsOf(env.Api, chatId).Any(e => Py.S(e.Get("type")) == "turn/end"), 15000));
		string[] bodies;
		lock (server.RequestBodies)
		{
			bodies = server.RequestBodies.ToArray();
		}
		bool sawPreset = bodies.Any(b =>
		{
			try
			{
				PyDict d = Py.D(PyJson.Loads(b));
				return Py.ListOr(d.Get("messages")).OfType<PyDict>().Any(m => Py.S(m.Get("role")) == "system" && Py.S(m.Get("content")).Contains("ONLY-PRESET-PROMPT", StringComparison.Ordinal));
			}
			catch (Exception)
			{
				return false;
			}
		});
		Assert.True(sawPreset, "发出去的 system 消息里没有预设提示词");
	}

	[Fact]
	public void PresetFiltersPluginToolsButKeepsBuiltins()
	{
		static PyDict Schema(string name) => PyDict.Of("type", "function", "function", PyDict.Of("name", name));
		AiPreset p = AiPreset.FromDict("plug", PyDict.Of(
			"id", "tools",
			"tools", PyDict.Of("include", Py.L("wanted"), "exclude", Py.L("banned*"), "builtin", true)));
		List<object> all = Py.L(Schema("get_launcher_state"), Schema("wanted"), Schema("other_plugin"), Schema("banned_thing")).Cast<object>().ToList();
		foreach (string name in new[] { "wanted", "other_plugin", "banned_thing" })
		{
			PluginTools.Register(new PluginToolEntry { Plugin = "plug", Name = name });
		}
		try
		{
			// 不传 pluginTools：FilterTools 自己从注册表识别插件工具（AiAgent 走的就是这条）
			List<string> kept = AiPresets.FilterTools(p, all).OfType<PyDict>().Select(x => Tools.SchemaName(x)).ToList();
			Assert.Contains("get_launcher_state", kept);   // builtin:true → 内置工具全保留
			Assert.Contains("wanted", kept);               // 白名单命中的插件工具
			Assert.DoesNotContain("other_plugin", kept);   // 没进白名单的插件工具
			Assert.DoesNotContain("banned_thing", kept);   // 黑名单优先

			AiPreset noBuiltin = AiPreset.FromDict("plug", PyDict.Of("id", "n", "tools", PyDict.Of("include", Py.L("wanted"), "builtin", false)));
			List<string> only = AiPresets.FilterTools(noBuiltin, all).OfType<PyDict>().Select(x => Tools.SchemaName(x)).ToList();
			Assert.Equal(new[] { "wanted" }, only);
		}
		finally
		{
			PluginTools.UnregisterPlugin("plug");
		}
	}

	// ───────────────────────────── ai.chats ─────────────────────────────

	[Fact]
	public void ChatsShareTheUiStoreAndList()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions, PluginPermissions.Ui });
		PyDict before = Store.Load();
		string activeBefore = Py.S(before.Get("active_id"));

		PyDict created = (PyDict)env.Api.Handle("test-plugin", "ai.chats.create",
			PyDict.Of("title", "插件对话", "open", false))!;
		string chatId = Py.S(created.Get("chatId"));
		Assert.NotEqual("", chatId);

		PyDict shared = Store.Load();
		Assert.NotNull(Store.GetChat(shared, chatId));
		Assert.Equal(activeBefore, Py.S(shared.Get("active_id"))); // open=false 不抢当前对话

		List<object> list = Py.ListOr(env.Api.Handle("test-plugin", "ai.chats.list", new PyDict()));
		PyDict row = list.OfType<PyDict>().First(c => Py.S(c.Get("chatId")) == chatId);
		Assert.Equal("插件对话", Py.S(row.Get("title")));
		Assert.False(Py.Truthy(row.Get("running")));

		PyDict state = (PyDict)env.Api.Handle("test-plugin", "ai.chats.state", PyDict.Of("chatId", chatId))!;
		Assert.False(Py.Truthy(state.Get("running")));
		Assert.Equal(0L, Py.Int(state.Get("seq")));
		PyDict events = (PyDict)env.Api.Handle("test-plugin", "ai.chats.events", PyDict.Of("chatId", chatId))!;
		Assert.Equal(0L, Py.Int(events.Get("seq")));
		Assert.Empty(Py.ListOr(events.Get("events")));
	}

	[Fact]
	public void ChatCreateResolvesPluginPresetShortId()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions, PluginPermissions.AiPresets });
		env.Api.Handle("test-plugin", "presets.register", PyDict.Of("preset", PyDict.Of("id", "p1", "name", "P1", "view", "v1")));
		PyDict created = (PyDict)env.Api.Handle("test-plugin", "ai.chats.create", PyDict.Of("preset", "p1", "open", false))!;
		PyDict chat = Store.GetChat(Store.Load(), Py.S(created.Get("chatId")))!;
		Assert.Equal("plugin:test-plugin/p1", Py.S(chat.Get("preset")));
		Assert.Equal("v1", Py.S(chat.Get("view")));
	}

	[Fact]
	public void ChatSendRunsTurnAndWritesSharedHistory()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions, PluginPermissions.Ui });
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "你好", "呀" } };
		env.Configure(server);
		string chatId = Py.S(((PyDict)env.Api.Handle("test-plugin", "ai.chats.create", PyDict.Of("title", "t", "open", false))!).Get("chatId"));

		PyDict sent = (PyDict)env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", chatId, "text", "hello"))!;
		Assert.True(Py.Truthy(sent.Get("ok")));
		Assert.Equal("start", Py.S(sent.Get("mode")));

		Assert.True(WaitUntil(() =>
		{
			PyDict? chat = Store.GetChat(Store.Load(), chatId);
			return chat != null && Py.ListOr(chat.Get("messages")).OfType<PyDict>().Any(m => Py.Eq(m.Get("role"), "assistant") && Py.S(m.Get("content")).Contains("你好呀", StringComparison.Ordinal));
		}, 15000), "助手回复没写回 ai_chats.json");

		List<PyDict> evs = EventsOf(env.Api, chatId);
		List<string> types = evs.Select(e => Py.S(e.Get("type"))).ToList();
		Assert.Contains("turn/start", types);
		Assert.Contains("user/message", types);
		Assert.Contains("assistant/delta", types);
		Assert.Contains("assistant/message", types);
		Assert.Contains("turn/end", types);
		Assert.Equal("stop", Py.S(((PyDict)evs.Last(e => Py.S(e.Get("type")) == "turn/end").Get("data"))!.Get("reason")));
		Assert.True(Py.Int(((PyDict)env.Api.Handle("test-plugin", "ai.chats.state", PyDict.Of("chatId", chatId))!).Get("seq")) > 0);
		Assert.False(Py.Truthy(((PyDict)env.Api.Handle("test-plugin", "ai.chats.state", PyDict.Of("chatId", chatId))!).Get("running")));
	}

	[Fact]
	public void ChatCancelStopsTurn()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions });
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "开头" }, HoldAfterFirst = true };
		env.Configure(server);
		string chatId = Py.S(((PyDict)env.Api.Handle("test-plugin", "ai.chats.create", PyDict.Of("open", false))!).Get("chatId"));
		env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", chatId, "text", "hello"));
		Assert.True(server.FirstChunkSent.Wait(8000), "回合没开始");
		PyDict cancel = (PyDict)env.Api.Handle("test-plugin", "ai.chats.cancel", PyDict.Of("chatId", chatId))!;
		Assert.True(Py.Truthy(cancel.Get("ok")));
		Assert.True(WaitUntil(() =>
		{
			List<PyDict> evs = EventsOf(env.Api, chatId);
			return evs.Any(e => Py.S(e.Get("type")) == "turn/end" && Py.S(((PyDict)e.Get("data"))!.Get("reason")) == "cancelled");
		}, 10000), "取消后没有 turn/end cancelled");
		PyDict again = (PyDict)env.Api.Handle("test-plugin", "ai.chats.cancel", PyDict.Of("chatId", chatId))!;
		Assert.False(Py.Truthy(again.Get("ok")));
	}

	[Fact]
	public void ChatSendValidationAndBusy()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions });
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "x" }, HoldAfterFirst = true };
		env.Configure(server);
		string a = Py.S(((PyDict)env.Api.Handle("test-plugin", "ai.chats.create", PyDict.Of("open", false))!).Get("chatId"));
		string b = Py.S(((PyDict)env.Api.Handle("test-plugin", "ai.chats.create", PyDict.Of("open", false))!).Get("chatId"));

		PyDict empty = (PyDict)env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", a, "text", "   "))!;
		Assert.False(Py.Truthy(empty.Get("ok")));
		Assert.Equal("empty", Py.S(empty.Get("error")));
		PyDict missing = (PyDict)env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", "nope", "text", "hi"))!;
		Assert.Equal("not_found", Py.S(missing.Get("error")));
		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", a, "text", "hi", "mode", "shout"))));

		PyDict start = (PyDict)env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", a, "text", "hi"))!;
		Assert.Equal("start", Py.S(start.Get("mode")));
		Assert.True(server.FirstChunkSent.Wait(8000));
		PyDict busy = (PyDict)env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", b, "text", "hi"))!;
		Assert.False(Py.Truthy(busy.Get("ok")));
		Assert.Equal("busy", Py.S(busy.Get("error")));
		PyDict queued = (PyDict)env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", a, "text", "again", "mode", "queue"))!;
		Assert.Equal("queue", Py.S(queued.Get("mode")));
		PyDict steer = (PyDict)env.Api.Handle("test-plugin", "ai.chats.send", PyDict.Of("chatId", a, "text", "steer", "mode", "steer"))!;
		Assert.Equal("unsupported", Py.S(steer.Get("error")));
		env.Api.Handle("test-plugin", "ai.chats.cancel", PyDict.Of("chatId", a));
	}

	[Fact]
	public void ChatOpenFocusesUiAndChecksPermissions()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiSessions, PluginPermissions.Ui });
		string chatId = Py.S(((PyDict)env.Api.Handle("test-plugin", "ai.chats.create", PyDict.Of("open", false))!).Get("chatId"));
		env.Api.Handle("test-plugin", "ai.chats.open", PyDict.Of("chatId", chatId, "view", "game"));
		Assert.Contains(env.Ui.OpenedChats, x => x.Plugin == "test-plugin" && x.ChatId == chatId && x.View == "game");

		Assert.Equal("invalid_args", CodeOf(() => env.Api.Handle("test-plugin", "ai.chats.open", PyDict.Of("chatId", "nope"))));
		env.Install("no-ui", new[] { PluginPermissions.AiSessions });
		string chat2 = Py.S(((PyDict)env.Api.Handle("no-ui", "ai.chats.create", PyDict.Of("open", false))!).Get("chatId"));
		Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("no-ui", "ai.chats.open", PyDict.Of("chatId", chat2))));
	}

	[Fact]
	public void ChatsRequirePermission()
	{
		using Env env = new Env();
		env.Install("test-plugin", new[] { PluginPermissions.AiLlm });
		foreach (string method in new[] { "ai.chats.create", "ai.chats.list", "ai.chats.events", "ai.chats.send", "ai.chats.cancel", "ai.chats.state" })
		{
			Assert.Equal("permission_denied", CodeOf(() => env.Api.Handle("test-plugin", method, new PyDict())));
		}
	}


	// ───────────────────────────── 真 Node 端到端 ─────────────────────────────

	private const string E2ePlugin = """
		import { writeFileSync } from 'node:fs';
		import { join } from 'node:path';

		export async function apply(ctx) {
		  const marker = join(ctx.paths.data, 'e2e.json');
		  const out = { ok: false };
		  try {
		    const chunks = [];
		    for await (const c of ctx.llm.stream({ messages: [{ role: 'user', content: 'hi' }] })) chunks.push(c);
		    out.streamText = chunks.filter(c => c.type === 'text-delta').map(c => c.text).join('');
		    out.finish = chunks.find(c => c.type === 'finish')?.reason?.kind ?? '';
		    await ctx.credentials.set('TOKEN', 'e2e-secret-value');
		    const got = await ctx.credentials.resolve('TOKEN');
		    out.resolved = got?.value ?? (typeof got === 'string' ? got : '');
		    const chat = await ctx.sessions.create({ title: 'e2e-chat', open: false });
		    out.chatId = chat.chatId;
		    out.sent = await ctx.sessions.send(chat.chatId, 'hello');
		    let turnEnd = null;
		    for (let i = 0; i < 100 && !turnEnd; i++) {
		      const ev = await ctx.sessions.events(chat.chatId, 0);
		      turnEnd = (ev.events ?? []).find(e => e.type === 'turn/end') ?? null;
		      if (!turnEnd) await new Promise(r => setTimeout(r, 50));
		    }
		    out.turnEnd = turnEnd?.data ?? null;
		    out.ok = true;
		  } catch (e) {
		    out.error = String(e?.stack ?? e);
		  }
		  writeFileSync(marker, JSON.stringify(out));
		}
		""";

	[Fact]
	public void EndToEndSamplePluginUsesLlmCredentialsAndChats()
	{
		NodeRuntime.NodeInfo? node = NodeRuntime.Locate(new PluginDirs(Path.GetTempPath()));
		if (node == null || node.Major < NodeRuntime.MinMajor)
		{
			_out.WriteLine("SKIP: 没有 Node " + NodeRuntime.MinMajor + "+，真 Node 用例跳过（CI 允许）");
			return;
		}
		_out.WriteLine("node = " + node.Path + " v" + node.Version);
		using Env env = new Env();
		env.Install("e2e-ai", new[] { PluginPermissions.AiLlm, PluginPermissions.Credentials, PluginPermissions.AiSessions, PluginPermissions.Ui });
		File.WriteAllText(Path.Combine(env.Dirs.PluginDir("e2e-ai"), "main.js"), E2ePlugin);
		using FakeOpenAi server = new FakeOpenAi { Chunks = new List<string> { "e2e", "-ok" } };
		env.Configure(server);

		using TipCL.Core.Plugins.PluginRuntime rt = new TipCL.Core.Plugins.PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "1.0.0");
		rt.Locate = d => node;
		try
		{
			PyDict started = rt.Start("e2e-ai");
			Assert.True(Py.Truthy(started.Get("ok")), "插件没加载： " + Py.S(started.Get("error")));
			string marker = Path.Combine(env.Dirs.DataDir("e2e-ai"), "e2e.json");
			Assert.True(WaitUntil(() => File.Exists(marker), 20000), "sample 插件没有写出 e2e.json");
			PyDict result = Py.D(PyJson.Loads(File.ReadAllText(marker)));
			Assert.True(Py.Truthy(result.Get("ok")), "插件里出错： " + Py.S(result.Get("error")));
			Assert.Equal("e2e-ok", Py.S(result.Get("streamText")));
			Assert.Equal("stop", Py.S(result.Get("finish")));
			Assert.Equal("e2e-secret-value", Py.S(result.Get("resolved")));
			Assert.True(Py.Truthy(((PyDict)result.Get("sent"))!.Get("ok")));
			Assert.Equal("stop", Py.S(((PyDict)result.Get("turnEnd"))!.Get("reason")));
			PyDict? chat = Store.GetChat(Store.Load(), Py.S(result.Get("chatId")));
			Assert.NotNull(chat);
			Assert.Contains(Py.ListOr(chat!.Get("messages")).OfType<PyDict>(), m => Py.S(m.Get("role")) == "assistant" && Py.S(m.Get("content")).Contains("e2e-ok", StringComparison.Ordinal));
		}
		finally
		{
			rt.Stop("e2e-ai");
		}
	}

	// ───────────────────────────── host.hello theme ─────────────────────────────

	[Fact]
	public void HelloCarriesInjectedTheme()
	{
		using Env env = new Env();
		using TipCL.Core.Plugins.PluginRuntime rt = new TipCL.Core.Plugins.PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "9.9.9");
		rt.HelloTheme = () => PyDict.Of("mode", "dark", "colors", PyDict.Of("accent", "#123456"));
		PyDict hello = rt.HelloPayload();
		Assert.Equal("dark", Py.S(((PyDict)hello.Get("theme"))!.Get("mode")));
		Assert.Equal("#123456", Py.S(((PyDict)((PyDict)hello.Get("theme"))!.Get("colors"))!.Get("accent")));
	}

	[Fact]
	public void HelloThemeIsOptional()
	{
		using Env env = new Env();
		using TipCL.Core.Plugins.PluginRuntime rt = new TipCL.Core.Plugins.PluginRuntime(env.Dirs, new PluginStateStore(env.Dirs.StateFile), "9.9.9");
		PyDict hello = rt.HelloPayload();
		Assert.Null(hello.Get("theme")); // 没注入 = 不回主题，宿主用自己的默认值（不假装知道）
	}
}
