using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.ExtensionUi;
using TipCL.Presentation;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CatalogSearchPlanTests : IDisposable
{
    private const string Id = "compact-search", Cap = DownloadSearchPolicy.Capability, Query = "qzz0427";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-search-").FullName;
    private readonly Feed _feed = new();
    private readonly CatalogHttpScope _transport;

    public CatalogSearchPlanTests() => _transport = new CatalogHttpScope(_feed);
    public void Dispose()
    {
        _transport.Dispose();
        Directory.Delete(_home, true);
    }

    private sealed class Feed : HttpMessageHandler
    {
        internal readonly List<string> Sources = new();
        internal readonly List<string> Queries = new();
        internal Action? BeforeReply;
        internal string QueryMarker = "";
        internal bool NoModrinth;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (!uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected route: " + uri.AbsolutePath);
            bool cf = uri.AbsolutePath.EndsWith("/mods/search", StringComparison.Ordinal);
            string source = cf ? "curseforge" : "modrinth";
            string query = Uri.UnescapeDataString(uri.Query);
            if (query.Contains(QueryMarker, StringComparison.Ordinal))
            {
                Sources.Add(source);
                Queries.Add(query);
                BeforeReply?.Invoke();
            }
            if (!cf && NoModrinth)
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                    { RequestMessage = request, Content = new StringContent("{}") });
            // Two mirrored projects have the same title. Only one has the same author.
            var rows = Enumerable.Range(1, 10).Select(i => new
            {
                id = i, slug = source + i, downloads = 500 - 2 * i + (cf ? 1 : 0),
                title = i == 1 ? "Mirror" : i == 2 ? "Lookalike" : source + i,
                author = i == 2 ? source : "Demo"
            }).ToList();
            rows.Insert(2, rows[1]);
            var json = cf
                ? JsonSerializer.Serialize(new { data = rows.Select(h => new
                    { h.id, h.slug, name = h.title, authors = new[] { new { name = h.author } }, downloadCount = h.downloads }) })
                : JsonSerializer.Serialize(new { hits = rows.Select(h => new
                    { h.slug, h.title, h.author, h.downloads, categories = Array.Empty<string>() }) });
            return Task.FromResult(new HttpResponseMessage
            {
                RequestMessage = request, Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

#if WPF_CLIENT_TESTS
    private readonly BackendApi _backend = (BackendApi)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(BackendApi));
#else
    private sealed class ApiBackend : ToolRunner.IBackend
    {
        public Task<T?> CallAsync<T>(string method, object? args = null, CancellationToken ct = default)
            => TipCL.App.Common.InProcessApi.Instance.CallAsync<T>(method, args, ct);
    }
#endif

    private async Task<List<PyDict>> Search(string kind = "mod", string source = "全部", bool ai = false, string query = Query)
    {
        _feed.Sources.Clear();
        _feed.Queries.Clear();
        var method = "search_" + kind + "s";
        var args = PyDict.Of("query", query, "source", source);
        if (ai && kind is "shader" or "datapack" or "resourcepack")
        {
            method = "search_content";
            args["kind"] = kind;
        }
        if (!ai) args["extra"] = PyDict.Of("game_version", "", "version", "local-folder-only");
#if WPF_CLIENT_TESTS
        var result = ai ? Tools.ExecuteTool(_backend, method, args) : new RpcDispatcher(_backend).Call(method, args);
        var rows = await Task.FromResult(Assert.IsType<List<object>>(result));
#else
        List<object> rows;
        if (ai)
        {
            var call = new ToolCall("s", method, args);
            var text = await new ToolRunner(new ApiBackend()) { PermissionMode = "default" }.RunAsync(call);
            Assert.Equal(ToolCallStatus.COMPLETED, call.status);
            rows = Assert.IsType<List<object>>(PyJson.Loads(text));
        }
        else
            rows = Assert.IsType<List<object>>(await TipCL.App.Common.InProcessApi.Instance.CallAsync<List<object>>(method, args));
#endif
        return rows.Cast<PyDict>().ToList();
    }

    [Fact]
    public async Task PublisherPreservesSourcesAndReportsTotalFailureInsteadOfReturningNoMatches()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async _ =>
        {
            var defaults = DownloadSearchPolicy.Current(host);
            Assert.Equal(ReviewedPlan.Expected("catalog-search", "129CE5470029B04A43E6D126DCFDEA0EF510AEAB0CE7C0C1EFE5F02E2C19B66C"), defaults.Kind);
            if (!defaults.Available)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => Search());
                Assert.Empty(_feed.Sources);
                return;
            }

            var original = await Search();
            Assert.Equal(new[] { "modrinth", "curseforge" }, _feed.Sources);
            Assert.Equal(2, original.Count(x => x["name"] is "Mirror"));
            Assert.Equal(2, original.Count(x => x["name"] is "Lookalike"));
            Assert.DoesNotContain(_feed.Queries, q => q.Contains("local-folder-only"));
            _feed.NoModrinth = true;
            var partial = await Search();
            Assert.NotEmpty(partial);
            Assert.All(partial, row => Assert.Equal("curseforge", row["source"]));
            await Assert.ThrowsAsync<ModError>(() => Search(source: "Modrinth"));
        });
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("safe")]
    [InlineData("payload")]
    [InlineData("permission")]
    public async Task ReviewedRulesReachAllCatalogAndAiRoutesWithoutReceivingQueries(string state)
    {
        string file = Path.Combine(_home, "composition.json");
        var first = new CompositionHost(file);
        await ReviewedPlan.WithManager(first, _home, manager =>
        {
            ReviewedPlan.Install(manager, first, Id, Cap, ReviewedPlan.Package(_home, Id));
            if (state == "payload")
                File.AppendAllText(Path.Combine(new PluginDirs(_home).PluginDir(Id), PluginManifest.FileName), " ");
            if (state == "permission")
#if WPF_CLIENT_TESTS
                manager.State.Update(Id, r => r.GrantedPermissions.Clear());
#else
                manager.StateStore.Update(Id, r => r.GrantedPermissions.Clear());
#endif
            return Task.CompletedTask;
        });
        var before = File.ReadAllBytes(file);
        var host = new CompositionHost(file, safeMode: state == "safe");
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
#if WPF_CLIENT_TESTS
            manager.Discover();
#endif
            manager.LoadEnabled();
            Assert.Equal(before, File.ReadAllBytes(file));
            if (state == "safe")
            {
                Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter);
                Assert.NotEqual("rules", DownloadSearchPolicy.Current(host).Kind);
                return;
            }
            if (state == "valid")
            {
                Assert.Equal("community." + Id, host.Provider(Cap));
                foreach (string kind in CatalogFiles.KIND_CF.Keys)
                foreach (bool ai in new[] { false, true })
                {
                    var results = await Search(kind, ai: ai);
                    Assert.Equal(kind == "world" ? new[] { "curseforge" } : new[] { "curseforge", "modrinth" }, _feed.Sources);
                    Assert.Contains("classId=" + CatalogFiles.KIND_CF[kind], _feed.Queries[0]);
                    Assert.Contains("pageSize=8", _feed.Queries[0]);
                    if (kind != "world")
                    {
                        Assert.Contains("limit=8", _feed.Queries[1]);
                        Assert.Contains("project_type:" + kind, _feed.Queries[1]);
                        Assert.Equal(12, results.Count);
                        Assert.Equal(2, results.Count(r => r["name"] is "Lookalike"));
                    }
                    else Assert.InRange(results.Count, 1, 8);
                    Assert.Single(results, r => r["name"] is "Mirror");
                    Assert.Equal("curseforge", results[0]["source"]);
                    Assert.Equal(results.Count, results.Select(r => r["slug"]).Distinct().Count());
                    Assert.DoesNotContain(_feed.Queries, q => q.Contains("local-folder-only"));
                }
                _feed.BeforeReply = () => manager.SetEnabled(Id, false);
                await Assert.ThrowsAsync<InvalidOperationException>(() => Search());
                Assert.Equal(new[] { "curseforge" }, _feed.Sources);
                _feed.BeforeReply = null;
            }
            Assert.Contains(Cap, host.Pending);
            Assert.NotEqual("rules", DownloadSearchPolicy.Current(host).Kind);
            if (DownloadSearchPolicy.Current(host).Available)
            {
                Assert.NotEmpty(await Search());
                Assert.Equal(new[] { "modrinth", "curseforge" }, _feed.Sources);
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => Search());
                Assert.Empty(_feed.Sources);
            }
        });
    }

