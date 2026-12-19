using System;
using System.Collections.Concurrent;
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
using Xunit;
#if WPF_CLIENT_TESTS
using System.Runtime.CompilerServices;
#else
using System.Collections;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using TipCL.App.Common;
using TipCL.App.Pages.Install;
using TipCL.Tests.App;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class LoaderInventoryTests
{
    internal static async Task<List<PyDict>> Query(string family, string mc = "1.20.1", bool recommend = false)
    {
#if WPF_CLIENT_TESTS
        // list_loader_versions needs no sign-in or account startup services.
        var api = (BackendApi)RuntimeHelpers.GetUninitializedObject(typeof(BackendApi));
        var data = await Task.Run(() => new RpcDispatcher(api).Call("list_loader_versions",
            PyDict.Of("mc_version", mc, "loader", family, "include_recommendation", recommend)));
#else
        var data = await InProcessApi.Instance.CallAsync<object>("list_loader_versions", new { mc_version = mc, loader = family, include_recommendation = recommend });
#endif
        return Assert.IsType<List<object>>(data).Select(o => Assert.IsType<PyDict>(o)).ToList();
    }

#if WPF_CLIENT_TESTS
    internal static Task<PyDict> AiVersions(string loader)
    {
        var api = (BackendApi)RuntimeHelpers.GetUninitializedObject(typeof(BackendApi));
        return Task.Run(() => Assert.IsType<PyDict>(Tools.ExecuteTool(api, "search_versions",
            PyDict.Of("query", "1.20.1", "loader", loader))));
    }
#else
    private sealed class InstalledApi : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
            => InProcessApi.Instance.CallAsync<T>(method, args, ct);
    }

    internal static async Task<PyDict> AiVersions(string loader)
    {
        var call = new ToolCall("choice", "search_versions", PyDict.Of("query", "1.20.1", "loader", loader));
        string text = await new ToolRunner(new InstalledApi()).RunAsync(call);
        return Assert.IsType<PyDict>(PyJson.Loads(text));
    }
