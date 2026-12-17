using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

// service.install.assets: real asset downloads, ordered by the host-chosen plan.
[Collection(GlobalStateCollection.Name)]
public sealed class AssetOrderSwitchTests : IDisposable
{
    private const string Cap = AssetOrderPlan.Capability;
    private const string Adapter = "community.test.small-first";
    private const string Version = "1.20.1";
    private const string Index = "legacy";
    private const string ClientBytes = "inert client fixture";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-assets-switch-").FullName;

    public void Dispose() => Directory.Delete(_home, true);

    private sealed record Asset(string Name, string Body)
    {
        internal string Hash => Digest(Body);
        internal string Url => "https://resources.download.minecraft.net/" + Hash.Substring(0, 2) + "/" + Hash;
        internal string Store(Instance instance) => Path.Combine(instance.AssetsDir(), "objects", Hash.Substring(0, 2), Hash);
    }

    private static string Digest(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string Profile(string provider) =>
        "{\"schema\":1,\"layers\":[{\"id\":\"user\",\"select\":{\"" + Cap + "\":\"" + provider + "\"}}]}";

    private static AssetOrderPlan SmallFirst() => new("rules", "small-first");

    private Instance Prepare(string name, Asset[] required)
    {
        var instance = Instances.CreateUniqueInstance(name);
        string manifest = Path.Combine(instance.VersionsDir(), Version, Version + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(Path.ChangeExtension(manifest, ".jar"), ClientBytes);
        string indexes = Path.Combine(instance.AssetsDir(), "indexes");
        Directory.CreateDirectory(indexes);
        var entries = new PyDict();
        foreach (var asset in required)
            entries["sound/" + asset.Name] = PyDict.Of("hash", asset.Hash, "size", (long)asset.Body.Length);
        Utils.WriteJson(Path.Combine(indexes, Index + ".json"), PyDict.Of("objects", entries));
        return instance;
    }

    private static void Seed(string root)
    {
        string metadata = Path.Combine(root, "cache", "versions");
        Directory.CreateDirectory(metadata);
        var profile = PyDict.Of("id", Version, "libraries", Py.L(), "__tipcl_cached_at", Py.Time(),
            "downloads", PyDict.Of("client", PyDict.Of("url", "https://example.invalid/inert-client.jar",
                "size", (long)ClientBytes.Length, "sha1", Digest(ClientBytes))),
            "assetIndex", PyDict.Of("id", Index, "url", "https://example.invalid/inert-index.json"));
        Utils.WriteJson(Path.Combine(metadata, Version + ".json"), profile);
        Config.CONFIG.Set("instances_dir", Path.Combine(root, "instances"));
        Config.CONFIG.Set("shared_assets", false);
        Config.CONFIG.Set("download_threads", 1L);
        Config.CONFIG.Set("download_source", "official");
    }

    private static void Install(Instance instance, Action<string, long, long>? progress = null) =>
        GameInstall.InstallGame(new Installer(instance, new DownloadManager(1L, on_progress: progress), progress),
            Version, extra0: PyDict.Of("skip_assets", false));

    private static void AssertComplete(Instance instance, Asset[] required) =>
        Assert.All(required, asset => Assert.Equal(asset.Hash,
            Utils.Sha1File(asset.Store(instance)).ToLowerInvariant()));

    [Fact]
    public async Task AdapterChangesRealAssetOrderThenLeaseAndFallbackAndSafeModeAreObservable()
    {
        string previous = Utils.ROOT;
        var big = new Asset("large", new string('a', 100));
        var small = new Asset("small", new string('b', 27));
        var middle = new Asset("middle", new string('c', 54));
        Asset[] required = [big, small, middle];
        string profile = Path.Combine(_home, "composition.json");
        var host = new CompositionHost(profile);
        try
        {
            Utils.SetRoot(_home);
            Config.Reset();
            Seed(_home);
            using var scope = CompositionHost.UseForTests(host);
            using var bundle = new DefaultServiceBundle(host);
            await using var source = new LoaderInventoryTests.Replay(url =>
                required.FirstOrDefault(asset => asset.Url == url)?.Body);
            int seen = 0;
            void Expect(params Asset[] ordered)
            {
                var requests = source.Requests
                    .Where(url => url.StartsWith("https://resources.download.minecraft.net", StringComparison.Ordinal))
                    .ToArray();
                Assert.Equal(ordered.Select(asset => asset.Url), requests.Skip(seen));
                seen = requests.Length;
            }

            // A/B: the publisher order is manifest order; the reviewed adapter reorders the same downloads.
            Assert.Equal("tipcl.install.assets", host.Provider(Cap));
            var official = Prepare("official-order", required);
            Install(official);
            AssertComplete(official, required);
            Expect(big, small, middle);

            using var adapter = host.RegisterAdapter<AssetOrderPlan>(Cap, Adapter, SmallFirst(),
                "1.0.0", [], [Cap]);
            host.Select(Cap, Adapter + "@1.0.0");
            Assert.Equal(Adapter, host.Provider(Cap));

            // F: the install holds the lease; a related switch is refused and an unrelated one is allowed.
            bool leased = false;
            var reviewed = Prepare("reviewed-order", required);
            Install(reviewed, (message, _, _) =>
            {
                if (leased || !message.StartsWith("下载资源文件", StringComparison.Ordinal)) return;
                leased = true;
                Assert.Throws<InvalidOperationException>(() => host.Select(Cap, null));
                host.Select("service.news", "tipcl.news.cached");
            });
            Assert.True(leased);
            AssertComplete(reviewed, required);
            Expect(small, middle, big);

            // C: clearing the choice restores the default and keeps unrelated settings.
            host.Select(Cap, null);
            Assert.Equal("tipcl.install.assets", host.Provider(Cap));
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
            var restored = Prepare("restored-order", required);
            Install(restored);
            AssertComplete(restored, required);
            Expect(big, small, middle);

            // E: a selected provider that disappears falls back to the hash-sorted
            // deterministic order, never crashes and keeps the existing files.
            host.Select(Cap, Adapter + "@1.0.0");
            adapter.Dispose();
            Assert.Contains(Cap, host.Pending);
            Assert.Equal("hash", AssetOrderPlan.Current(host).Kind);
            var pending = Prepare("pending-order", required);
            Install(pending);
            AssertComplete(pending, required);
            Assert.NotEmpty(source.Requests.Skip(seen));

            // D: safe mode ignores the same saved selection and is read-only.
            string json = Profile(Adapter + "@1.0.0");
            File.WriteAllText(profile, json);
            var safe = new CompositionHost(profile, safeMode: true);
            using var safeScope = CompositionHost.UseForTests(safe);
            using var safeBundle = new DefaultServiceBundle(safe);
            using var registered = safe.RegisterAdapter<AssetOrderPlan>(Cap, Adapter, SmallFirst(),
                "1.0.0", [], [Cap]);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.install.assets", safe.Provider(Cap));
            Assert.Equal("publisher", AssetOrderPlan.Current(safe).Kind);
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Adapter + "@1.0.0"));
            seen = source.Requests.Count(url => url.StartsWith("https://resources.download.minecraft.net", StringComparison.Ordinal));
            var safeInstall = Prepare("safe-order", required);
            Install(safeInstall);
            AssertComplete(safeInstall, required);
            Expect(big, small, middle);
            Assert.Equal(json, File.ReadAllText(profile));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
        }
    }
}
