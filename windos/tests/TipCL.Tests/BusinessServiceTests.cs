using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class BusinessServiceTests
{
    private static IDisposable Scope(CompositionHost host)
    {
        // The net48 host cannot grant IVT to the net8 test assembly (BCL shims).
        var method = typeof(CompositionHost).GetMethod("UseForTests", BindingFlags.NonPublic | BindingFlags.Static);
        return (IDisposable)method!.Invoke(null, new object[] { host })!;
    }

    [Fact]
    public void RebindingRealLegacyCatalogPreservesExplicitChoicesAndRestoresTheDefault()
    {
        using var home = new TestHome();
        var host = new CompositionHost();
        using var scope = Scope(host);
        using var bundle = new DefaultServiceBundle(host);
        // The empty-query branch uses the embedded static pack list and sets
        // _pack_cache only. Do not start BackendApi's unrelated online sign-in warmup.
        var api = (BackendApi)RuntimeHelpers.GetUninitializedObject(typeof(BackendApi));
        string[] Sources(string source) => ((List<object>)api.search_modpacks("", source))
            .Select(row => Py.S(Py.D(row)["source"])).Distinct().OrderBy(x => x).ToArray();
        string[] original = Sources("all");
        Assert.Equal(new[] { "curseforge", "modrinth" }, original);
        host.Select("service.download.search", "tipcl.search.modrinth");
        Assert.Equal(new[] { "modrinth" }, Sources("全部"));
        Assert.Equal(new[] { "curseforge" }, Sources("CurseForge"));
        bundle.Dispose();
        Assert.Equal(original, Sources("all"));
        Assert.Empty(host.Describe());
    }

    [Fact]
    public void CacheOnlyNeverEntersTheNetworkLayerAndClockIsLive()
    {
        using var home = new TestHome();
        var host = new CompositionHost();
        using var scope = Scope(host);
        using var bundle = new DefaultServiceBundle(host);
        string previous = Playtime.FormatDuration(3661L);
        host.Select("service.playtime", "tipcl.playtime.clock");
        Assert.Equal("01:01:01", Playtime.FormatDuration(3661L));
        host.Select("service.playtime", null);
        Assert.Equal(previous, Playtime.FormatDuration(3661L));
        Directory.CreateDirectory(Path.GetDirectoryName(News.CACHE)!);
        Utils.WriteJson(News.CACHE, new List<object> { PyDict.Of("title", "local") });
        byte[] bytes = File.ReadAllBytes(News.CACHE);
        int attempts = 0;
        var cancelled = new DownloadManager(cancel: () => { attempts++; return true; });
        host.Select("service.news", "tipcl.news.cached");
        Assert.Equal("local", Py.D(Assert.Single(News.Fetch(cancelled)))["title"]);
        Assert.Equal(0, attempts);
        host.Select("service.news", null);
        Assert.Equal("local", Py.D(Assert.Single(News.Fetch(cancelled)))["title"]);
        Assert.True(attempts > 0);
        Assert.Equal(bytes, File.ReadAllBytes(News.CACHE));
    }
}
