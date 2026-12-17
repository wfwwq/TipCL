using System;
using System.IO;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

// service.game.location: every directory write route is resolved through the host.
[Collection(GlobalStateCollection.Name)]
public sealed class GameLocationSwitchTests : IDisposable
{
    private const string Cap = GameLocationPlan.Capability;
    private const string Adapter = "community.test.existing";
    private readonly string _home = Directory.CreateTempSubdirectory("tipcl-location-switch-").FullName;

    public void Dispose() => Directory.Delete(_home, true);

    private static GameLocationPlan ExistingOnly() =>
        new("rules", false, false, new[] { "versions", "assets" });

    private static string Profile(string provider) =>
        "{\"schema\":1,\"layers\":[{\"id\":\"user\",\"select\":{\"" + Cap + "\":\"" + provider + "\"}}]}";

    private static async Task<string> SetDir(string path) =>
        await InProcessApi.Instance.CallAsync<string>("set_game_dir", new { path });

    [Fact]
    public async Task AdapterGuardsBothWriteRoutesThenRevertsAndSafeModeIgnoresIt()
    {
        string previous = Utils.ROOT;
        string profile = Path.Combine(_home, "composition.json");
        var host = new CompositionHost(profile);
        try
        {
            Utils.SetRoot(_home);
            Config.Reset();
            Config.CONFIG.Set("download_threads", 5L);
            Config.CONFIG.Set("default_instance", "keep");
            Config.CONFIG.Save();
            using var scope = CompositionHost.UseForTests(host);
            using var bundle = new DefaultServiceBundle(host);
            string existing = Directory.CreateDirectory(Path.Combine(_home, "existing")).FullName;

            // A: the default plan permits a new directory through set_game_dir.
            Assert.Equal("tipcl.game.location", host.Provider(Cap));
            Assert.Equal("publisher", GameLocationPlan.Current(host).Kind);
            string created = Path.Combine(_home, "not created");
            Assert.Equal(created, await SetDir(created));
            Assert.True(Directory.Exists(created));
            Assert.Equal(existing, await SetDir(existing));

            // B: a reviewed adapter rejects relative and non-existent paths on both routes.
            using var adapter = host.RegisterAdapter<GameLocationPlan>(Cap, Adapter, ExistingOnly(),
                "1.0.0", [], [Cap]);
            host.Select(Cap, Adapter + "@1.0.0");
            Assert.Equal(Adapter, host.Provider(Cap));
            string second = Path.Combine(_home, "second");
            await Assert.ThrowsAsync<InstanceError>(() => SetDir("relative"));
            await Assert.ThrowsAsync<InstanceError>(() => SetDir(second));
            Assert.Equal(existing, await SetDir(existing));
            await Assert.ThrowsAsync<InstanceError>(() => InProcessApi.Instance.CallAsync<PyDict>(
                "update_settings", new { instances_dir = "relative", download_threads = 8 }));
            await Assert.ThrowsAsync<InstanceError>(() => InProcessApi.Instance.CallAsync<PyDict>(
                "save_settings", new { data = new { instances_dir = second } }));
            Assert.False(Directory.Exists(second));
            Assert.Equal(5L, Py.Int(Config.CONFIG.Get("download_threads")));
            Assert.Equal("keep", Config.CONFIG.Get("default_instance"));
            Assert.Equal(existing, Config.CONFIG.instances_dir);

            // F: an open confirmation holds the lease. The affected switch is refused,
            // an unrelated one is allowed, and the switch succeeds after release.
            using (host.Acquire(Cap))
            {
                Assert.Throws<InvalidOperationException>(() => host.Select(Cap, null));
                host.Select("service.news", "tipcl.news.cached");
            }
            host.Select(Cap, null);
            Assert.Equal("tipcl.game.location", host.Provider(Cap));

            // E: a selected provider that disappears degrades closed (no silent relaxation),
            // does not crash and leaves user settings intact; the stale choice stays pending.
            host.Select(Cap, Adapter + "@1.0.0");
            adapter.Dispose();
            Assert.Contains(Cap, host.Pending);
            Assert.False(GameLocationPlan.Current(host).Available);
            string third = Path.Combine(_home, "third");
            await Assert.ThrowsAsync<InstanceError>(() => SetDir(third));
            Assert.False(Directory.Exists(third));
            Assert.Equal(5L, Py.Int(Config.CONFIG.Get("download_threads")));
            Assert.Equal("keep", Config.CONFIG.Get("default_instance"));

            // C: clearing the choice restores the default and keeps user settings.
            host.Select(Cap, null);
            Assert.Equal("publisher", GameLocationPlan.Current(host).Kind);
            Assert.Equal(third, await SetDir(third));
            Assert.True(Directory.Exists(third));
            Assert.Equal("tipcl.news.cached", host.Provider("service.news"));
            Assert.Equal(5L, Py.Int(Config.CONFIG.Get("download_threads")));
            Assert.Equal("keep", Config.CONFIG.Get("default_instance"));

            // D: safe mode ignores the same saved selection and is read-only.
            string json = Profile(Adapter + "@1.0.0");
            File.WriteAllText(profile, json);
            var safe = new CompositionHost(profile, safeMode: true);
            using var safeScope = CompositionHost.UseForTests(safe);
            using var safeBundle = new DefaultServiceBundle(safe);
            using var registered = safe.RegisterAdapter<GameLocationPlan>(Cap, Adapter, ExistingOnly(),
                "1.0.0", [], [Cap]);
            Assert.True(safe.SafeMode);
            Assert.Equal("tipcl.game.location", safe.Provider(Cap));
            Assert.Throws<InvalidOperationException>(() => safe.Select(Cap, Adapter + "@1.0.0"));
            Assert.NotEqual("rules", GameLocationPlan.Current(safe).Kind);
            string fourth = Path.Combine(_home, "fourth");
            Assert.Equal(fourth, await SetDir(fourth));
            Assert.True(Directory.Exists(fourth));
            Assert.Equal(json, File.ReadAllText(profile));
        }
        finally
        {
            Utils.SetRoot(previous);
            Config.Reset();
        }
    }
}
