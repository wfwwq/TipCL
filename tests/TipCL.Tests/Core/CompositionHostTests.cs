using System.Text.Json;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class CompositionHostTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "tipcl-composition-" + Guid.NewGuid().ToString("N"));
    private string Profile => Path.Combine(_home, "composition.json");
    private const string Cap = "service.news";
    private const string Other = "slot.launch.news";
    private const string Local = "tipcl.news";
    private const string Alternate = "tipcl.news.cached";
    private const string Adapter = "community.reading-desk";

    public CompositionHostTests() => Directory.CreateDirectory(_home);
    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static string Choices(params (string key, string value)[] entries) =>
        JsonSerializer.Serialize(new { schema = 1, layers = new[]
            { new { id = "custom", select = entries.ToDictionary(x => x.key, x => x.value) } } });

    private static void RegisterNews(CompositionHost host)
    {
        host.RegisterDefault<INewsPolicy>(Cap, Local, new NewsPolicy(NewsMode.Official));
        host.Register<INewsPolicy>(Cap, Alternate, new NewsPolicy(NewsMode.CacheOnly), "1.2.3");
    }

    private static IDisposable AddAdapter(CompositionHost host) =>
        host.RegisterAdapter<INewsPolicy>(Cap, Adapter, new NewsPolicy(NewsMode.CacheOnly),
            "1.1.0", Array.Empty<string>(), new[] { Cap });

    [Fact]
    public void OrderedLayersCanBeResetAndReloadedWithoutTouchingPluginOrGameData()
    {
        string legacy = Path.Combine(_home, "plugins.json");
        string world = Path.Combine(_home, "level.dat");
        File.WriteAllText(legacy, "legacy-config");
        File.WriteAllText(world, "world-data");
        var host = new CompositionHost(Profile);
        RegisterNews(host);
        Assert.False(host.HasProfile);
        Assert.Null(host.Resolve<string>(Cap));
        host.ApplyJson("""
            {"schema":1,"layers":[{"id":"default","select":{"service.news":"tipcl.news"}},
                                  {"id":"offline","select":{"service.news":"tipcl.news.cached@1.2.3"}}]}
            """);
        Assert.Equal(NewsMode.CacheOnly, host.Resolve<INewsPolicy>(Cap)!.Mode);
        Assert.Equal("1.2.3", host.Version(Cap));
        var fresh = new CompositionHost(Profile);
        Assert.Equal(new[] { Cap }, fresh.Pending);
        RegisterNews(fresh);
        Assert.Empty(fresh.Pending);
        Assert.Equal(Alternate, fresh.Provider(Cap));
        fresh.Select(Cap, null);
        Assert.Equal(Local, fresh.Provider(Cap));
        host.Reload();
        Assert.Equal(Local, host.Provider(Cap));
        Assert.Equal("legacy-config", File.ReadAllText(legacy));
        Assert.Equal("world-data", File.ReadAllText(world));
        Assert.Empty(Directory.GetFiles(_home, "*.tmp"));
    }

    [Fact]
    public void DisabledOrMissingAdaptersFallBackAndReappearWithoutRewritingTheProfile()
    {
        var host = new CompositionHost(Profile);
        RegisterNews(host);
        var token = AddAdapter(host);
        host.Select(Cap, Adapter + "@1.1.0");
        string bytes = File.ReadAllText(Profile);
        Assert.True(host.Describe().Single(x => x.Selected).IsAdapter);
        host.ValidateAdapter<INewsPolicy>(Cap, Adapter, new NewsPolicy(NewsMode.CacheOnly),
            "1.1.0", Array.Empty<string>(), new[] { Cap });
        Assert.Throws<InvalidOperationException>(() => AddAdapter(host));
        using (host.Acquire(Cap))
        {
            token.Dispose();
            token.Dispose();
            Assert.Equal(Local, host.Provider(Cap));
            Assert.Equal(new[] { Cap }, host.Pending);
        }
        using (host.RegisterAdapter<INewsPolicy>(Cap, Adapter, new NewsPolicy(NewsMode.CacheOnly),
                   "1.2.0", Array.Empty<string>(), new[] { Cap }))
            Assert.Equal(Local, host.Provider(Cap)); // not the pinned version
        using (AddAdapter(host))
        {
            Assert.Equal(Adapter, host.Provider(Cap));
            Assert.Empty(host.Pending);
        }
        Assert.Equal(Local, host.Provider(Cap));
        Assert.Equal(bytes, File.ReadAllText(Profile));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"schema\":2,\"layers\":[]}")]
    [InlineData("{\"schema\":1,\"schema\":1,\"layers\":[]}")]
    [InlineData("{\"schema\":1,\"layers\":[],\"module\":\"App.dll\"}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{\"x\":\"one\",\"x\":\"two\"}}]}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{},\"grants\":[\"system\"]}]}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{}},{\"id\":\"a\",\"select\":{}}]}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{\"service.news\":\"../else.dll\"}}]}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{\"service.news\":\"https://example.org\"}}]}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{\"service.news\":\"unknown\"}}]}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{\"service.news\":\"tipcl.news@*\"}}]}")]
    [InlineData("{\"schema\":1,\"layers\":[{\"id\":\"a\",\"select\":{\"service.news\":\"tipcl.news@9.1.1\"}}]}")]
    public void InvalidOrUnregisteredSelectionsCannotMutateTheActiveGraphOrFile(string json)
    {
        var host = new CompositionHost(Profile);
        RegisterNews(host);
        host.Select(Cap, Alternate);
        long generation = host.Generation;
        string before = File.ReadAllText(Profile);
        var error = Record.Exception(() => host.ApplyJson(json));
        Assert.True(error is InvalidDataException or InvalidOperationException or JsonException);
        Assert.Equal(Alternate, host.Provider(Cap));
        Assert.Equal(generation, host.Generation);
        Assert.Equal(before, File.ReadAllText(Profile));
    }

    [Fact]
    public void SafeModeAndDamagedStartupFileAreReadOnly()
    {
        File.WriteAllText(Profile, Choices((Cap, Alternate)));
        var safe = new CompositionHost(Profile, safeMode: true);
        RegisterNews(safe);
        Assert.Equal(Local, safe.Provider(Cap));
        Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Alternate));
        Assert.Throws<InvalidOperationException>(() => safe.ApplyJson(Choices()));
        Assert.Throws<InvalidOperationException>(() => safe.Reload());
        Assert.Equal(Choices((Cap, Alternate)), File.ReadAllText(Profile));
        foreach (var bad in new[] { "{", new string('x', 128 * 1024 + 1) })
        {
            File.WriteAllText(Profile, bad);
            var repair = new CompositionHost(Profile);
            RegisterNews(repair);
            Assert.True(repair.SafeMode);
            Assert.NotNull(repair.LastError);
            Assert.Equal(Local, repair.Provider(Cap));
            Assert.Throws<InvalidOperationException>(() => repair.Select(Cap, Alternate));
            Assert.Equal(bad, File.ReadAllText(Profile));
        }
    }

    [Fact]
    public void AStaleProcessCannotOverwriteChangesOrDestroyTheLastGoodActivation()
    {
        var first = new CompositionHost(Profile);
        var stale = new CompositionHost(Profile);
        RegisterNews(first);
        RegisterNews(stale);
        first.Select(Cap, Alternate);
        Assert.Throws<IOException>(() => stale.Select(Cap, Local));
        Assert.Equal(Local, stale.Provider(Cap));
        stale.Reload();
        Assert.Equal(Alternate, stale.Provider(Cap));
        File.WriteAllText(Profile, "{");
        Assert.ThrowsAny<JsonException>(() => stale.Reload());
        Assert.Equal(Alternate, stale.Provider(Cap));
        Assert.Equal("{", File.ReadAllText(Profile));
    }

    [Fact]
    public void VersionsCyclesMissingDependenciesAndContractMismatchAreRejectedBeforePublish()
    {
        var host = new CompositionHost(Profile);
        host.RegisterDefault(Cap, Local, "fresh");
        host.RegisterDefault(Other, "tipcl.slot", "card");
        host.Register(Cap, Alternate, "cache", requires: new[] { Other + "@1.0.0" });
        host.Register(Other, "tipcl.card", "compact", requires: new[] { Cap });
        host.Register(Other, "tipcl.card.v2", "v2", requires: new[] { Cap + "@2.0.0" });
        host.Register(Other, "tipcl.card.absent", "absent", requires: new[] { "missing" });
        Assert.Throws<InvalidOperationException>(() => host.Register<object>(Cap, "other", new object()));
        Assert.Throws<InvalidOperationException>(() => host.RegisterDefault(Cap, "second", "two"));
        Assert.Throws<InvalidOperationException>(() => host.Register(Other, "self", "x", requires: new[] { Other }));
        Assert.Throws<InvalidOperationException>(() => host.ApplyJson(Choices((Cap, Alternate), (Other, "tipcl.card"))));
        Assert.Throws<InvalidOperationException>(() => host.Select(Other, "tipcl.card.v2"));
        Assert.Throws<InvalidOperationException>(() => host.Select(Other, "tipcl.card.absent"));
        Assert.Equal("card", host.Resolve<string>(Other));
        Assert.Equal("fresh", host.Resolve<string>(Cap));
        Assert.False(File.Exists(Profile));
        host.RegisterDefault("alpha", "first", "x", requires: new[] { "beta" });
        Assert.Throws<InvalidOperationException>(() => host.RegisterDefault("beta", "second", "y", requires: new[] { "alpha" }));
        Assert.Null(host.Provider("alpha"));
    }

    [Fact]
    public void AStaleStartupCycleDoesNotResetAnUnrelatedBusySelection()
    {
        var json = Choices((Cap, Alternate), ("first", "one.alt"), ("second", "two.alt"));
        File.WriteAllText(Profile, json);
        var host = new CompositionHost(Profile);
        RegisterNews(host);
        using var lease = host.Acquire(Cap);
        host.RegisterDefault("first", "one", "a");
        host.RegisterDefault("second", "two", "b");
        host.Register("first", "one.alt", "x", requires: new[] { "second" });
        host.Register("second", "two.alt", "y", requires: new[] { "first" });
        Assert.Equal("one", host.Provider("first"));
        Assert.Equal("two", host.Provider("second"));
        Assert.Equal(Alternate, host.Provider(Cap));
        Assert.Equal(new[] { "first", "second" }, host.Pending);
        Assert.Equal(json, File.ReadAllText(Profile));
    }

    [Fact]
    public void DeclarationsAreDataOnlyAndRequireAnExactSurfaceGrant()
    {
        var host = new CompositionHost();
        RegisterNews(host);
        var data = new NewsPolicy(NewsMode.CacheOnly);
        var none = Array.Empty<string>();
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<INewsPolicy>(Cap, Adapter, data,
            "1.0.0", none, new[] { "service.*" }));
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<INewsPolicy>(Cap, Adapter,
            new NewsPolicy(NewsMode.Official), "1.0.0", none, new[] { Cap }));
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<IPageProvider>("page.account", Adapter,
            new PagePresentation("X", Array.Empty<PageCard>()), "1.0.0", none, new[] { "page.account" }));
        Assert.Throws<UnauthorizedAccessException>(() => host.RegisterAdapter<IPageProvider>("page.launch", Adapter,
            new ExecutablePage(), "1.0.0", none, new[] { "page.launch" }));
        Assert.Throws<InvalidOperationException>(() => host.RegisterAdapter<INewsPolicy>(Cap, "tipcl.fake", data,
            "1.0.0", none, new[] { Cap }));
        Assert.Throws<InvalidOperationException>(() => host.Register<INewsPolicy>(Cap, Adapter, data));
        Assert.Equal(2, host.Describe().Count);
    }

    private sealed class ExecutablePage : IPageProvider { }
    private sealed class Effect(Action stop) : IDisposable { public void Dispose() => stop(); }

    [Fact]
    public void HeadlessPreflightCanValidateAPageBeforeItsUiHostExistsButCannotMakeItTheDefault()
    {
        File.WriteAllText(Profile, Choices((Other, Adapter)));
        var host = new CompositionHost(Profile);
        var view = new PagePresentation("News", Array.Empty<PageCard>());
        void Configure(CompositionHost.AdapterSet set) =>
            set.Add<IPageProvider>(Other, view, "1.0.0", Array.Empty<string>(), new[] { Other });
        host.ValidateAdapters(Adapter, Configure);
        Assert.Empty(host.Describe());
        using var token = host.ReplaceAdapters(Adapter, Configure);
        Assert.Null(host.Provider(Other));
        Assert.Equal(new[] { Other }, host.Pending);
        Assert.Throws<InvalidOperationException>(() => host.ValidateAdapters(Adapter, set =>
            set.Add<IPageProvider>(Other, view, "1.0.0", new[] { Cap + "@1.0.0" }, new[] { Other })));
        using (host.RegisterDefault<IPageProvider>(Other, "tipcl.slot", new ExecutablePage()))
            Assert.Same(view, host.Resolve<IPageProvider>(Other));
        Assert.Null(host.Provider(Other));
        Assert.Equal(Choices((Other, Adapter)), File.ReadAllText(Profile));
    }

    [Fact]
    public void ReplacementIsAtomicAcrossASingleOwnersSlotsAndOldTokensCannotRevokeTheNewReceipt()
    {
        var host = new CompositionHost(Profile);
        RegisterNews(host);
        host.RegisterDefault<IPageProvider>(Other, "tipcl.slot", new ExecutablePage());
        var grants = new[] { Cap, Other };
        var none = Array.Empty<string>();
        IDisposable Mount(string label) => host.ReplaceAdapters(Adapter, set =>
        {
            set.Add<INewsPolicy>(Cap, new NewsPolicy(NewsMode.CacheOnly), "1.0.0", none, grants);
            set.Add<IPageProvider>(Other, new PagePresentation(label, Array.Empty<PageCard>()), "1.0.0", new[] { Cap }, grants);
        });
        var first = Mount("old");
        using var neighbour = host.RegisterAdapter<INewsPolicy>(Cap, "community.other", new NewsPolicy(NewsMode.CacheOnly), "1.0.0", none, grants);
        host.ApplyJson(Choices((Cap, Adapter), (Other, Adapter)));
        string bytes = File.ReadAllText(Profile);
        long generation = host.Generation;
        var observed = new List<string?>();
        host.Changed += _ => observed.Add(host.Provider(Cap));
        using (host.Acquire(Other))
        {
            Assert.True(host.IsBusy(Other));
            Assert.Throws<InvalidOperationException>(() => Mount("busy"));
        }
        Assert.Throws<InvalidOperationException>(() => host.ReplaceAdapters(Adapter, set =>
        {
            set.Add<INewsPolicy>(Cap, new NewsPolicy(NewsMode.CacheOnly), "1.0.0", none, grants);
            set.Add<INewsPolicy>(Cap, new NewsPolicy(NewsMode.CacheOnly), "1.0.0", none, grants);
        }));
        Assert.Throws<InvalidOperationException>(() => host.ReplaceAdapters(Adapter, set =>
        {
            set.Add<INewsPolicy>(Cap, new NewsPolicy(NewsMode.CacheOnly), "1.0.0", new[] { Other }, grants);
            set.Add<IPageProvider>(Other, new PagePresentation("cycle", Array.Empty<PageCard>()), "1.0.0", new[] { Cap }, grants);
        }));
        Assert.Equal(generation, host.Generation);
        Assert.Empty(observed);
        Assert.Equal("old", Assert.IsType<PagePresentation>(host.Resolve<IPageProvider>(Other)).Title);
        using (Mount("next"))
        {
            first.Dispose();
            Assert.Equal(generation + 1, host.Generation);
            Assert.Equal("next", Assert.IsType<PagePresentation>(host.Resolve<IPageProvider>(Other)).Title);
            Assert.Equal(new[] { Adapter, Adapter }, observed);
        }
        Assert.Equal(Local, host.Provider(Cap));
        Assert.IsType<ExecutablePage>(host.Resolve<IPageProvider>(Other));
        Assert.Contains(host.Describe(), entry => entry.Provider == "community.other");
        Assert.Equal(bytes, File.ReadAllText(Profile));
    }

    [Fact]
    public void EffectsAreReversibleAndRollbackBeforePublishingOrPersisting()
    {
        var host = new CompositionHost(Profile);
        host.RegisterDefault(Cap, Local, "old");
        host.Register(Cap, Alternate, "new");
        host.RegisterDefault(Other, "tipcl.slot", "view", requires: new[] { Cap });
        bool fail = false;
        var trace = new List<string>();
        using var view = host.Bind<string>(Other, x =>
        {
            if (fail) throw new InvalidOperationException("Synthetic render failure.");
            trace.Add("+" + x);
            return new Effect(() => trace.Add("-" + x));
        });
        using var service = host.Bind<string>(Cap, x =>
        {
            trace.Add("+" + x);
            return new Effect(() => trace.Add("-" + x));
        });
        var changes = new List<string>();
        host.Changed += changes.Add;
        trace.Clear();
        fail = true;
        Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Alternate));
        Assert.Equal(new[] { "+new", "-new" }, trace);
        Assert.Equal("old", host.Resolve<string>(Cap));
        Assert.Empty(changes);
        Assert.False(File.Exists(Profile));
        fail = false;
        trace.Clear();
        host.Select(Cap, Alternate);
        Assert.Equal(new[] { "+new", "+view", "-view", "-old" }, trace);
        Assert.Equal(new[] { Cap, Other }, changes);
    }

    [Fact]
    public void BusyDependentBlocksOnlyRelatedChangesAndNestedLeasesAreBalanced()
    {
        var host = new CompositionHost();
        RegisterNews(host);
        host.RegisterDefault(Other, Local, "card", requires: new[] { Cap });
        host.RegisterDefault("page.download", "tipcl.download", "standard");
        host.Register("page.download", "tipcl.compact", "compact");
        using (host.Acquire(Other))
        {
            using (host.Acquire(Other)) Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Alternate));
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Alternate));
            host.Select("page.download", "tipcl.compact");
            Assert.Equal("compact", host.Resolve<string>("page.download"));
        }
        host.Select(Cap, Alternate);
        Assert.Equal(Alternate, host.Provider(Cap));
    }

    [Fact]
    public async Task TestScopesStayOutOfOtherAsyncFlows()
    {
        var one = new CompositionHost();
        var two = new CompositionHost();
        using var scoped = CompositionHost.UseForTests(one);
        await Task.Run(() =>
        {
            using var nested = CompositionHost.UseForTests(two);
            Assert.Same(two, CompositionHost.Current);
        });
        Assert.Same(one, CompositionHost.Current);
    }
}
