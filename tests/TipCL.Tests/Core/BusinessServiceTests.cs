using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using TipCL.App.Common;
using TipCL.App.Common.Launch;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public sealed class BusinessServiceTests
{
    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    [Fact]
    public async Task ActualCatalogApiNarrowsAutomaticQueriesButPreservesExplicitChoicesAndRevocation()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        const string key = "service.download.search";
        var seen = new ConcurrentQueue<string>();
        using var offline = TestNetworkIsolation.Fake(req =>
        {
            string path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/mods/search", StringComparison.Ordinal))
            {
                seen.Enqueue("curseforge");
                return Json("""{"data":[{"name":"Example B","id":12,"slug":"test-b","authors":[]}]}""");
            }
            if (path.EndsWith("/search", StringComparison.Ordinal))
            {
                seen.Enqueue("modrinth");
                return Json("""{"hits":[{"title":"Example A","slug":"test-a","author":"sample","categories":[]}]}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        async Task<string[]> Search(string source)
        {
            seen.Clear();
            var rows = await InProcessApi.Instance.CallAsync<List<object>>("search_mods",
                new { query = "Example", source });
            return rows!.Select(hit => Py.S(Py.D(hit).Get("source"))).OrderBy(x => x).ToArray();
        }

        Assert.Equal(new[] { "curseforge", "modrinth" }, await Search("全部"));
        host.Select(key, "tipcl.search.modrinth");
        Assert.Equal(new[] { "modrinth" }, await Search("all"));
        Assert.Equal(new[] { "modrinth" }, seen.ToArray());
        Assert.Equal(new[] { "curseforge" }, await Search("CurseForge"));
        Assert.Equal(new[] { "curseforge" }, seen.ToArray());
        using var adapter = host.RegisterAdapter<IDownloadSearchPolicy>(key, "community.test.cf",
            new DownloadSearchPolicy(DownloadSourceChoice.CurseForge), "1.0.0", [], [key]);
        host.Select(key, "community.test.cf");
        Assert.Equal(new[] { "curseforge" }, await Search(""));
        Assert.Equal(new[] { "curseforge" }, seen.ToArray());
        adapter.Dispose();
        Assert.Equal("tipcl.search", host.Provider(key));
        Assert.Equal(new[] { "curseforge", "modrinth" }, await Search("全部"));
        Assert.Contains(key, host.Pending);
    }

    [Fact]
    public void FeedCanRunEntirelyFromCacheThenReturnToOriginalRefresh()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        int calls = 0;
        using var offline = TestNetworkIsolation.Fake(_ =>
        {
            Interlocked.Increment(ref calls);
            return Json("""{"entries":[{"title":"official sample"}]}""");
        });
        string original = News.CachePathOverride;
        var home = Directory.CreateTempSubdirectory("tipcl-service-news-");
        try
        {
            News.CachePathOverride = Path.Combine(home.FullName, "news.json");
            lock (Utils.JsonFileLock(News.CACHE))
            {
                Utils.WriteJson(News.CACHE, new List<object> { PyDict.Of("title", "cache sample") });
                byte[] bytes = File.ReadAllBytes(News.CACHE);
                host.Select("service.news", "tipcl.news.cached");
                Assert.Equal("cache sample", Py.D(Assert.Single(News.Fetch()))["title"]);
                Assert.Equal(0, calls);
                Assert.Equal(bytes, File.ReadAllBytes(News.CACHE));
                host.Select("service.news", null);
                Assert.Equal("official sample", Py.D(Assert.Single(News.Fetch()))["title"]);
                Assert.Equal(1, calls);
                Assert.Equal("official sample", Py.D(Assert.Single(News.LoadCached()))["title"]);
            }
        }
        finally
        {
            News.CachePathOverride = original;
            home.Delete(true);
        }
    }

    private sealed class EmptyVersion(Action observe)
    {
        public override string ToString()
        {
            observe();
            return "";
        }
    }

    [Fact]
    public async Task LeasesRejectAffectedRebindNotUnrelatedChangesAndReleaseOnEarlyReturn()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        const string transfer = "service.download.transfer";
        IEnumerable<DownloadTask> DuringBatch()
        {
            Assert.Throws<InvalidOperationException>(() => host.Select(transfer, "tipcl.download.serial"));
            host.Select("service.news", "tipcl.news.cached");
            yield break;
        }
        new DownloadManager(8L).DownloadAll(DuringBatch());
        Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
        Assert.Equal(5, BusinessServices.TransferPlanner.WorkerCount(8, 5));
        host.Select(transfer, "tipcl.download.serial");
        Assert.Equal(1, BusinessServices.TransferPlanner.WorkerCount(8, 5));

        // Exercise the game lifetime lease without starting Java or bypassing checks.
        using var staged = host.Register("service.launch", "test.launch", LaunchPresentation.Standard);
        bool launchWasBusy = false;
        var noVersion = new EmptyVersion(() =>
        {
            Assert.Throws<InvalidOperationException>(() => host.Select("service.launch", "test.launch"));
            launchWasBusy = true;
        });
        var api = new TipCL.Tests.App.SilentApi();
        await Assert.ThrowsAsync<LaunchError>(() => LaunchCore.RunAsync(
            new TaskProgress("no-game", api), CancellationToken.None, api, PyDict.Of("version", noVersion)));
        Assert.True(launchWasBusy);
        host.Select("service.launch", "test.launch");
        Assert.Equal("test.launch", host.Provider("service.launch"));
        Assert.Equal(new object[] { 1280L, 720L }, LaunchFlow.ResolveResolution(
            PyDict.Of("window_mode", "fullscreen"), 100L, 100L));
    }

    [Fact]
    public void SavePresentationChangesOrderNotFilesAndOrdinaryBackupRestoreCannotBeRebound()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        using var home = new NfTempInstance("services");
        home.Write("saves/A/level.dat", "original-A");
        home.Write("saves/Z/level.dat", "original-Z");
        Directory.SetLastWriteTimeUtc(home.PathOf("saves", "A"), DateTime.UtcNow.AddDays(-1));
        string First() => Py.S(Py.D(Saves.ListSaves(home.Inst)[0])["name"]);
        Assert.Equal("A", First());
        host.Select("service.saves", "tipcl.saves.latest");
        Assert.Equal("Z", First());
        bool busy = false;
        var result = Saves.BackupSave(home.Inst, "A", on_progress: (_, _, _) =>
        {
            Assert.Throws<InvalidOperationException>(() => host.Select("service.saves", null));
            busy = true;
        });
        Assert.True(busy);
        Assert.Single(Saves.ListBackups(home.Inst, "A"));
        Saves.RestoreBackup(home.Inst, result["name"], target_name: "copy");
        Assert.Equal("original-A", File.ReadAllText(home.PathOf("saves", "copy", "level.dat")));
        Assert.Equal("original-A", File.ReadAllText(home.PathOf("saves", "A", "level.dat")));
        host.Select("service.saves", null);
        Assert.Equal("A", First());
    }

    [Fact]
    public async Task DefaultBundleIsReversibleAndMissingProvidersDoNotMutateLegacyState()
    {
        var temp = Directory.CreateTempSubdirectory("tipcl-bundle-");
        string root = Utils.ROOT;
        try
        {
            Utils.SetRoot(temp.FullName);
            Config.Reset();
            string legacy = Config.CONFIG_FILE;
            File.WriteAllText(legacy, """{"default_instance":"original","download_threads":3}""");
            Assert.Equal("original", Config.CONFIG.Get("default_instance"));
            var bytes = File.ReadAllBytes(legacy);
            string path = Path.Combine(temp.FullName, "composition.json");
            var host = new CompositionHost(path);
            using var scope = CompositionHost.UseForTests(host);
            string fallback = Playtime.FormatDuration(3661L);
            using var bundle = new DefaultServiceBundle(host);
            Assert.Equal(41, host.Describe().Count(x => x.IsDefault));
            Assert.Equal("tipcl.market.browse", host.Provider(MarketBrowsePlan.Capability));
            Assert.Same(MarketBrowsePlan.Default, host.Resolve<MarketBrowsePlan>(MarketBrowsePlan.Capability));
            Assert.Equal(fallback, Playtime.FormatDuration(3661L));
            Assert.False(File.Exists(path));
            host.Select("service.playtime", "tipcl.playtime.clock");
            Assert.Equal("01:01:01", await InProcessApi.Instance.CallAsync<string>("format_playtime", new { seconds = 3661 }));
            host.Select("service.instances", "tipcl.instances.sorted");
            Assert.Equal(new object[] { "root", "A", "b", "Z" },
                BusinessServices.Discovery.Names("root", ["Z", "root", "b"], ["A", "Z"]));
            bundle.Dispose();
            bundle.Dispose();
            Assert.Empty(host.Describe());
            Assert.Contains("service.playtime", host.Pending);
            Assert.Equal("3661 秒", Playtime.FormatDuration(3661L));
            using var again = new DefaultServiceBundle(host);
            Assert.Equal("01:01:01", Playtime.FormatDuration(3661L));
            Assert.Equal(bytes, File.ReadAllBytes(legacy));
            var clean = new CompositionHost(path, safeMode: true);
            using var safe = new DefaultServiceBundle(clean);
            Assert.Equal("tipcl.playtime", clean.Provider("service.playtime"));
            Assert.Throws<InvalidOperationException>(() => clean.Select("service.news", "tipcl.news.cached"));
        }
        finally
        {
            Utils.SetRoot(root);
            Config.Reset();
            temp.Delete(true);
        }
    }

    [Fact]
    public void DeniedAdaptersCannotReceiveAccountsSessionsOrTransportData()
    {
        var host = new CompositionHost();
        using var scope = CompositionHost.UseForTests(host);
        using var bundle = new DefaultServiceBundle(host);
        foreach (string capability in new[] { "service.auth.status", "service.ai", "service.saves", "service.launch", "service.download.transfer" })
            Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<INewsPolicy>(
                capability, "community.test.fake", new NewsPolicy(NewsMode.CacheOnly), "1.0.0", [], [capability]));
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<INewsPolicy>(
            "service.news", "community.test.online", new NewsPolicy(NewsMode.Official), "1.0.0", [], ["service.news"]));
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<IDownloadSearchPolicy>(
            "service.download.search", "community.test.unapproved", new DownloadSearchPolicy(DownloadSourceChoice.Modrinth), "1.0.0", [], []));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NewsPolicy((NewsMode)(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DownloadSearchPolicy((DownloadSourceChoice)91));
        var identity = BusinessServices.Identity.Row("sample", "", "demo", "", "", "", "", "", true);
        Assert.Equal("offline", identity["type"]);
        Assert.Equal(9, identity.Count);
        Assert.Equal("model-a", BusinessServices.Models.Model(false, "model-a", "default"));
        Assert.Equal(1000L, BusinessServices.Models.Session("id", "name", "", "", 1L, false, true)["updatedAt"]);
        Assert.True(BusinessServices.Metadata.CacheValid(14400, 1));
        Assert.False(BusinessServices.Metadata.CacheValid(14400, 0));
    }
}
