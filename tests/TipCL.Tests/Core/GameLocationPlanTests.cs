using System;
using System.IO;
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
public sealed class GameLocationPlanTests
{
    private const string Id = "rule-game-location", Cap = GameLocationPlan.Capability;

    [Fact]
    public async Task ExistingOnlyLocationRulesSurviveRestartAndGuardBothWriteRoutes()
    {
        string expected = ReviewedPlan.Expected("game-location", "AD480E79BE1624638D118323B450792533312D46CCF2A6FE92D5DF503583B867");
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        string root = home.Dir;
        var api = GameDirectoryProbeTests.Offline(new EventBus());
#else
        string previous = Utils.ROOT;
        string root = Directory.CreateTempSubdirectory("tipcl-location-").FullName;
        Utils.SetRoot(root);
        var api = InProcessApi.Instance;
#endif
        try
        {
            Config.Reset();
            string original = Config.CONFIG.instances_dir;
            string profile = Path.Combine(root, "composition.json");
            string missing = Path.Combine(root, "not created");
            string game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            Config.CONFIG.Set("download_threads", 5);
            Config.CONFIG.Save();
            byte[] before = File.ReadAllBytes(Config.CONFIG_FILE);
            var first = new CompositionHost(profile);
            await ReviewedPlan.WithManager(first, root, plugins =>
            {
                var standard = GameLocationPlan.Current(first);
                Assert.Equal(expected, standard.Kind);
                if (standard.Available)
                {
                    var preview = standard.Preview("not created", original, true, false);
                    Assert.Contains(missing, preview);
                    Assert.Contains(Path.Combine(root, "shared", "libraries"), preview);
                    Assert.Contains(Path.Combine(missing, "assets"), preview);
                    Assert.DoesNotContain("versions:", preview);
                }
                else Assert.Throws<InstanceError>(() => standard.Preview(game, original, false, false));
                Assert.False(Directory.Exists(missing));
                ReviewedPlan.Install(plugins, first, Id, Cap, ReviewedPlan.Package(root, Id));
                return Task.CompletedTask;
            });

            var host = new CompositionHost(profile);
#if WPF_CLIENT_TESTS
            await ReviewedPlan.WithManager(host, root, plugins =>
            {
                plugins.Discover();
#else
            await ReviewedPlan.WithManager(host, root, async plugins =>
            {
#endif
                plugins.LoadEnabled();
                var plan = GameLocationPlan.Current(host);
                Assert.Equal("rules", plan.Kind);
                string[] rows = plan.Preview(game, original, false, true).Split(Environment.NewLine);
                Assert.Equal("versions: " + Path.Combine(game, "versions"), rows[1]);
                Assert.Equal("assets: " + Path.Combine(root, "shared", "assets"), rows[2]);
                Assert.Equal("libraries: " + Path.Combine(game, "libraries"), rows[3]);
                Assert.Equal("← " + original, rows[4]);
                Assert.Throws<InstanceError>(() => plan.Preview("game", original, true, true));
                Assert.Empty(Directory.EnumerateFileSystemEntries(game));
#if WPF_CLIENT_TESTS
                Assert.Throws<InstanceError>(() => api.set_game_dir(missing));
                Assert.Throws<InstanceError>(() => api.save_settings(PyDict.Of("instances_dir", "game", "download_threads", 8)));
#else
                await Assert.ThrowsAsync<InstanceError>(() => api.CallAsync<string>("set_game_dir", new { path = missing }));
                await Assert.ThrowsAsync<InstanceError>(() => api.CallAsync<PyDict>("save_settings",
                    new { data = new { instances_dir = "game", download_threads = 8 } }));
#endif
                Assert.Equal(5L, Py.Int(Config.CONFIG.Get("download_threads")));
                Assert.False(Directory.Exists(missing));
                Assert.Equal(before, File.ReadAllBytes(Config.CONFIG_FILE));
#if WPF_CLIENT_TESTS
                Assert.Equal(game, api.set_game_dir(game));
#else
                Assert.Equal(game, await api.CallAsync<string>("set_game_dir", new { path = game }));
#endif
                Assert.Empty(Directory.EnumerateFileSystemEntries(game));
                Assert.Equal(game, new LauncherConfig().instances_dir);
                plugins.SetEnabled(Id, false);
                Assert.Contains(Cap, host.Pending);
                Assert.False(GameLocationPlan.Current(host).Available);
#if WPF_CLIENT_TESTS
                api.save_settings(PyDict.Of("instances_dir", game, "download_threads", 7));
                Assert.Throws<InstanceError>(() => api.set_game_dir(missing));
#else
                await api.CallAsync<PyDict>("update_settings", new { instances_dir = game, download_threads = 7 });
                await Assert.ThrowsAsync<InstanceError>(() => api.CallAsync<string>("set_game_dir", new { path = missing }));
#endif
                Assert.Equal(7L, Py.Int(Config.CONFIG.Get("download_threads")));
                Assert.Equal(game, Config.CONFIG.instances_dir);
                Assert.False(Directory.Exists(missing));
                host.Select(Cap, null);
                Assert.Equal(expected, GameLocationPlan.Current(host).Kind);
                if (expected == "publisher")
                {
#if WPF_CLIENT_TESTS
                    Assert.Equal(missing, api.set_game_dir("not created"));
#else
                    Assert.Equal(missing, await api.CallAsync<string>("set_game_dir", new { path = "not created" }));
#endif
                    Assert.True(Directory.Exists(missing));
                    Assert.Equal("not created", Config.CONFIG.Get("instances_dir"));
                }
#if WPF_CLIENT_TESTS
                return Task.CompletedTask;
#endif
            });
        }
        finally
        {
#if !WPF_CLIENT_TESTS
            Utils.SetRoot(previous);
            Directory.Delete(root, true);
#endif
            Config.Reset();
        }
    }

#if !WPF_CLIENT_TESTS
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewlyChosenLegacyFolderNameStaysAtTheConfirmedLocation(bool saveSettings)
    {
        string previous = Utils.ROOT;
        var folder = Directory.CreateTempSubdirectory("tipcl-game-location-legacy-");
        try
        {
            Utils.SetRoot(folder.FullName);
            Config.Reset();
            var host = new CompositionHost(Path.Combine(folder.FullName, "composition.json"));
            using var scope = CompositionHost.UseForTests(host);
            using var services = new DefaultServiceBundle(host);
            if (!GameLocationPlan.Current(host).Available) return; // Separate fault cases exercise unavailable defaults.

            string selected = Directory.CreateDirectory(Path.Combine(folder.FullName, "instances")).FullName;
            string marker = Path.Combine(selected, "fixture.txt");
            File.WriteAllText(marker, "preserve selected location");
            var api = InProcessApi.Instance;
            if (saveSettings)
                await api.CallAsync<PyDict>("save_settings", new { data = new { instances_dir = "instances" } });
            else
                Assert.Equal(selected, await api.CallAsync<string>("set_game_dir", new { path = "instances" }));

            byte[] saved = File.ReadAllBytes(Config.CONFIG_FILE);
            Config.Reset();
            Assert.Equal(selected, await api.CallAsync<string>("game_root_path"));
            Assert.Equal("preserve selected location", File.ReadAllText(marker));
            Assert.False(Directory.Exists(Path.Combine(folder.FullName, ".minecraft")));
            Assert.Equal(saved, File.ReadAllBytes(Config.CONFIG_FILE));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
            folder.Delete(true);
        }
    }
#endif

    [Theory]
    [InlineData("\"create\": false", "\"create\": 1")]
    [InlineData("\"versions\"", "\"assets\"")]
    [InlineData("\"versions\"", "\"accounts\"")]
    [InlineData("\"details\":", "\"target\": \"untrusted\", \"details\":")]
    public void APackageCannotChooseADestinationOrRequestArbitraryDetails(string field, string invalid)
    {
        string text = File.ReadAllText(ReviewedPlan.Sample(Id));
        Assert.Contains(field, text);
        Assert.Throws<ValueError>(() => PluginManifest.Parse(text.Replace(field, invalid)));
    }
}