#if !WPF_CLIENT_TESTS
    [Fact]
    public async Task DoctorNamesTheBrokenSearchPresetButNotAReviewedOrPendingChoice()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, manager =>
        {
            using var pages = new DesktopPageBundle(host);
            void Check(bool missing, bool pending = false)
            {
                using var output = new StringWriter();
                int code = BundleCommand.Execute(host, [BundleCommand.Flag, "doctor"], output, TextWriter.Null);
                using var report = JsonDocument.Parse(output.ToString());
                bool Lists(string key) => report.RootElement.GetProperty(key).EnumerateArray().Any(x => x.GetString() == Cap);
                Assert.Equal(missing, Lists("missing"));
                Assert.Equal(pending, Lists("pending"));
                if (missing || pending) Assert.Equal(1, code);
            }

            BundleProfiles.Apply(host, "replacement");
            Assert.Equal("tipcl.search.modrinth", host.Provider(Cap));
            Check(!DownloadSearchPolicy.Standard.Available);
            // Check the same failure path on CI without altering a shared output file.
            using var broken = host.Register<IDownloadSearchPolicy>(Cap, "test.search.unavailable",
                new DownloadSearchPolicy("off", DownloadSourceChoice.Auto, false, 0, 0, "", false));
            host.Select(Cap, "test.search.unavailable");
            Check(true);
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
            Assert.Equal("community." + Id, host.Provider(Cap));
            Check(false);
            manager.SetEnabled(Id, false);
            Check(false, pending: true);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public Task NativeCatalogUsesPlanOnFirstSearchForEveryTab() => TipCL.Tests.App.TestApp.RunAsync(async () =>
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id));
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            foreach (var kind in TipCL.App.Pages.Download.CatalogKind.All)
            {
                var page = new TipCL.App.Pages.Download.CatalogPage(kind);
                // Other tabs in the same headless session may still finish their empty initial searches.
                // Count both sources for this tab's query, not another page's background traffic.
                _feed.QueryMarker = Query + kind.Key;
                page.GetType().GetField("_sync", flags)!.SetValue(page, true);
                var input = (Avalonia.Controls.TextBox)page.GetType().GetField("_search", flags)!.GetValue(page)!;
                input.Text = _feed.QueryMarker;
                _feed.Sources.Clear();
                await (Task)page.GetType().GetMethod("SearchAsync", flags)!.Invoke(page, null)!;
                Assert.Equal(kind.Key == "world" ? new[] { "curseforge" } : new[] { "curseforge", "modrinth" }, _feed.Sources);
                var rows = (Avalonia.Controls.StackPanel)page.GetType().GetField("_results", flags)!.GetValue(page)!;
                if (kind.Key == "world") Assert.InRange(rows.Children.Count, 1, 8);
                else Assert.Equal(12, rows.Children.Count);
            }
        });
    });
