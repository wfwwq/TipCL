using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class LobbyAddressTests
{
    [Theory]
    [InlineData("2001:db8::42", "2001:db8::42", 25565L, "[2001:db8::42]")]
    [InlineData("2001:db8:1::", "2001:db8:1::", 25565L, "[2001:db8:1::]")]
    [InlineData("[2001:db8::42]", "2001:db8::42", 25565L, "[2001:db8::42]")]
    [InlineData("minecraft://[2001:db8::42]:25570", "2001:db8::42", 25570L, "[2001:db8::42]:25570")]
    [InlineData("192.0.2.17:25570", "192.0.2.17", 25570L, "192.0.2.17:25570")]
    [InlineData("example.test", "example.test", 25565L, "example.test")]
    public void MultiplayerDirectConnectKeepsAddressThroughLobbyAndGameOptions(string input, string host, long port, string saved)
    {
        using var home = new TestHome(); Config.Reset();
        try
        {
            var instance = new Instance(Instances.RootName());
            instance.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            Assert.Throws<LaunchError>(() => rpc.Call("terracotta_direct_connect", PyDict.Of("address", input)));
            var path = Path.Combine(instance.path, Servers.GAME_FILE);
            var row = Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(path)));
            Assert.Equal(saved, row.Get("ip"));
            Assert.Equal((host, port), Terracotta.SplitJoinUrl(input));
        }
        finally { Config.Reset(); }
    }

    [Theory]
    [InlineData("example.test:not-a-port")]
    [InlineData("[2001:db8::42]:65536")]
    public void InvalidExplicitPortDoesNotWriteALobby(string input)
    {
        using var home = new TestHome(); Config.Reset();
        try
        {
            var instance = new Instance(Instances.RootName()); instance.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            var error = Record.Exception(() => rpc.Call("terracotta_direct_connect", PyDict.Of("address", input)));
            Assert.True(error is ValueError or ServerError);
            Assert.False(File.Exists(Path.Combine(instance.path, Servers.GAME_FILE)));
        }
        finally { Config.Reset(); }
    }
}
