using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Launcher.Rollback.Nbt;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class GameServerFileTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SettingsCanReadPlainGameAndLegacyGzipWithoutRewriting(bool gzip) => WithGame(async (api, path) =>
    {
        WriteFixture(path, gzip);
        var before = File.ReadAllBytes(path);
        var rows = await api.CallAsync<List<object>>("list_servers");
        Assert.Equal("Original", Assert.IsType<PyDict>(Assert.Single(rows!)).Get("name"));
        Assert.Equal(before, File.ReadAllBytes(path));
    });

    [Theory]
    [InlineData("add_server", false)]
    [InlineData("add_server", true)]
    [InlineData("update_server", false)]
    [InlineData("lobby", false)]
    public Task ChangesKeepVanillaFormatAndExistingGameMetadata(string operation, bool gzip) => WithGame(async (api, path) =>
    {
        WriteFixture(path, gzip);
        if (operation == "lobby") Terracotta.WriteLobbyServer(Path.GetDirectoryName(path)!, "example.test:25570");
        else if (operation == "add_server") await api.CallAsync<object>(operation, new { name = "Added", ip = "added.example.test" });
        else await api.CallAsync<object>(operation, new { name = "Renamed", index = 0 });
        byte[] raw = File.ReadAllBytes(path);
        Assert.Equal((byte)10, raw[0]); // vanilla servers.dat is plain NBT, not gzip.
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
    public Task ExistingUnreadableListIsNotSilentlyReplaced(string operation) => WithGame(async (api, path) =>
    {
        byte[] previous = { 10, 0 }; // interrupted ordinary NBT header
        File.WriteAllBytes(path, previous);
        var error = await Record.ExceptionAsync(async () =>
        {
            if (operation == "lobby") Terracotta.WriteLobbyServer(Path.GetDirectoryName(path)!, "example.test:25570");
            else await api.CallAsync<object>(operation, new { name = "Added", ip = "added.example.test" });
        });
        Assert.NotNull(error);
        Assert.Equal(previous, File.ReadAllBytes(path));
    });

    [Fact]
    public Task RememberingAnExistingEndpointKeepsItsOwnGameOptions() => WithGame((_, path) =>
    {
        WriteFixture(path, false);
        Terracotta.WriteLobbyServer(Path.GetDirectoryName(path)!, "one.example.test");
        var root = Assert.IsType<NbtCompound>(NbtIo.Read(File.ReadAllBytes(path)));
        var row = Assert.IsType<NbtCompound>(Assert.Single(root.GetList("servers")!));
        Assert.Equal("陶瓦联机大厅", row.GetString("name"));
        Assert.Equal((sbyte)0, Assert.IsType<NbtByte>(row.Get("acceptTextures")).Value);
        Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<NbtByteArray>(row.Get("fixtureBlob")).Value);
        return Task.CompletedTask;
    });

    [Fact]
    public Task OldTipClUtf8EmojiMigratesToJavaModifiedUtf8() => WithGame(async (api, path) =>
    {
        // Exact old wire form for a single server named 🐸: a four-byte UTF-8 string inside gzip.
        byte[] oldWire = Convert.FromHexString("0A0000090007736572766572730A000000010800046E616D650004F09F90B80800026970000B6578616D706C652E6E657401000668696464656E000000");
        File.WriteAllBytes(path, Terracotta.GzipCompress(oldWire));
        var rows = await api.CallAsync<List<object>>("list_servers");
        Assert.Equal("🐸", Assert.IsType<PyDict>(Assert.Single(rows!)).Get("name"));
        await api.CallAsync<object>("add_server", new { name = "Added", ip = "added.example.test" });
        var root = Assert.IsType<NbtCompound>(NbtIo.Read(File.ReadAllBytes(path)));
        Assert.Equal("🐸", Assert.IsType<NbtCompound>(root.GetList("servers")![0]).GetString("name"));
    });

    private static void WriteFixture(string path, bool gzip)
    {
        var entry = new NbtCompound().Set("name", new NbtString("Original")).Set("ip", new NbtString("one.example.test"))
            .Set("acceptTextures", new NbtByte(0)).Set("fixtureBlob", new NbtByteArray(new byte[] {1, 2, 3}));
        var root = new NbtCompound().Set("fixtureFormat", new NbtInt(9))
            .Set("servers", new NbtList(NbtTagType.Compound).Add(entry));
        if (gzip) File.WriteAllBytes(path, NbtIo.WriteGzip(root));
        else { using var output = File.Create(path); NbtIo.Write(output, root); }
    }

    private static async Task WithGame(Func<InProcessApi, string, Task> fn)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-server-file-").FullName;
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            Directory.CreateDirectory(Instances.RootDir());
            await fn(new InProcessApi(), Path.Combine(Instances.RootDir(), Servers.GAME_FILE));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }
}
