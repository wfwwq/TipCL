using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class ServerInstanceScopeTests
{
    [Theory]
    [InlineData("list_servers")]
    [InlineData("export_servers")]
    [InlineData("add_server")]
    [InlineData("update_server")]
    [InlineData("delete_server")]
    [InlineData("import_servers")]
    public Task RemovedExplicitInstanceNeverFallsThroughToTheRootsServerList(string method) => Fixture(async (api, _) =>
    {
        new Instance("").Create();
        await api.CallAsync<object>("create_instance", new { name = "Old" });
        await api.CallAsync<object>("add_server", new { name = "Existing", ip = "one.example.test" });
        await api.CallAsync<object>("delete_instance", new { name = "Old" });
        string file = Path.Combine(Instances.RootDir(), Servers.GAME_FILE);
        byte[] before = File.ReadAllBytes(file);
        var args = new { instance = "Old", name = "Renamed", ip = "added.example.test", index = 0, text = "new.example.test" };
        var error = await Record.ExceptionAsync(() => api.CallAsync<object>(method, args));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.IsType<InstanceError>(error);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task LinkedInstanceUsesItsGameDirectoryAndStoresNotesOutsideTheSource(bool isolated) => Fixture(async (api, home) =>
    {
        string source = Directory.CreateDirectory(Path.Combine(home, "original-launcher")).FullName;
        string version = "servers"; // name is valid; the server notes must not collide with its settings file
        string versionDir = Directory.CreateDirectory(Path.Combine(source, "versions", version)).FullName;
        File.WriteAllText(Path.Combine(versionDir, version + ".json"), """{"id":"servers","type":"release","libraries":[]}""");
        var game = isolated ? versionDir : source;
        string name = ExternalInstances.Attach(new LauncherCandidate { Launcher = "Fixture", Root = source, Version = version, GameDirectory = game });
        var inst = new Instance(name);
        VersionSettings.Save(inst, version, PyDict.Of("memory_mb", 5376L));
        string rootDat = Path.Combine(source, Servers.GAME_FILE), gameDat = Path.Combine(game, Servers.GAME_FILE);
        if (isolated) Terracotta.WriteGameServers(rootDat, new() { PyDict.Of("name", "Neighbor", "ip", "neighbor.example.test") });
        Terracotta.WriteGameServers(gameDat, new() { PyDict.Of("name", "Selected", "ip", "selected.example.test") });
        byte[] beforeRoot = File.ReadAllBytes(rootDat);
        string previousNotes = Path.Combine(source, Servers.SERVER_FILE);
        Utils.WriteJson(previousNotes, new List<object> { PyDict.Of("name", "Selected", "ip", "selected.example.test", "description", "Legacy note") });
        byte[] oldNotes = File.ReadAllBytes(previousNotes);
        var row = Assert.IsType<PyDict>(Assert.Single((await api.CallAsync<List<object>>("list_servers", new { instance = name }))!));
        Assert.Equal("Selected", row.Get("name"));
        Assert.Equal(isolated ? "" : "Legacy note", row.Get("description"));
        await api.CallAsync<object>("update_server", new { instance = name, index = 0, name = "Changed", description = "New note" });
        var saved = Assert.IsType<PyDict>(Assert.Single(Terracotta.ReadGameServers(gameDat)));
        Assert.Equal("Changed", saved.Get("name"));
        if (isolated) Assert.Equal(beforeRoot, File.ReadAllBytes(rootDat));
        Assert.Equal(oldNotes, File.ReadAllBytes(previousNotes));
        var reopened = await new InProcessApi().CallAsync<List<object>>("list_servers", new { instance = name });
        Assert.Equal("New note", Assert.IsType<PyDict>(Assert.Single(reopened!)).Get("description"));
        Assert.Equal(5376L, VersionSettings.Load(inst, version).Get("memory_mb"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ExistingManagedTargetsStillWork(bool named) => Fixture(async (api, _) =>
    {
        new Instance("").Create();
        if (named) await api.CallAsync<object>("create_instance", new { name = "North" });
        string name = named ? "North" : Instances.RootName();
        await api.CallAsync<object>("add_server", new { instance = name, name = "Selected", ip = "my.example.test", description = "Notes" });
        var row = Assert.IsType<PyDict>(Assert.Single((await api.CallAsync<List<object>>("list_servers", new { instance = name }))!));
        Assert.Equal("Notes", row.Get("description"));
    });

    private static async Task Fixture(Func<InProcessApi, string, Task> run)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-server-scope-").FullName;
        string previous = Utils.ROOT;
        try { Utils.SetRoot(home); Config.Reset(); await run(new InProcessApi(), home); }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, recursive: true); }
    }
}
