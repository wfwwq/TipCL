using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher.Ai;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class MultigameControlsTests
{
    // These are only in-memory handles in the launcher's normal game registry.
    // Nothing in this test starts, queries or stops an operating-system process.
    private sealed class Game(long pid) : ITrackedGameProcess
    {
        public long Pid => pid;
        public bool HasExited { get; set; }
        public int Stops { get; private set; }
        public void Kill() { Stops++; HasExited = true; }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ControlsFollowTheMostRecentStillRunningGame(bool newestExited)
    {
        var old = new Game(100); var recent = new Game(101);
        string a = Guid.NewGuid().ToString("N"), b = Guid.NewGuid().ToString("N");
        var api = new InProcessApi();
        LaunchedGames.Register(a, old, "first", "1");
        LaunchedGames.Register(b, recent, "second", "2");
        try
        {
            if (newestExited)
            {
                recent.HasExited = true;
                LaunchedGames.Unregister(b, recent);
            }
            Assert.True(await api.CallAsync<bool>("is_game_running"));
            var result = await api.CallAsync<PyDict>("stop_game");
            Assert.True(Py.Truthy(result!.Get("ok")));
            Assert.Equal(newestExited ? 1 : 0, old.Stops);
            Assert.Equal(newestExited ? 0 : 1, recent.Stops);
            Assert.Equal(!newestExited, await api.CallAsync<bool>("is_game_running"));
            if (!newestExited)
            {
                Assert.True(Py.Truthy((await api.CallAsync<PyDict>("stop_game"))!.Get("ok")));
                Assert.Equal(1, old.Stops);
            }
            Assert.False(await api.CallAsync<bool>("is_game_running"));
            Assert.False(Py.Truthy((await api.CallAsync<PyDict>("stop_game"))!.Get("ok")));
        }
        finally { LaunchedGames.Unregister(a, old); LaunchedGames.Unregister(b, recent); }
    }
}
