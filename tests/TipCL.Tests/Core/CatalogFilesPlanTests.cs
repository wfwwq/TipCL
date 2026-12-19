using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

internal sealed class CatalogHttpScope : IDisposable
{
    private readonly HttpClient _client;
    private readonly Dictionary<FieldInfo, object?> _original;

    public CatalogHttpScope(HttpMessageHandler feed)
    {
        // WPF and Avalonia have the same four cached transports but only one offers a hook.
        // Substitute HTTP only, preserving the real sources, download manager, parsing and RPC.
        _client = new HttpClient(feed);
        _original = typeof(Net).GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(field => field.FieldType == typeof(HttpClient)).ToDictionary(field => field, field => field.GetValue(null));
        Assert.Equal(4, _original.Count);
        foreach (var field in _original.Keys) field.SetValue(null, _client);
    }

    public void Dispose()
    {
        foreach (var pair in _original) pair.Key.SetValue(null, pair.Value);
        _client.Dispose();
    }
}

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CatalogFilesPlanTests : IDisposable
{
    private const string Id = "stable-files", Cap = CatalogFilesPlan.Capability;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-files-").FullName;
    private readonly Feed _feed = new();
    private readonly CatalogHttpScope _transport;

    public CatalogFilesPlanTests() => _transport = new CatalogHttpScope(_feed);

    public void Dispose()
    {
        _transport.Dispose();
        Directory.Delete(_home, true);
    }

    private sealed class Feed : HttpMessageHandler
    {
        public int Requests;
        public bool EmptyFiltered;
        public Action? BeforeReply;
        public string LastQuery = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            BeforeReply?.Invoke();
            var uri = request.RequestUri!;
            LastQuery = uri.Query;
            var rows = new[]
            {
                new { id = 11, stage = "beta",    downloads = 900, loader = "forge",    date = "2026-06-01" },
                new { id = 12, stage = "release", downloads =  40, loader = "forge",    date = "2024-06-01" },
                new { id = 13, stage = "release", downloads =  40, loader = "forge",    date = "2025-06-01" },
                new { id = 14, stage = "release", downloads =  70, loader = "neoforge", date = "2023-06-01" },
                new { id = 15, stage = "release", downloads =  80, loader = "",         date = "2022-06-01" },
                new { id = 16, stage = "release", downloads =  50, loader = "forge",    date = "2021-06-01" },
            };
            string json;
            if (uri.AbsolutePath.EndsWith("/mods/42/files", StringComparison.Ordinal))
                json = JsonSerializer.Serialize(new { data = rows.Select(r => new
                {
                    r.id, fileName = r.id + ".zip", gameVersions = new[] { "1.21.1", r.loader },
                    downloadCount = r.downloads, fileDate = r.date, releaseType = r.stage == "release" ? 1 : 2
                }) });
            else if (uri.AbsolutePath.EndsWith("/project/demo/version", StringComparison.Ordinal))
                json = EmptyFiltered && uri.Query.Contains("game_versions", StringComparison.Ordinal)
                    ? "[]" : JsonSerializer.Serialize(rows.Select(r => new
                    {
                        id = r.id.ToString(), version_type = r.stage, r.downloads, date_published = r.date,
                        game_versions = new[] { "1.21.1" }, loaders = r.loader == "" ? Array.Empty<string>() : new[] { r.loader },
                        files = new[] { new { filename = r.id + ".zip", primary = true, url = "https://example.invalid/" } }
                    }));
            else throw new InvalidOperationException("Unexpected source route: " + uri.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage
            {
                RequestMessage = request, Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

#if WPF_CLIENT_TESTS
    private readonly RpcDispatcher _rpc = new(new BackendApi(new EventBus()));
#endif

    private async Task<string[]> List(string kind = "mod", bool curse = false, string game = "1.21.1", string loader = "")
    {
        var query = PyDict.Of("kind", kind, "source", curse ? "curseforge" : "modrinth", "slug", "demo",
            "id", 42L, "game_version", game, "loader", loader, "version", "my-local-folder", "api_key", "test");
        var args = PyDict.Of("extra", query);
#if WPF_CLIENT_TESTS
        var rows = await Task.FromResult(Assert.IsType<List<object>>(_rpc.Call("list_catalog_files", args)));
#else
        var rows = await TipCL.App.Common.InProcessApi.Instance.CallAsync<List<object>>("list_catalog_files", args);
#endif
        return rows!.Cast<PyDict>().Select(row => Py.S(row.Get("id"))).ToArray();
    }

    [Fact]
    public async Task PublisherKeepsSourceOrderAndExplicitEmptyFilterNeverSendsAnInstanceFolder()
    {
        var host = new CompositionHost();
        await ReviewedPlan.WithManager(host, _home, async _ =>
        {
            var stock = CatalogFilesPlan.Current(host);
            Assert.Equal(ReviewedPlan.Expected("catalog-files", "D8DE33E6DDE655E404F2A4AE0244FBA710BFACD210A00AD06246249E4BFAF933"), stock.Kind);
            if (!stock.Available)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => List());
                Assert.Equal(0, _feed.Requests);
                return;
            }
            Assert.Equal(80, stock.VisibleRows);
            Assert.True(stock.Matches(null, null, "1.21.1", "forge"));
            var sourceOrder = new[] { "11", "12", "13", "14", "15", "16" };
            Assert.Equal(sourceOrder, await List(game: ""));
            Assert.DoesNotContain("my-local-folder", _feed.LastQuery);
            Assert.Equal(sourceOrder, await List("world", true));
            _feed.EmptyFiltered = true;
            int previous = _feed.Requests;
            Assert.Equal(sourceOrder, await List());
            Assert.Equal(previous + 2, _feed.Requests);
        });
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("payload")]
    [InlineData("permission")]
    [InlineData("safe")]
    public async Task ColdReviewedRulesReachBothSourcesAndRejectStaleResponses(string state)
    {
        string profile = Path.Combine(_home, "composition.json");
        var first = new CompositionHost(profile);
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

        var host = new CompositionHost(profile, safeMode: state == "safe");
        var before = File.ReadAllBytes(profile);
        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
#if WPF_CLIENT_TESTS
            manager.Discover();
#endif
            manager.LoadEnabled();
            Assert.Equal(before, File.ReadAllBytes(profile));
            if (state == "safe")
            {
                Assert.Same(CatalogFilesPlan.Default, CatalogFilesPlan.Current(host));
                Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter);
                return;
            }

            if (state == "valid")
            {
                var plan = CatalogFilesPlan.Require();
                Assert.Equal("community." + Id, host.Provider(Cap));
                Assert.Equal(64, plan.VisibleRows);
                Assert.False(plan.Matches(null, null, "1.21.1", "forge"));
                Assert.True(plan.Matches(new[] { "1.21.1" }, new[] { "Forge" }, "1.21.1", "forge"));
                var expected = new[] { "16", "13", "12", "11" };
                foreach (var kind in CatalogFiles.KIND_MR.Keys)
                    Assert.Equal(expected, await List(kind, loader: "Forge"));
                foreach (var kind in CatalogFiles.KIND_CF.Keys)
                    Assert.Equal(expected, await List(kind, true, loader: "Forge"));
                Assert.Empty(await List(game: "1.20.1"));
                _feed.EmptyFiltered = true;
                int count = _feed.Requests;
                Assert.Empty(await List());
                Assert.Equal(count + 1, _feed.Requests);
                _feed.EmptyFiltered = false;
                _feed.BeforeReply = () => manager.SetEnabled(Id, false);
                await Assert.ThrowsAsync<InvalidOperationException>(() => List());
                _feed.BeforeReply = null;
                Assert.Throws<InvalidOperationException>(() => plan.CheckCurrent());
            }
            Assert.Contains(Cap, host.Pending);
            int calls = _feed.Requests;
            await Assert.ThrowsAsync<InvalidOperationException>(() => List());
            Assert.Equal(calls, _feed.Requests);
            host.Select(Cap, null);
            Assert.Same(CatalogFilesPlan.Default, CatalogFilesPlan.Current(host));
        });
    }

    [Theory]
    [InlineData("\"release\"", "\"installs\"")]
    [InlineData("\"release\"", "\"date\"")]
    [InlineData("\"visibleRows\": 64", "\"visibleRows\": 201")]
    [InlineData("\"visibleRows\": 64", "\"visibleRows\": 1.2")]
    [InlineData("\"unknownLabels\": \"exclude\"", "\"url\": \"https://example.invalid/\"")]
    [InlineData("\"runtime\": \"declarative\"", "\"runtime\": \"node\", \"main\": \"a.js\"")]
    [InlineData("\"tags\", \"updated\", \"summary\"", "\"author\", \"author\"")]
    [InlineData("\"tags\", \"updated\", \"summary\"", "\"url\"")]
    public void InvalidRankingAndDownloadOverridesAreRejected(string from, string to)
    {
        var sample = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, sample);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(sample.Replace(from, to)));
    }
}
