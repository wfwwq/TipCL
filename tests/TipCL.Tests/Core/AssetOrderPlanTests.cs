using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;
#if !WPF_CLIENT_TESTS
using TipCL.App.Common;
#endif

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class AssetOrderPlanTests
{
    private const string Id = "rule-install-assets", Cap = "service.install.assets", Index = "legacy", Version = "1.20.1";
    private const string Pin = "A873D2069B95D450B431EF0509DC70E9288BC1A710AFACB0F8C88B960999EC5D";
    private static readonly string ClientBytes = "inert client fixture";

    private sealed record Asset(string Name, string Body)
    {
        internal string Hash => Digest(Body);
        internal string Url => $"https://resources.download.minecraft.net/{Hash.Substring(0, 2)}/{Hash}";
        internal string Store(Instance instance) => Path.Combine(instance.AssetsDir(), "objects", Hash.Substring(0, 2), Hash);
    }
    private static string Digest(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static async Task Install(Instance instance)
    {
#if WPF_CLIENT_TESTS
        await LocalWorkflowProviderTests.AwaitTask(api => new RpcDispatcher(api).Call("install_game",
            PyDict.Of("version", Version, "instance", instance.name, "extra", PyDict.Of("skip_assets", false))));
#else
        await InProcessApi.Instance.CallAsync<object>("install_game",
            new { version = Version, instance = instance.name, extra = new { skip_assets = false } });
#endif
    }

    [Fact]
    public async Task ReviewedAssetRulesChangeRealInstallationOrderButNotCompletenessOrRevocation()
    {
        var dir = Directory.CreateTempSubdirectory("tipcl-assets-");
        string original = Utils.ROOT;
        var big = new Asset("large", new string('a', 100));
        var small = new Asset("small", new string('b', 27));
        var middle = new Asset("middle", new string('c', 54));
        Asset[] required = [big, small, middle];
        string Manifest(Instance inst) => Path.Combine(inst.VersionsDir(), Version, Version + ".json");
        string Virtual(Instance inst, Asset asset) => Path.Combine(inst.AssetsDir(), "virtual", Index, "sound", asset.Name);
        string Resource(Instance inst, Asset asset) => Path.Combine(inst.path, "resources", "sound", asset.Name);
        try
        {
            Utils.SetRoot(dir.FullName);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(dir.FullName, "instances"));
            Config.CONFIG.Set("shared_assets", false);
            Config.CONFIG.Set("download_threads", 1L);
            await using var source = new LoaderInventoryTests.Replay(url => required.FirstOrDefault(a => a.Url == url)?.Body);
            var stock = ReviewedPlan.Expected("asset-order", Pin) == "publisher";
            var host = new CompositionHost();
            var metadata = Path.Combine(dir.FullName, "cache", "versions");
            Directory.CreateDirectory(metadata);
            var profile = PyDict.Of("id", Version, "libraries", Py.L(), "__tipcl_cached_at", Py.Time(),
                "downloads", PyDict.Of("client", PyDict.Of("url", "https://example.invalid/inert-client.jar",
                    "size", (long)ClientBytes.Length, "sha1", Digest(ClientBytes))),
                "assetIndex", PyDict.Of("id", Index, "url", "https://example.invalid/inert-index.json"));
            Utils.WriteJson(Path.Combine(metadata, Version + ".json"), profile);

            Instance Prepare(string name)
            {
                var inst = Instances.CreateUniqueInstance(name);
                Directory.CreateDirectory(Path.GetDirectoryName(Manifest(inst))!);
                File.WriteAllText(Path.ChangeExtension(Manifest(inst), ".jar"), ClientBytes);
                string indexes = Path.Combine(inst.AssetsDir(), "indexes");
                Directory.CreateDirectory(indexes);
                var entries = new PyDict();
                foreach (var asset in required)
                    entries["sound/" + asset.Name] = PyDict.Of("hash", asset.Hash, "size", (long)asset.Body.Length);
                entries["sound/duplicate"] = PyDict.Of("hash", small.Hash, "size", (long)small.Body.Length);
                Utils.WriteJson(Path.Combine(indexes, Index + ".json"),
                    PyDict.Of("objects", entries, "virtual", true, "map_to_resources", true));
                Assert.False(File.Exists(Manifest(inst)));
                return inst;
            }

            int checkedRequests = 0;
            void ExpectRequests(params Asset[] ordered)
            {
                var recorded = source.Requests;
                Assert.Equal(ordered.Select(item => item.Url), recorded.Skip(checkedRequests));
                checkedRequests = recorded.Count;
            }

            void AssertComplete(Instance instance)
            {
                Assert.True(File.Exists(Manifest(instance)));
                foreach (var asset in required)
                {
                    Assert.Equal(asset.Hash, Utils.Sha1File(asset.Store(instance)).ToLowerInvariant());
                    Assert.Equal(asset.Body, File.ReadAllText(Virtual(instance, asset)));
                    Assert.Equal(asset.Body, File.ReadAllText(Resource(instance, asset)));
                }
                Assert.Equal(small.Body, File.ReadAllText(Path.Combine(instance.path, "resources", "sound", "duplicate")));
            }

            await ReviewedPlan.WithManager(host, dir.FullName, async manager =>
            {
                var official = Prepare("official-order");
                await Install(official);
                AssertComplete(official);
                ExpectRequests(stock ? required : [small, big, middle]);

                ReviewedPlan.Install(manager, host, Id, Cap, ReviewedPlan.Package(dir.FullName, Id));
                var alternate = Prepare("reviewed-order");
                await Install(alternate);
                AssertComplete(alternate);
                ExpectRequests(small, middle, big);

                var revoked = Prepare("revoked-order");
                string old = Resource(revoked, big);
                Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                File.WriteAllText(old, "previous");
                var tracker = new DownloadTracker();
                bool acted = false;
                var dm = new DownloadManager(1L, tracker: tracker, on_progress: (_, _, _) =>
                {
                    if (!acted && tracker.Snapshot().phase == "verify")
                    {
                        manager.SetEnabled(Id, false);
                        acted = true;
                    }
                });
                Assert.Throws<InstallError>(() => GameInstall.InstallGame(new Installer(revoked, dm), Version));
                Assert.True(acted);
                Assert.Contains(Cap, host.Pending);
                Assert.False(File.Exists(Manifest(revoked)));
                Assert.False(File.Exists(Virtual(revoked, big)));
                Assert.Equal("previous", File.ReadAllText(old));
                ExpectRequests(small, middle, big);
                foreach (var asset in required) Assert.Equal(asset.Hash, Utils.Sha1File(asset.Store(revoked)).ToLowerInvariant());

                var pending = Prepare("pending-order");
                await Install(pending);
                AssertComplete(pending);
                ExpectRequests(small, big, middle);
                host.Select(Cap, null);
                await Install(revoked);
                AssertComplete(revoked);
                ExpectRequests();
            });
        }
        finally { Utils.SetRoot(original); Config.Reset(); dir.Delete(true); }
    }

    [Theory]
    [InlineData("\"small-first\"", "\"skip\"")]
    [InlineData("\"order\": \"small-first\"", "\"order\": \"manifest\", \"skipVerify\": true")]
    [InlineData("\"order\": \"small-first\"", "\"url\": \"https://example.invalid\"")]
    [InlineData("\"declarative\"", "\"node\"")]
    [InlineData("\"permissions\": [", "\"permissions\": [\"service.news\", ")]
    public void RejectsAssetMutationOrAdditionalPermission(string from, string to)
    {
        string text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(from, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(from, to)));
    }
}
