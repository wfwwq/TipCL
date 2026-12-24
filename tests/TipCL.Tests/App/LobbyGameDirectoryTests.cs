using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LobbyGameDirectoryTests
{
    private sealed class InMemoryGame : ITrackedGameProcess
    {
        public long Pid => 0; public bool HasExited => false;
        public void Kill() => throw new InvalidOperationException("Fixture must never be stopped");
    }

    [Theory]
    [InlineData(false, "none", false)]
    [InlineData(false, "all", false)]
    [InlineData(false, "saves", false)]
    [InlineData(false, "all", true)]
    [InlineData(true, "all", false)]
    [InlineData(true, "none", false)]
    public Task DirectConnectWritesOnlyToTheActualActiveOrNextGamesDirectory(bool running, string mode, bool external) => TestApp.RunAsync(async () =>
    {
        string previous = Utils.ROOT, home = Directory.CreateTempSubdirectory("tipcl-lobby-target-").FullName;
        string id = Guid.NewGuid().ToString("N"); var game = new InMemoryGame();
        string? task = null;
        try
        {
            Utils.SetRoot(home); Config.Reset(); new Instance("").Create(); var api = new InProcessApi();
            string instance, versionDir;
            if (external)
            {
                string source = Directory.CreateDirectory(Path.Combine(home, "external-launcher")).FullName;
                versionDir = MakeVersion(source);
                instance = ExternalInstances.Attach(new LauncherCandidate { Launcher = "Fixture", Root = source, Version = "Game", GameDirectory = versionDir });
            }
            else
            {
                await api.CallAsync<object>("create_instance", new { name = "Pack" }); instance = "Pack";
                var selected = new Instance(instance); versionDir = MakeVersion(selected.path);
                VersionSettings.Save(selected, "Game", PyDict.Of("isolation", mode));
            }
            var inst = new Instance(instance); string expected = mode == "none" ? inst.path : versionDir;
            string root = Instances.RootDir();
            Config.CONFIG.Set("default_instance", running ? Instances.RootName() : instance);
            if (running) LaunchedGames.Register(id, game, instance, "Game");
            var response = await api.CallAsync<string>("terracotta_direct_connect", new { address = "room.example.test:25570" });
            if (running) Assert.False(response!.StartsWith("task-", StringComparison.Ordinal));
            else
            {
                task = response; Assert.StartsWith("task-", task);
                // No game jars, accounts, helper, network or OS process. The normal launch task stops at preflight.
                await api.CallAsync<PyDict>("wait_task", new { task_id = task, timeout = 10 });
                var row = TaskStore.Get(task!); Assert.NotNull(row); Assert.True(row.Finished); Assert.False(row.Success);
            }
            string saved = Path.Combine(expected, Servers.GAME_FILE);
            Assert.True(File.Exists(saved), "The lobby must be visible to the selected or running game.");
            var row0 = Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(saved)));
            Assert.Equal("room.example.test:25570", row0.Get("ip"));
            foreach (string other in new[] { root, inst.path, versionDir }.Distinct().Where(p => p != expected))
                Assert.False(File.Exists(Path.Combine(other, Servers.GAME_FILE)), "Another game acquired the lobby.");
        }
        finally
        {
            if (task != null) TaskStore.Remove(task);
            LaunchedGames.Unregister(id, game);
            Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunningRegistrationRemembersItsOriginalDirectoryAfterSettingsChange(bool removed)
    {
        string previous = Utils.ROOT, home = Directory.CreateTempSubdirectory("tipcl-running-lobby-").FullName;
        string id = Guid.NewGuid().ToString("N"); var game = new InMemoryGame();
        try
        {
            Utils.SetRoot(home); Config.Reset();
            var inst = new Instance(""); inst.Create(); string ver = MakeVersion(inst.path);
            LaunchedGames.Register(id, game, inst.name, "Game", ver);
            VersionSettings.Save(inst, "Game", PyDict.Of("isolation", "none"));
            if (removed) Directory.Delete(ver, true);
            var api = new InProcessApi();
            Task<string?> Connect() => api.CallAsync<string>("terracotta_direct_connect", new { address = "live.example.test" });
            if (removed)
            {
                await Assert.ThrowsAsync<LaunchError>(Connect);
                Assert.False(Directory.Exists(ver));
            }
            else
            {
                await Connect();
                Assert.True(File.Exists(Path.Combine(ver, Servers.GAME_FILE)));
            }
            Assert.False(File.Exists(Path.Combine(inst.path, Servers.GAME_FILE)));
        }
        finally { LaunchedGames.Unregister(id, game); Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, true); }
    }

    private static string MakeVersion(string root)
    {
        string ver = Directory.CreateDirectory(Path.Combine(root, "versions", "Game")).FullName;
        File.WriteAllText(Path.Combine(ver, "Game.json"), """{"id":"Game","type":"release","mainClass":"Fixture","libraries":[]}""");
        return ver;
    }
}
