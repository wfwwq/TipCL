using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class GameDirectoryProbeTests
{
    internal static BackendApi Offline(EventBus bus)
    {
        // Construct only the event bus used by this route, without triggering account warmup.
        var api = (BackendApi)RuntimeHelpers.GetUninitializedObject(typeof(BackendApi));
        typeof(BackendApi).GetField("_bus", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(api, bus);
        return api;
    }

    private static string ListedRoot(BackendApi api) =>
        Py.S(Assert.IsType<PyDict>(Assert.Single(Assert.IsType<List<object>>(api.get_instances()))).Get("path"));

    [Fact]
    public void ChangingRootPreservesTheUsersProbeNameAndNotifiesOnlyAfterSuccess()
    {
        using var home = new TestHome();
        Config.Reset();
        var bus = new EventBus();
        var api = Offline(bus);
        using var messages = bus.Subscribe();
        try
        {
            string previous = Directory.CreateDirectory(Path.Combine(home.Dir, "old game")).FullName;
            Config.CONFIG.Set("instances_dir", previous);
            Assert.Equal(previous, ListedRoot(api)); // Warm the production projection before changing location.

            var game = Directory.CreateDirectory(Path.Combine(home.Dir, "new game"));
            string userFile = Path.Combine(game.FullName, ".tipcl-write-test");
            File.WriteAllText(userFile, "user data");
            Assert.Equal(game.FullName, api.set_game_dir(game.FullName));
            Assert.Equal(game.FullName, ListedRoot(api));
            Assert.Equal("user data", File.ReadAllText(userFile));
            Assert.Equal(userFile, Assert.Single(Directory.GetFiles(game.FullName)));
            Assert.True(messages.TryTake(out var message));
            Assert.Equal("ui_changed", message.Get("event"));
            var bytes = File.ReadAllBytes(Config.CONFIG_FILE);
            Assert.Throws<InstanceError>(() => api.set_game_dir(Path.Combine(userFile, "child")));
            Assert.Equal(bytes, File.ReadAllBytes(Config.CONFIG_FILE));
            Assert.Equal(game.FullName, Config.CONFIG.instances_dir);
            Assert.Equal("user data", File.ReadAllText(userFile));
            Assert.Empty(messages);
        }
        finally
        {
            bus.Unsubscribe(messages);
            Config.Reset();
        }
    }
}