#endif

    [Fact]
    public async Task AiVersionToolAdvertisesLoaderSearchAndDistinguishesUnsupportedFromBadInput()
    {
#if WPF_CLIENT_TESTS
        var schemas = Tools.TOOL_SCHEMAS;
#else
        var schemas = Tools.Schemas;
#endif
        var search = Assert.Single(schemas, row => Tools.SchemaName(row) == "search_versions");
        var parameters = Py.D(Py.D(Py.D(search)["function"])["parameters"]);
        Assert.True(Py.D(parameters["properties"]).ContainsKey("loader"));
        Assert.Equal(new[] { "query" }, Py.ListOr(parameters["required"]).Cast<string>());
        await using var source = new Replay(_ => "[]");
#if WPF_CLIENT_TESTS
        await Assert.ThrowsAsync<ValueError>(() => AiVersions("not-forge"));
#else
        Assert.Equal(false, (await AiVersions("not-forge"))["ok"]);
#endif
        Assert.Empty(source.Requests);
        var answer = await AiVersions("Fabric");
        Assert.Equal("unsupported", answer.Get("status"));
        Assert.Equal("fabric", answer.Get("loader"));
        Assert.Null(answer.Get("recommended"));
        Assert.Empty(Py.ListOr(answer.Get("versions")));
        Assert.Single(source.Requests);
    }

    internal static string Maven(params string[] versions) => "<metadata><versioning><versions>" +
        string.Concat(versions.Select(v => $"<version>{v}</version>")) + "</versions></versioning></metadata>";

    [Fact]
    public async Task InvalidQueriesNeverReachTheNetwork()
    {
        await using var source = new Replay(_ => "[]");
        foreach (var family in new[] { "none", "", "无" }) Assert.Empty(await Query(family));
        foreach (var mc in new[] { "", "..", "1/20", "1%2f20", "a?x", "foo\\bar", new string('1', 129) })
            await Assert.ThrowsAsync<InstallError>(() => Query("forge", mc));
        await Assert.ThrowsAsync<InstallError>(() => Query("unknown"));
        Assert.Empty(source.Requests);
    }

    [Theory]
    [InlineData("fabric")]
    [InlineData("quilt")]
    public async Task VersionAndCaseOrderAreExactAndOnlyTrueIsStable(string family)
    {
        await using var source = new Replay(_ => """
            [{"loader":{"version":"0.16+ABC","stable":"true"}},{"loader":{"version":"0.16+ABC"}},
             {"loader":{"version":"0.16+abc","stable":true}},{"loader":{"version":"0.15"}}]
            """);
        var results = await Query(family);
        Assert.Equal(new[] { "0.16+ABC", "0.16+abc", "0.15" }, results.Select(x => x["id"]));
        Assert.Equal(new[] { false, true, false }, results.Select(x => (bool)x["stable"]));
        Assert.All(results, x =>
        {
            Assert.Equal(new[] { "id", "label", "stable" }, x.Keys);
            Assert.Equal(x["id"], x["label"]);
        });
    }

    [Theory]
    [InlineData("fabric", "{}")]
    [InlineData("quilt", "not-json")]
    [InlineData("quilt", "[{}]")]
    [InlineData("fabric", """[{"loader":{"version":"../bad"}}]""")]
    [InlineData("quilt", """[{"loader":{"version":"1"}},{"loader":{"version":"1","stable":true}}]""")]
    [InlineData("optifine", """[{"mcversion":"1.20.2","type":"HD_U","patch":"I6"}]""")]
    [InlineData("optifine", """[{"type":"HD_U","patch":"I6"},{"type":"HD","patch":"U_I6"}]""")]
    [InlineData("liteloader", """{"versions":{"1.20.1":{}}}""")]
    [InlineData("neoforge", "<html>not metadata</html>")]
    [InlineData("neoforge", "<metadata><versioning><versions><version>x")]
    [InlineData("neoforge", "<!DOCTYPE metadata><metadata><versioning><versions/></versioning></metadata>")]
    public async Task InvalidMetadataIsNotAbsence(string family, string body)
    {
        await using var source = new Replay(_ => body);
        var error = await Assert.ThrowsAsync<InstallError>(() => Query(family));
        Assert.Equal("加载器版本列表格式错误", error.Message);
    }

    [Fact]
    public async Task EmptyAndUnreadableSourcesAreDifferent()
    {
        await using var source = new Replay(url => url.Contains("neoforged") ? Maven("47.10.1") : null);
        Assert.Empty(await Query("neoforge"));
        var error = await Assert.ThrowsAsync<InstallError>(() => Query("quilt"));
        Assert.Equal("无法读取加载器版本列表", error.Message);
    }

    [Fact]
    public async Task OptiFineKeepsTupleRatherThanSplittingTheFirstUnderscore()
    {
        await using var source = new Replay(_ => """[{"type":"HD_U","patch":"I6_pre1","mcversion":"1.20.1"}]""");
        var row = Assert.Single(await Query("optifine"));
        Assert.Equal("HD_U_I6_pre1", row["id"]);
        Assert.Equal("HD_U", row["type"]);
        Assert.Equal("I6_pre1", row["patch"]);
        Assert.Equal("HD_U I6_pre1", row["label"]);
    }

    [Fact]
    public async Task LiteLoaderRequiresAnExplicitMatchingMavenBuild()
    {
        await using var source = new Replay(_ => """
            {"versions":{"1.12.2":{"artefacts":{"com.mumfrey:liteloader":{
              "latest":{"version":"1.12.2-SNAPSHOT"},"1.12.2-SNAPSHOT":{},"old":{"version":"1.8.9-SNAPSHOT"}}}}}}
            """);
        var row = Assert.Single(await Query("liteloader", "1.12.2"));
        Assert.Equal("1.12.2-SNAPSHOT", row["id"]);
        Assert.False((bool)row["stable"]);
        Assert.Empty(await Query("liteloader"));
    }

    [Fact]
    public async Task ForgeFallsBackWithinFamilyAndRetainsExactBranch()
    {
        await using var source = new Replay(url => url.Contains("/forge/minecraft/")
            ? """[{"mcversion":"1.20.2","version":"48.1.0"}]"""
            : Maven("1.20.2-48.1.0", "1.20.1-47.2.0", "1.20.1-47.10.0-branch", "1.20.1-47.2.0"));
        var rows = await Query("forge");
        Assert.Equal(new[] { "1.20.1-47.10.0-branch", "1.20.1-47.2.0" }, rows.Select(x => x["id"]));
        Assert.Contains("/forge/minecraft/1.20.1", source.Requests.First());
        Assert.EndsWith("/net/minecraftforge/forge/maven-metadata.xml", source.Requests.Last());
    }

    [Fact]
    public async Task ForgeAdmitsSplitVersionsOnlyWithExplicitMc()
    {
        await using var source = new Replay(_ => """
            [{"version":"47.1.0","mcversion":"1.20.1","branch":"branch"},{"version":"1.20.1-47.1.0-branch"}]
            """);
        Assert.Equal("1.20.1-47.1.0-branch", Assert.Single(await Query("forge"))["id"]);
        Assert.Single(source.Requests);
    }

    [Theory]
    [InlineData("1.20.1", "47.1.2", "47.10.2")]
    [InlineData("1.21", "21.0.2", "21.01.2")]
    [InlineData("26.3", "26.3.0.11-beta", "26.3.1.3")]
    public async Task NeoForgeUsesPrefixBoundariesAndLegacyOnlyIfNeeded(string mc, string match, string other)
    {
        await using var source = new Replay(_ => Maven(mc + "-old", other, match));
        Assert.Equal(match, Assert.Single(await Query("neoforge", mc))["id"]);
        Assert.Equal(new[] { mc + "-old" }, LoaderMeta.FilterNeoforgeVersions(new object[] { mc + "-old", other }, mc));
    }

    [Fact]
    public async Task NeoForgeBridgeWindowDoesNotEraseOlderIds()
    {
        await using var source = new Replay(_ => Maven(Enumerable.Range(1, 81).Select(n => $"47.1.{n}").ToArray()));
        var rows = await Query("neoforge");
        Assert.Equal(80, rows.Count);
        Assert.Equal("47.1.81", rows.First()["id"]);
        Assert.Equal("47.1.2", rows.Last()["id"]);
#if !WPF_CLIENT_TESTS
        var (status, full) = LoaderMeta.Read(new DownloadManager(), "1.20.1", "neoforge");
        Assert.Equal(LoaderMeta.Status.Available, status);
        Assert.Equal("47.1.1", full.Last().Id);
#endif
    }

    [Fact]
    public async Task CancellationStopsBeforeAReadOrTheNextMirror()
    {
        await using var source = new Replay(_ => "[]");
        var cancelled = new DownloadManager(token: new CancellationToken(true));
        Assert.Throws<TaskCancelled>(() => LoaderMeta.ListLoaderVersions(cancelled, "1.20.1", "forge"));
        Assert.Empty(source.Requests);
        var during = new DownloadManager(cancel: () => !source.Calls.IsEmpty);
        Assert.Throws<TaskCancelled>(() => LoaderMeta.ListLoaderVersions(during, "1.20.1", "forge"));
        Assert.Single(source.Requests);
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public async Task NativeCardsDistinguishPendingFailureAndUnsupported()
    {
        await using var source = new Replay(url =>
            url.Contains("/v2/versions/loader/") ? """[{"loader":{"version":"0.15.2","stable":true}}]""" :
            url.Contains("/v3/versions/loader/") ? "[]" : url.Contains("/liteloader/") ? """{"versions":{}}""" : "{}");
        await TestApp.RunAsync(async () =>
        {
            var page = new InstallPage("1.20.1", "正式版", () => { });
            var window = new Window { Content = page, Width = 1000, Height = 680 };
            try
            {
                window.Show();
                Border Card(string name) => page.GetVisualDescendants().OfType<TextBlock>()
                    .First(t => t.Text == name).GetVisualAncestors().OfType<Border>().First(b => b.Cursor != null);
                Assert.False(Card("Fabric").IsEnabled);
                for (int i = 0; i < 200 && !Card("Fabric").IsEnabled; i++) await Task.Delay(25);
                Assert.True(Card("Fabric").IsEnabled);
                Assert.False(Card("Quilt").IsEnabled);
                Assert.False(Card("Forge").IsEnabled);
                Assert.Contains(Card("Quilt").GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "不支持此版本");
                Assert.Contains(Card("Forge").GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "加载失败");
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "加载失败");
            }
            finally { window.Close(); }
        });
    }
    [Fact]
    public Task ClickingActiveLoaderKeepsExplicitVersionAndOptionalApiChoice() => TestApp.RunAsync(() =>
    {
        // Seed parsed rows without mounting the page and starting its metadata requests.
        var page = new InstallPage("1.20.1", "正式版", () => { });
        var pageType = typeof(InstallPage);
        T Field<T>(string name) => Assert.IsAssignableFrom<T>(
            pageType.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page));
        var cards = Field<Border[]>("_cards");
        var rows = Field<Array>("_vers");
        var rowType = pageType.GetNestedType("LoaderRow", BindingFlags.NonPublic)!;
        void Loaded(int index, params string[] versions)
        {
            var entries = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(rowType))!;
            for (int i = 0; i < versions.Length; i++)
                entries.Add(Activator.CreateInstance(rowType, versions[i], i == 0));
            rows.SetValue(entries, index);
            cards[index].IsEnabled = true;
        }
        void Click(int index)
        {
            var card = cards[index];
            card.RaiseEvent(new PointerReleasedEventArgs(card, new Avalonia.Input.Pointer(1, PointerType.Mouse, true),
                card, default, 0, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased),
                KeyModifiers.None, MouseButton.Left));
        }

        Loaded(1, "0.17.0", "0.15.11"); // Fabric
        Loaded(4, "0.26.0"); // Quilt
        var picker = Field<ComboBox>("_loaderVer");
        var api = Field<CheckBox>("_api");
        Click(1);
        Assert.StartsWith("0.17.0", Assert.IsType<string>(picker.SelectedItem));
        Assert.True(api.IsChecked);
        picker.SelectedIndex = 1;
        api.IsChecked = false;
        Assert.Equal("0.15.11", picker.SelectedItem);

        Click(1);
        Assert.Equal(("0.15.11", false), (picker.SelectedItem as string, api.IsChecked == true));

        Click(4);
        Assert.StartsWith("0.26.0", Assert.IsType<string>(picker.SelectedItem));
        Assert.True(api.IsChecked);
        return Task.CompletedTask;
    });
