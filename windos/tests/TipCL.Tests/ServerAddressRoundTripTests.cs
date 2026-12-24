using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ServerAddressRoundTripTests
{
    [Theory]
    [InlineData("2001:db8::42", 25570, "[2001:db8::42]:25570")]
    [InlineData("2001:db8::42", 25565, "[2001:db8::42]")]
    [InlineData("example.test", 25570, "example.test:25570")]
    public void SettingsRoundTripGameFileTextAndDescription(string host, int port, string formatted)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            rpc.Call("add_server", PyDict.Of("instance", root.name, "ip", host, "port", (long)port, "name", "Fixture", "description", "local note"));
            string gameFile = Path.Combine(root.path, Servers.GAME_FILE);
            var saved = Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(gameFile)));
            Assert.Equal(formatted, saved.Get("ip"));
            var settings = Assert.IsType<PyDict>(Assert.Single(Assert.IsType<System.Collections.Generic.List<object>>(rpc.Call("list_servers", PyDict.Of("instance", root.name)))));
            Assert.Equal(host, settings.Get("ip"));
            Assert.Equal((long)port, settings.Get("port"));
            Assert.Equal("local note", settings.Get("description"));
            string text = Assert.IsType<string>(rpc.Call("export_servers", PyDict.Of("instance", root.name)));
            string full = host.Contains(":") ? "[" + host + "]:" + port : host + ":" + port;
            Assert.Contains("Fixture\t" + full, text);
            Assert.Equal(0L, rpc.Call("import_servers", PyDict.Of("instance", root.name, "text", text)));
        }
        finally { Config.Reset(); }
    }

    [Theory]
    [InlineData("2001:db8::42", 25565)]
    [InlineData("[2001:db8::42]:25570", 25570)]
    public void TextImportPreservesIpv6HostAndPort(string address, int port)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            var args = PyDict.Of("instance", root.name, "text", "Example\t" + address);
            Assert.Equal(1L, rpc.Call("import_servers", args));
            var row = Assert.IsType<PyDict>(Assert.Single(Assert.IsType<System.Collections.Generic.List<object>>(rpc.Call("list_servers", PyDict.Of("instance", root.name)))));
            Assert.Equal("2001:db8::42", row.Get("ip"));
            Assert.Equal((long)port, row.Get("port"));
            Assert.Equal(0L, rpc.Call("import_servers", args));
        }
        finally { Config.Reset(); }
    }
}
