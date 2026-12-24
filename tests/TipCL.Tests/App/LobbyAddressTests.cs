using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class LobbyAddressTests
{
    [Theory]
    [InlineData("2001:db8::42", "2001:db8::42", 25565, "[2001:db8::42]")]
    [InlineData("2001:db8:1::", "2001:db8:1::", 25565, "[2001:db8:1::]")]
    [InlineData("[2001:db8::42]", "2001:db8::42", 25565, "[2001:db8::42]")]
    [InlineData("minecraft://[2001:db8::42]:25570", "2001:db8::42", 25570, "[2001:db8::42]:25570")]
    [InlineData("192.0.2.17:25570", "192.0.2.17", 25570, "192.0.2.17:25570")]
    [InlineData("example.test", "example.test", 25565, "example.test")]
    public async Task MultiplayerDirectConnectKeepsAddressThroughLobbyAndGameOptions(string input, string host, long port, string saved)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-lobby-address-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            // Empty, synthetic instance has no versions or Terracotta helper. The real UI RPC
            // remembers the lobby and reaches the ordinary no-version gate without launching.
            var api = new InProcessApi();
            await Assert.ThrowsAsync<LaunchError>(() => api.CallAsync<string>("terracotta_direct_connect", new { address = input }));
            var path = Path.Combine(Instances.RootDir(), Servers.GAME_FILE);
            var row = Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(path)));
            Assert.Equal(saved, row.Get("ip"));
            // This parser's host/port also become LaunchIntoLobby's Minecraft --server/--port arguments.
            Assert.Equal((host, port), Terracotta.SplitJoinUrl(input));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }
    [Theory]
    [InlineData("example.test:not-a-port")]
    [InlineData("[2001:db8::42]:65536")]
    public async Task InvalidExplicitPortDoesNotWriteALobby(string input)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-lobby-port-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            var error = await Record.ExceptionAsync(() => new InProcessApi().CallAsync<string>("terracotta_direct_connect", new { address = input }));
            Assert.True(error is ValueError or ServerError);
            Assert.False(File.Exists(Path.Combine(Instances.RootDir(), Servers.GAME_FILE)));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }

}
