using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

// service.download.versions: real get/fetch routes and the AI-mode filtering rule.
[Collection(GlobalStateCollection.Name)]
public sealed class VersionBrowseSwitchTests : IDisposable
{
    private const string Cap = VersionBrowsePlan.Capability;
    private const string Adapter = "community.test.releases";
    private const string Snapshot = "1.20.4-pre1";
    private static readonly string Feed = """
        {"versions":[
          {"id":"1.20.1","type":"release","releaseTime":"2023-01-01","url":"https://example.invalid/alpha"},
          {"id":"1.20.3","type":"release","releaseTime":"2023-03-01","url":"https://example.invalid/beta"},
          {"id":"1.20.4-pre1","type":"snapshot","releaseTime":"2023-04-01","url":"https://example.invalid/snap"},
          {"id":"a1","type":"old_alpha","releaseTime":"2010-07-01","url":"https://example.invalid/archive"},
          {"id":"1.20.2","type":"release","releaseTime":"2023-02-01","url":"https://example.invalid/second"}
        ]}
        """;
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-versions-switch-").FullName;

    public void Dispose() => Directory.Delete(_home, true);

    private string Profile(string provider) =>
        "{\"schema\":1,\"layers\":[{\"id\":\"user\",\"select\":{\"" + Cap + "\":\"" + provider + "\"}}]}";

    private string Manifest => Path.Combine(_home, "cache", "version_manifest.json");

    private void Seed()
    {
        string cache = Path.Combine(_home, "cache");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Manifest, Feed);
        Utils.WriteJson(Path.Combine(cache, "version_manifest.meta"), PyDict.Of("fetched_at", Py.Time()));
        Config.CONFIG.Set("download_source", "official");
    }

    private static async Task<string[]> List(string? method = null, object? args = null)
    {
        var data = await InProcessApi.Instance.CallAsync<PyDict>(method ?? "get_version_list", args);
        return data!.Keys.ToArray();
    }

    private static async Task<string[]> Query(string text, string kind)
    {
        var rows = await InProcessApi.Instance.CallAsync<List<object>>("get_version_list",
            new { query = text, kind });
        return rows!.Select(row => Py.S(Py.D(row).Get("version"))).ToArray();
    }

    private static VersionBrowsePlan ReleasesOnly() =>
        VersionBrowsePlan.Create("rules", new[] { "release" }, "oldest", 2);

    [Fact]
    public async Task AdapterFiltersRealBrowseThenInFlightRefreshKeepsItsSnapshotAndFallbacksAreObservable()
    {
        string previous = Utils.ROOT;
        string profile = Path.Combine(_home, "composition.json");
        var host = new CompositionHost(profile);
        try
        {
            Utils.SetRoot(_home);
            Config.Reset();
            Seed();
            using var scope = CompositionHost.UseForTests(host);
            using var bundle = new DefaultServiceBundle(host);
            await using var replay = new LoaderInventoryTests.Replay(_ => Feed);

            // A/B: the default route lists every publisher channel; the reviewed adapter filters it.
            Assert.Equal("tipcl.download.versions", host.Provider(Cap));
            Assert.Equal(new[] { Snapshot, "1.20.3", "1.20.2", "1.20.1", "a1" }, await List());
            using var adapter = host.RegisterAdapter<VersionBrowsePlan>(Cap, Adapter, ReleasesOnly(),
                "1.0.0", [], [Cap]);
            host.Select(Cap, Adapter + "@1.0.0");
            Assert.Equal(Adapter, host.Provider(Cap));
            Assert.Equal(new[] { "1.20.1", "1.20.2", "1.20.3" }, await List());

            // F: a forced refresh has no long lease, so the switch is allowed; the request
            // still finishes with the policy snapshot it started under.
            bool switched = false;
            await using (new LoaderInventoryTests.Replay(url =>
                         {
                             if (!switched && url.Contains("version_manifest", StringComparison.Ordinal))
                             {
                                 switched = true;
                                 host.Select(Cap, null);
                             }
                             return Feed;
                         }))
            {
                Assert.Equal(new[] { "1.20.1", "1.20.2", "1.20.3" }, await List("fetch_version_list"));
            }
            Assert.True(switched);
            Assert.Equal("tipcl.download.versions", host.Provider(Cap));

            // The query route reads an empty cache first. A mid-fetch switch must not
            // rewrite that result either, including the adapter's AI limit.
            host.Select(Cap, Adapter + "@1.0.0");
            File.Delete(Manifest);
            File.Delete(Path.ChangeExtension(Manifest, ".meta"));
            bool queried = false;
            await using (new LoaderInventoryTests.Replay(url =>
                         {
                             if (!queried && url.Contains("version_manifest", StringComparison.Ordinal))
                             {
                                 queried = true;
                                 host.Select(Cap, null);
                             }
                             return Feed;
                         }))
            {
                Assert.Equal(new[] { "1.20.1", "1.20.2" }, await Query("1.20", "all"));
            }
            Assert.True(queried);
            Assert.Equal("tipcl.download.versions", host.Provider(Cap));
            File.WriteAllText(Manifest, Feed);
            byte[] cached = SHA256.HashData(File.ReadAllBytes(Manifest));

            // C: clearing the choice restores the publisher projection without rewriting the cache.
            Assert.Equal(new[] { Snapshot, "1.20.3", "1.20.2", "1.20.1", "a1" }, await List());
            Assert.Equal(cached, SHA256.HashData(File.ReadAllBytes(Manifest)));

            // E: a selected provider that disappears falls back to the source-ordered
            // rescue listing and keeps serving without crashing.
            host.Select(Cap, Adapter + "@1.0.0");
            adapter.Dispose();
            Assert.Contains(Cap, host.Pending);
            Assert.Equal("source", VersionBrowsePlan.Current(host).Kind);
            Assert.Equal(new[] { "1.20.1", "1.20.3", Snapshot, "a1", "1.20.2" }, await List());
            Assert.Equal(cached, SHA256.HashData(File.ReadAllBytes(Manifest)));

            // D: safe mode ignores the same saved selection and is read-only.
            string json = Profile(Adapter + "@1.0.0");
            File.WriteAllText(profile, json);
            var safe = new CompositionHost(profile, safeMode: true);
            using var safeScope = CompositionHost.UseForTests(safe);
            using var safeBundle = new DefaultServiceBundle(safe);
            using var registered = safe.RegisterAdapter<VersionBrowsePlan>(Cap, Adapter, ReleasesOnly(),
                "1.0.0", [], [Cap]);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.download.versions", safe.Provider(Cap));
            Assert.NotEqual("rules", VersionBrowsePlan.Current(safe).Kind);
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Adapter + "@1.0.0"));
            Assert.Equal(new[] { Snapshot, "1.20.3", "1.20.2", "1.20.1", "a1" }, await List());
            Assert.Equal(json, File.ReadAllText(profile));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
        }
    }
}
