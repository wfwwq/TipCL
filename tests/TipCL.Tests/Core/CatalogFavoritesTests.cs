using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if WPF_CLIENT_TESTS
using CatalogItem = TipCL.Models.CatalogItem;
#else
using CatalogItem = TipCL.App.Pages.Download.CatalogItem;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CatalogFavoritesTests : IDisposable
{
    private const string Id = "sorted-favorites", Cap = CatalogFavoritesPlan.Capability;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-favorites-").FullName;
    private readonly string _previous = Utils.ROOT;
    private readonly PyDict _original = Config.CONFIG.data.Copy();

    public CatalogFavoritesTests()
    {
        Utils.SetRoot(_home);
        Config.CONFIG.Set("catalog_favorites", new List<object>());
    }

    public void Dispose()
    {
        Utils.SetRoot(_previous);
        Config.CONFIG.data = _original;
        Directory.Delete(_home, true);
    }

#if WPF_CLIENT_TESTS
    private readonly RpcDispatcher _rpc = new(new BackendApi(new EventBus()));
    private Task<List<object>> Call(string method, PyDict args) =>
        Task.FromResult(Assert.IsType<List<object>>(_rpc.Call(method, args)));
#else
    private async Task<List<object>> Call(string method, PyDict args) =>
        Assert.IsType<List<object>>(await TipCL.App.Common.InProcessApi.Instance.CallAsync<List<object>>(method, args));
#endif

    private Task<List<object>> Toggle(string? kind, long id = 42, string source = "curseforge")
    {
        var item = PyDict.Of("name", "demo", "source", source, "slug", "", "id", id);
        if (kind != null) item["kind"] = kind;
        return Call("toggle_favorite", PyDict.Of("item", item));
    }

    [Fact]
    public async Task KindsAndEmptySlugsRemainDistinctAndUntypedEntriesStayUntyped()
    {
        Assert.Equal(ReviewedPlan.Expected("catalog-favorites", "01149D189BB0AFC4CA33D691C39DA0D1A571686132592BDA2FB7D43EEE604825"),
            CatalogFavoritesPlan.Default.Kind);
        if (!CatalogFavoritesPlan.Default.Available)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Toggle("world"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("catalog_favorites", new PyDict()));
            Assert.Empty(Py.ListOr(Config.CONFIG.Get("catalog_favorites")));
            return;
        }
        var older = Assert.IsType<PyDict>(Assert.Single(await Toggle(null)));
        Assert.False(older.ContainsKey("kind"));
        foreach (string kind in CatalogFiles.KIND_CF.Keys) await Toggle(kind);
        var rows = await Toggle("mod", 43);
        Assert.Equal(8, rows.Count);
        Assert.Equal(8, Py.ListOr(Py.D(PyJson.Loads(File.ReadAllText(Config.CONFIG_FILE))).Get("catalog_favorites")).Count);

        var item = ReviewedPlan.ReadDto<CatalogItem>("""{"Kind":"mod","Slug":"","Source":"CurseForge","Id":42}""")!;
        Assert.Equal(("mod", "CURSEFORGE", "42"), item.FavoriteIdentity);
        await Toggle("mod", source: "CurseForge");
        var remaining = (await Call("catalog_favorites", new PyDict())).Cast<PyDict>().ToList();
        Assert.Equal(7, remaining.Count);
        Assert.Single(remaining, r => !r.ContainsKey("kind"));
        Assert.Equal(43L, Assert.Single(remaining, r => r.Get("kind") is "mod").Get("id"));
        Assert.Equal(42L, Assert.Single(remaining, r => r.Get("kind") is "world").Get("id"));
        Assert.Equal(6, (await Toggle(null)).Count);
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("payload")]
    [InlineData("permission")]
    [InlineData("safe")]
    public async Task ColdReviewedViewReordersButNeverDeletesOrRewritesOlderEntries(string state)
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
        var profileBytes = File.ReadAllBytes(profile);
        Config.CONFIG.Set("catalog_favorites", new List<object>
        {
            PyDict.Of("name", "legacy", "source", "curseforge", "id", 1L),
            PyDict.Of("name", "Zeta", "source", "modrinth", "slug", "z", "kind", "mod"),
            PyDict.Of("name", "alpha", "source", "modrinth", "slug", "a", "kind", "mod")
        });
        Config.CONFIG.Save();
        var before = File.ReadAllBytes(Config.CONFIG_FILE);
        static string[] Names(List<object> rows) => rows.Cast<PyDict>().Select(row => Py.S(row["name"])).ToArray();

        await ReviewedPlan.WithManager(host, _home, async manager =>
        {
#if WPF_CLIENT_TESTS
            manager.Discover();
#endif
            manager.LoadEnabled();
            Assert.Equal(profileBytes, File.ReadAllBytes(profile));
            if (state == "safe")
            {
                Assert.Same(CatalogFavoritesPlan.Default, CatalogFavoritesPlan.Current(host));
                Assert.DoesNotContain(host.Describe(), entry => entry.IsAdapter);
                return;
            }

            if (state == "valid")
            {
                Assert.Equal("community." + Id, host.Provider(Cap));
                Assert.Equal(new[] { "alpha", "Zeta", "legacy" }, Names(await Call("catalog_favorites", new PyDict())));
                Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
                Assert.Equal(new[] { "demo", "alpha", "Zeta", "legacy" }, Names(await Toggle("world")));
                Assert.Equal(new[] { "demo", "legacy", "Zeta", "alpha" },
                    Names(Py.ListOr(Config.CONFIG.Get("catalog_favorites"))));
                manager.SetEnabled(Id, false);
            }
            Assert.Contains(Cap, host.Pending);
            var saved = File.ReadAllBytes(Config.CONFIG_FILE);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Toggle("world"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Call("catalog_favorites", new PyDict()));
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
            host.Select(Cap, null);
            Assert.Same(CatalogFavoritesPlan.Default, CatalogFavoritesPlan.Current(host));
            if (CatalogFavoritesPlan.Default.Available)
                Assert.Equal(Names(Py.ListOr(Config.CONFIG.Get("catalog_favorites"))),
                    Names(await Call("catalog_favorites", new PyDict())));
        });
    }

    [Theory]
    [InlineData("\"source\"", "\"id\"")]
    [InlineData("\"source\"", "\"name\"")]
    [InlineData("\"legacy\": \"last\"", "\"legacy\": \"delete\"")]
    [InlineData("\"insert\": \"first\"", "\"path\": \"other\"")]
    [InlineData("\"runtime\": \"declarative\"", "\"runtime\": \"node\", \"main\": \"a.js\"")]
    public void RejectsUnsupportedOrderingAndFileAccess(string from, string to)
    {
        string sample = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, sample);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(sample.Replace(from, to)));
    }

    [Fact]
    public async Task InvalidKindDoesNotTouchTheSavedList()
    {
        Config.CONFIG.Save();
        var before = File.ReadAllBytes(Config.CONFIG_FILE);
        await Assert.ThrowsAsync<ValueError>(() => Toggle("other"));
        Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
    }
}
