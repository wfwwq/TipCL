using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

// service.install.loader: real picker rows and real installed version ids.
[Collection(GlobalStateCollection.Name)]
public sealed class LoaderSwitchTests : IDisposable
{
    private const string Cap = LoaderChoicePlan.Capability;
    private const string Adapter = "community.test.loaders";
    private const string Mc = "1.20.1";
    private const string LoaderBytes = "inert loader";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-loader-switch-").FullName;

    public void Dispose() => Directory.Delete(_home, true);

    private static string Profile(string provider) =>
        "{\"schema\":1,\"layers\":[{\"id\":\"user\",\"select\":{\"" + Cap + "\":\"" + provider + "\"}}]}";

    private const string Fabric = """
        [{"loader":{"version":"0.17.0","stable":true}},{"loader":{"version":"0.16.2","stable":true}},
         {"loader":{"version":"0.15.11","stable":true}}]
        """;

    private static string Reply(string url)
    {
        if (!url.EndsWith("/profile/json", StringComparison.Ordinal)) return Fabric;
        string version = url.Split('/')[^3];
        return $$"""
            {"id":"fabric-loader-{{version}}-1.20.1","inheritsFrom":"1.20.1",
             "libraries":[{"name":"net.fabricmc:fabric-loader:{{version}}","size":{{LoaderBytes.Length}}}]}
            """;
    }

    private static LoaderChoicePlan AdmitOnly(string version) =>
        new("rules", new Dictionary<(string, string), LoaderChoicePlan.Rule>
        {
            [("fabric", "")] = new()
            {
                Sources = 1, Preview = int.MaxValue, Recommend = "first", Members = new[] { version }
            }
        });

    private Instance Prepare(string name)
    {
        var instance = new Instance(name);
        instance.Create();
        string parent = Path.Combine(instance.VersionsDir(), Mc, Mc);
        Directory.CreateDirectory(Path.GetDirectoryName(parent)!);
        File.WriteAllText(parent + ".json", """{"id":"1.20.1","libraries":[]}""");
        File.WriteAllText(parent + ".jar", "inert base");
        foreach (string version in new[] { "0.17.0", "0.16.2", "0.15.11" })
        {
            string path = Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath("net.fabricmc:fabric-loader:" + version));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, LoaderBytes);
        }
        return instance;
    }

    private static string Install(Instance instance, Action<string, long, long>? progress = null) =>
        GameInstall.InstallGame(new Installer(instance, new DownloadManager(1L, on_progress: progress), progress),
            Mc, "fabric", extra0: PyDict.Of("skip_assets", true));

    [Fact]
    public async Task AdapterChangesPickerAndInstalledVersionThenLeaseAndFallbacksAreObservable()
    {
        string previous = Utils.ROOT;
        string profile = Path.Combine(_home, "composition.json");
        var host = new CompositionHost(profile);
        try
        {
            Utils.SetRoot(_home);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(_home, "game"));
            Config.CONFIG.Set("shared_libraries", false);
            Config.CONFIG.Set("download_source", "official");
            using var scope = CompositionHost.UseForTests(host);
            using var bundle = new DefaultServiceBundle(host);
            await using var source = new LoaderInventoryTests.Replay(Reply);

            // A/B: the default picker and install use the publisher recommendation.
            Assert.Equal("tipcl.loader.choice", host.Provider(Cap));
            Assert.Equal(new[] { "0.17.0", "0.16.2", "0.15.11" },
                (await LoaderInventoryTests.Query("fabric")).Select(row => row["id"]));
            Assert.Equal("fabric-loader-0.17.0-1.20.1", Install(Prepare("official")));

            using var adapter = host.RegisterAdapter<LoaderChoicePlan>(Cap, Adapter, AdmitOnly("0.15.11"),
                "1.0.0", [], [Cap]);
            host.Select(Cap, Adapter + "@1.0.0");
            Assert.Equal(Adapter, host.Provider(Cap));
            Assert.Equal(new[] { "0.15.11" },
                (await LoaderInventoryTests.Query("fabric")).Select(row => row["id"]));

            // F: the install holds the lease; a related switch is refused, an unrelated one is allowed.
            bool leased = false;
            var instance = Prepare("reviewed");
            Assert.Equal("fabric-loader-0.15.11-1.20.1", Install(instance, (message, _, _) =>
            {
                if (leased || message != "已跳过资源文件校验") return;
                leased = true;
                Assert.Throws<InvalidOperationException>(() => host.Select(Cap, null));
                host.Select("service.news", "tipcl.news.cached");
            }));
            Assert.True(leased);

            // C: clearing the choice restores the publisher plan and keeps unrelated settings.
            host.Select(Cap, null);
            Assert.Equal("tipcl.loader.choice", host.Provider(Cap));
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
            Assert.Equal("fabric-loader-0.17.0-1.20.1", Install(Prepare("restored")));

            // E: a selected provider that disappears degrades closed (loader installs wait
            // for a reviewed choice), never installs another loader and keeps user data.
            host.Select(Cap, Adapter + "@1.0.0");
            adapter.Dispose();
            Assert.Contains(Cap, host.Pending);
            Assert.Equal("pending", LoaderChoicePlan.Current(host).Kind);
            var pending = Prepare("pending");
            Assert.Throws<InstallError>(() => Install(pending));
            Assert.False(File.Exists(Path.Combine(pending.VersionsDir(), "fabric-loader-0.15.11-1.20.1",
                "fabric-loader-0.15.11-1.20.1.json")));
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));

            // D: safe mode ignores the same saved selection and is read-only.
            string json = Profile(Adapter + "@1.0.0");
            File.WriteAllText(profile, json);
            var safe = new CompositionHost(profile, safeMode: true);
            using var safeScope = CompositionHost.UseForTests(safe);
            using var safeBundle = new DefaultServiceBundle(safe);
            using var registered = safe.RegisterAdapter<LoaderChoicePlan>(Cap, Adapter, AdmitOnly("0.15.11"),
                "1.0.0", [], [Cap]);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.loader.choice", safe.Provider(Cap));
            Assert.Same(LoaderChoicePlan.Default, LoaderChoicePlan.Current(safe));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Adapter + "@1.0.0"));
            Assert.Equal("fabric-loader-0.17.0-1.20.1", Install(Prepare("safe")));
            Assert.Equal(json, File.ReadAllText(profile));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
        }
    }
}
