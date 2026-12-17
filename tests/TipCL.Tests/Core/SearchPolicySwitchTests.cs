using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

// service.download.search: A-F through the real search_mods route and a real
// reviewed adapter, never a stub of DownloadSearchPolicy.
[Collection(GlobalStateCollection.Name)]
public sealed class SearchPolicySwitchTests : IDisposable
{
    private const string Cap = DownloadSearchPolicy.Capability;
    private const string Adapter = "community.test.cf";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-search-switch-").FullName;
    private readonly ConcurrentQueue<string> _seen = new();
    private Exception? _busy;
    private bool _unrelated;

    private HttpResponseMessage Reply(HttpRequestMessage request)
    {
        string path = request.RequestUri!.AbsolutePath;
        bool curse = path.EndsWith("/mods/search", StringComparison.Ordinal);
        _seen.Enqueue(curse ? "curseforge" : "modrinth");
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(curse
                ? """{"data":[{"name":"Curse project","id":12,"slug":"curse-one","authors":[{"name":"Demo"}]}]}"""
                : """{"hits":[{"title":"Modrinth project","slug":"modrinth-one","author":"Demo","categories":[]}]}""",
                Encoding.UTF8, "application/json")
        };
    }

    private async System.Threading.Tasks.Task<(string[] Sources, List<PyDict> Rows)> Search(string source = "")
    {
        _seen.Clear();
        var rows = await InProcessApi.Instance.CallAsync<List<object>>("search_mods", new { query = "Example", source });
        return (_seen.ToArray(), rows!.Select(row => Assert.IsType<PyDict>(row)).ToList());
    }

    private static string Profile(params (string Capability, string Provider)[] entries) =>
        JsonSerializer.Serialize(new { schema = 1, layers = new[]
            { new { id = "user", select = entries.ToDictionary(x => x.Capability, x => x.Provider) } } });

    public void Dispose() => Directory.Delete(_home, true);

    [Fact]
    public async Task ReviewedAdapterChangesRealSearchThenClearingKeepsOtherSettingsAndSafeModeIgnoresIt()
    {
        string previous = Utils.ROOT;
        string profile = Path.Combine(_home, "composition.json");
        string sentinel = Path.Combine(_home, "user-data.txt");
        File.WriteAllText(sentinel, "keep me");
        var host = new CompositionHost(profile);
        try
        {
            Utils.SetRoot(_home);
            Config.Reset();
            using var scope = CompositionHost.UseForTests(host);
            using var bundle = new DefaultServiceBundle(host);
            using var offline = TestNetworkIsolation.Fake(Reply);

            // A: the public route resolves the trusted default and fans out to both approved sources.
            Assert.Equal("tipcl.search", host.Provider(Cap));
            var (sources, rows) = await Search();
            Assert.Equal(new[] { "modrinth", "curseforge" }, sources);
            Assert.Equal(new[] { "Curse project", "Modrinth project" }, rows.Select(r => Py.S(r["name"])).OrderBy(x => x));

            // B: a reviewed adapter is selected and the same route talks only to its source.
            using var adapter = host.RegisterAdapter<IDownloadSearchPolicy>(Cap, Adapter,
                new DownloadSearchPolicy(DownloadSourceChoice.CurseForge), "1.0.0", [], [Cap]);
            host.Select(Cap, Adapter + "@1.0.0");
            Assert.Equal(Adapter, host.Provider(Cap));
            (sources, rows) = await Search();
            Assert.Equal(new[] { "curseforge" }, sources);
            Assert.Equal("Curse project", Py.S(Assert.Single(rows)["name"]));

            // F: an in-flight search holds the lease. The affected switch is refused, an
            // unrelated one is allowed, and the switch succeeds once the search returns.
            bool hooked = false;
            using (TestNetworkIsolation.Fake(request =>
                   {
                       if (!hooked)
                       {
                           hooked = true;
                           try { host.Select(Cap, null); }
                           catch (Exception ex) { _busy = ex; }
                           host.Select("service.news", "tipcl.news.cached");
                           _unrelated = true;
                       }
                       return Reply(request);
                   }))
                await Search();
            Assert.IsType<InvalidOperationException>(_busy);
            Assert.True(_unrelated);
            Assert.Equal(Adapter, host.Provider(Cap));

            // C: revoking the selection restores the default and leaves unrelated choices/data alone.
            host.Select(Cap, null);
            Assert.Equal("tipcl.search", host.Provider(Cap));
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
            Assert.Equal("keep me", File.ReadAllText(sentinel));
            (sources, rows) = await Search();
            Assert.Equal(new[] { "modrinth", "curseforge" }, sources);
            Assert.Equal(2, rows.Count);

            // E: a selected provider that is disabled/uninstalled falls back without crashing.
            host.Select(Cap, Adapter + "@1.0.0");
            adapter.Dispose();
            Assert.Contains(Cap, host.Pending);
            (sources, _) = await Search();
            Assert.Equal(new[] { "modrinth", "curseforge" }, sources);
            Assert.Throws<InvalidOperationException>(() => host.Select(Cap, Adapter + "@9.9.9"));
            Assert.Equal("tipcl.search", host.Provider(Cap));

            // D: safe mode ignores the same saved selection and is read-only.
            string json = Profile((Cap, Adapter + "@1.0.0"));
            File.WriteAllText(profile, json);
            var safe = new CompositionHost(profile, safeMode: true);
            using var safeScope = CompositionHost.UseForTests(safe);
            using var safeBundle = new DefaultServiceBundle(safe);
            using var registered = safe.RegisterAdapter<IDownloadSearchPolicy>(Cap, Adapter,
                new DownloadSearchPolicy(DownloadSourceChoice.CurseForge), "1.0.0", [], [Cap]);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.search", safe.Provider(Cap));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Adapter + "@1.0.0"));
            (sources, _) = await Search();
            Assert.Equal(new[] { "modrinth", "curseforge" }, sources);
            Assert.Equal(json, File.ReadAllText(profile));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
        }
    }
}
