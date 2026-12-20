using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class MarketIndexCacheTests : IDisposable
{
    private const string A = "https://a.example.invalid/index.json", B = "https://b.example.invalid/index.json";
    private readonly object? _previous = Config.CONFIG.Get(PluginMarket.SettingIndexes);
    private static void Sources(params string[] indexes) =>
        Config.CONFIG.Set(PluginMarket.SettingIndexes, indexes.Cast<object>().ToList());
    public void Dispose()
    {
        if (_previous == null) Config.CONFIG.data.Remove(PluginMarket.SettingIndexes);
        else Config.CONFIG.Set(PluginMarket.SettingIndexes, _previous);
    }

    private static PyDict Index(string version) => PyDict.Of("plugins", new object[] {
        PyDict.Of("id", "sample", "version", version, "download",
            PyDict.Of("url", "https://package.example.invalid/p.zip", "sha256", new string('a', 64))) });

    [Fact]
    public void ReorderingSourcesImmediatelyChangesTheWinningEntry()
    {
        int fetches = 0;
        var market = new PluginMarket { FetchJson = url => { fetches++; return Index(url == A ? "1" : "2"); } };
        Sources(A, B);
        Assert.Equal("1", market.Find("sample").Get("version"));
        Assert.Equal("1", market.Find("sample").Get("version"));
        Assert.Equal(2, fetches);
        Sources(B, A);
        Assert.Equal("2", market.Find("sample").Get("version"));
        Assert.Equal(4, fetches);
    }

    [Fact]
    public void SlowOlderRefreshDoesNotReplaceTheNewSourceOrMislabelItsFailure()
    {
        Sources(A);
        var market = new PluginMarket();
        int fetches = 0;
        market.FetchJson = url =>
        {
            fetches++;
            if (url == B) return Index("2");
            Sources(B);
            Assert.Equal("2", Assert.Single(market.Entries(true)).Get("version"));
            throw new InvalidOperationException("old source offline");
        };

        var older = market.Rows(true);
        Assert.Equal(A, Assert.Single(Py.ListOr(older.Get("indexes"))));
        Assert.Empty(Py.ListOr(older.Get("plugins")));
        var error = Assert.IsType<PyDict>(Assert.Single(Py.ListOr(older.Get("errors"))));
        Assert.Equal(A, error.Get("market"));
        var current = market.Rows(false);
        Assert.Equal(B, Assert.Single(Py.ListOr(current.Get("indexes"))));
        Assert.Equal("2", Assert.IsType<PyDict>(Assert.Single(Py.ListOr(current.Get("plugins")))).Get("version"));
        Assert.Empty(Py.ListOr(current.Get("errors")));
        Assert.Equal(2, fetches);
    }
}
