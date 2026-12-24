using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests;

public sealed class GameServerFileTests
{
    [Theory]
    [InlineData(false, "add_server")]
    [InlineData(true, "add_server")]
    [InlineData(false, "update_server")]
    [InlineData(true, "update_server")]
    public void SettingsPreservesExistingServerAndGameOwnedTags(bool gzip, string operation) => WithGame((api, instance, path) =>
    {
        WriteFixture(path, gzip);
        var rows = Assert.IsType<List<object>>(api.Call("list_servers", PyDict.Of("instance", instance)));
        Assert.Equal("Original", Assert.IsType<PyDict>(Assert.Single(rows)).Get("name"));
        var args = operation == "update_server"
            ? PyDict.Of("instance", instance, "index", 0L, "name", "Renamed")
            : PyDict.Of("instance", instance, "name", "Added", "ip", "added.example.test");
        api.Call(operation, args);
        var raw = File.ReadAllBytes(path);
        Assert.Equal((byte)10, raw[0]);
        var root = Assert.IsType<NbtCompound>(NbtIo.Read(raw));
        Assert.Equal(9, root.GetInt("fixtureFormat"));
        var entries = root.GetList("servers")!.Cast<NbtCompound>().ToArray();
        Assert.Equal(operation == "update_server" ? 1 : 2, entries.Length);
        var original = entries.Single(row => row.GetString("ip") == "one.example.test");
        Assert.Equal(operation == "update_server" ? "Renamed" : "Original", original.GetString("name"));
        Assert.Equal((sbyte)0, Assert.IsType<NbtByte>(original.Get("acceptTextures")).Value);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<NbtByteArray>(original.Get("fixtureBlob")).Value);
    });

    [Theory]
    [InlineData("add_server")]
    [InlineData("lobby")]
    public void ExistingUnreadableListIsNotSilentlyReplaced(string operation) => WithGame((api, instance, path) =>
    {
        byte[] previous = { 10, 0 };
        File.WriteAllBytes(path, previous);
        var error = Record.Exception(() =>
        {
            if (operation == "lobby") Terracotta.WriteLobbyServer(Path.GetDirectoryName(path)!, "example.test:25570");
            else api.Call(operation, PyDict.Of("instance", instance, "name", "Added", "ip", "added.example.test"));
        });
        Assert.NotNull(error);
        Assert.Equal(previous, File.ReadAllBytes(path));
    });

    [Fact]
    public void RememberingAnExistingEndpointKeepsItsOwnGameOptions() => WithGame((_, __, path) =>
    {
        WriteFixture(path, false);
        Terracotta.WriteLobbyServer(Path.GetDirectoryName(path)!, "one.example.test");
        var root = Assert.IsType<NbtCompound>(NbtIo.Read(File.ReadAllBytes(path)));
        var row = Assert.IsType<NbtCompound>(Assert.Single(root.GetList("servers")!));
        Assert.Equal("陶瓦联机大厅", row.GetString("name"));
        Assert.Equal((sbyte)0, Assert.IsType<NbtByte>(row.Get("acceptTextures")).Value);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<NbtByteArray>(row.Get("fixtureBlob")).Value);
    });

    [Fact]
    public void OldTipClUtf8EmojiMigratesToJavaModifiedUtf8() => WithGame((api, instance, path) =>
    {
        // Exact old wire form for a single server named 🐸: a four-byte UTF-8 string inside gzip.
        byte[] oldWire = Convert.FromHexString("0A0000090007736572766572730A000000010800046E616D650004F09F90B80800026970000B6578616D706C652E6E657401000668696464656E000000");
        File.WriteAllBytes(path, Terracotta.GzipCompress(oldWire));
        var rows = Assert.IsType<List<object>>(api.Call("list_servers", PyDict.Of("instance", instance)));
        Assert.Equal("🐸", Assert.IsType<PyDict>(Assert.Single(rows)).Get("name"));
        api.Call("add_server", PyDict.Of("instance", instance, "name", "Added", "ip", "added.example.test"));
        var root = Assert.IsType<NbtCompound>(NbtIo.Read(File.ReadAllBytes(path)));
        Assert.Equal("🐸", Assert.IsType<NbtCompound>(root.GetList("servers")![0]).GetString("name"));
    });

    [Fact]
    public void MissingFileCanStillCreateAndListLocalServer() => WithGame((api, instance, path) =>
    {
        Assert.False(File.Exists(path));
        api.Call("add_server", PyDict.Of("instance", instance, "name", "Added", "ip", "added.example.test"));
        var rows = Assert.IsType<List<object>>(api.Call("list_servers", PyDict.Of("instance", instance)));
        Assert.Equal("Added", Assert.IsType<PyDict>(Assert.Single(rows)).Get("name"));
    });

    private static void WriteFixture(string path, bool gzip)
    {
        var entry = new NbtCompound().Set("name", new NbtString("Original")).Set("ip", new NbtString("one.example.test"))
            .Set("acceptTextures", new NbtByte(0)).Set("fixtureBlob", new NbtByteArray(new byte[] {1, 2, 3}));
        var root = new NbtCompound().Set("fixtureFormat", new NbtInt(9))
            .Set("servers", new NbtList(NbtTagType.Compound).Add(entry));
        File.WriteAllBytes(path, gzip ? NbtIo.WriteGzip(root) : NbtIo.Write(root));
    }

    private static void WithGame(Action<RpcDispatcher, string, string> fn)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            fn(new RpcDispatcher(new BackendApi(new EventBus())), root.name, Path.Combine(root.path, Servers.GAME_FILE));
        }
        finally { Config.Reset(); }
    }
}