#endif

    [Fact]
    public async Task AutomaticMirrorProbeRunsOnceAndNeverSubstitutesAMissingLock()
    {
        await using var source = new Replay(url => url == Manifest.VERSION_MANIFEST_URL
            ? "{}" : """[{"loader":{"version":"0.17.0","stable":true}}]""");
        Config.CONFIG.Set("download_source", "auto");
        Source.InvalidateProbe();
        try
        {
            var installer = new Installer(new Instance("unused"));
            for (int attempt = 0; attempt < 2; attempt++)
                Assert.ThrowsAny<InstallError>(() => Modpack.InstallLoader(installer, "fabric-loader", "0.15.11", "1.20.1"));
            Assert.Collection(source.Requests,
                url => Assert.Equal(Manifest.VERSION_MANIFEST_URL, url),
                url => Assert.EndsWith("/versions/loader/1.20.1", url),
                url => Assert.EndsWith("/versions/loader/1.20.1", url));
        }
        finally { Source.InvalidateProbe(); }
    }

    // Exercise the real transport and parser, replacing only the remote endpoints.
    internal sealed class Replay : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly string? previous = Environment.GetEnvironmentVariable("TIPCL_HTTP_REPLAY");
        private readonly string previousMode = Source.DownloadMode();
        private readonly Task loop;
        private readonly object previousSegments = Config.CONFIG.Get("download_segments", 4L);
        internal readonly ConcurrentQueue<(string Url, string Range)> Calls = new();
        internal IReadOnlyList<string> Requests => Calls.Select(call => call.Url).ToArray();

        internal Replay(Func<string, string?> respond, Func<string, byte[]?>? binary = null)
        {
            listener.Start();
            // Avoid ordering-dependent speed probes in tests that count exact metadata requests.
            Config.CONFIG.Set("download_source", "official");
            Config.CONFIG.Set("download_segments", 2L);
            Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", "http://" + listener.LocalEndpoint);
            loop = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(stop.Token);
                    using var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII);
                    string url = "", range = "";
                    while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 } line)
                    {
                        const string key = "X-TipCL-Replay-Url:";
                        if (line.StartsWith(key, StringComparison.OrdinalIgnoreCase)) url = line.Substring(key.Length).Trim();
                        if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = line.Substring(6).Trim();
                    }
                    Calls.Enqueue((url, range));
                    byte[]? bytes = binary?.Invoke(url) ?? (respond(url) is string body ? Encoding.UTF8.GetBytes(body) : null);
                    string code = bytes == null ? "404 Not Found" : "200 OK";
                    bytes ??= Encoding.UTF8.GetBytes("unavailable");
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code}\r\nConnection: close\r\nContent-Length: {bytes.Length}\r\n\r\n"));
                    await stream.WriteAsync(bytes);
                }
            });
        }

        public async ValueTask DisposeAsync()
        {
            Config.CONFIG.Set("download_source", previousMode);
            Config.CONFIG.Set("download_segments", previousSegments);
            Environment.SetEnvironmentVariable("TIPCL_HTTP_REPLAY", previous);
            stop.Cancel();
            try { await loop; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            finally { listener.Stop(); stop.Dispose(); }
        }
    }
}