#endif

    [Fact]
    public async Task SingleSourceNeverFansOutButCannotOverrideUserOrWorld()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
            string package = File.ReadAllText(ReviewedPlan.Sample(Id)).Replace("\"curseforge\",", "");
            ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(_home, Id, package));
            foreach (string kind in CatalogFiles.KIND_CF.Keys)
            {
                string expected = kind == "world" ? "curseforge" : "modrinth";
                Assert.NotEmpty(await Search(kind, ai: true));
                Assert.Equal(new[] { expected }, _feed.Sources);
                Assert.NotEmpty(await Search(kind, "CurseForge"));
                Assert.Equal(new[] { "curseforge" }, _feed.Sources);
            }
            Assert.NotEmpty(await Search("world", "Modrinth"));
            Assert.Equal(new[] { "curseforge" }, _feed.Sources);
#if WPF_CLIENT_TESTS
            var popular = await Search("modpack", "Modrinth", query: "");
            Assert.Empty(_feed.Sources);
            Assert.NotEmpty(popular);
            Assert.All(popular, row => Assert.Equal("modrinth", row["source"]));
#endif
        });
    }

    [Theory]
    [InlineData("\"modrinth\"", "\"https://example.invalid/\"")]
    [InlineData("\"modrinth\"", "\"curseforge\"")]
    [InlineData("\"perSource\": 8", "\"perSource\": 31")]
    [InlineData("\"limit\": 12", "\"limit\": 61")]
    [InlineData("\"downloads\"", "\"unknown\"")]
    [InlineData("\"title-author\"", "\"query\"")]
    [InlineData("\"limit\": 12", "\"policy\": \"modrinth\"")]
    [InlineData("\"runtime\": \"declarative\"", "\"runtime\": \"node\", \"main\": \"a.js\"")]
    public void OnlyBoundedDataRulesAreAccepted(string before, string after)
    {
        string sample = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(before, sample);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(sample.Replace(before, after)));
    }
}
