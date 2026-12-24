using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class WorldDatapackDestinationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleWorldSelectionDoesNotRecreateTheRenamedFolder(bool isolated)
    {
        using var home = new TestHome();
        var instance = new Instance("datapack-test") { path = home.Dir };
        const string version = "test-version";
        string source = Path.Combine(Directory.CreateDirectory(Path.Combine(home.Dir, "datapacks")).FullName, "trees.zip");
        File.WriteAllText(source, "current pack");
        string game = home.Dir;
        if (isolated)
        {
            game = Directory.CreateDirectory(Path.Combine(home.Dir, "versions", version)).FullName;
            File.WriteAllText(Path.Combine(game, version + ".json"), "{\"id\":\"test-version\"}");
            VersionSettings.Save(instance, version, PyDict.Of("isolation", "all"));
        }
        string old = Directory.CreateDirectory(Path.Combine(game, "saves", "OldName")).FullName;
        File.WriteAllText(Path.Combine(old, "level.dat"), "world metadata");
        string renamed = Path.Combine(game, "saves", "NewName");
        Directory.Move(old, renamed);
        string selectedVersion = isolated ? version : "";
        Assert.Throws<SaveError>(() => Saves.InstallDatapackIntoSave(instance, "trees.zip", "OldName", selectedVersion));
        Assert.False(Directory.Exists(old));
        Assert.Equal("world metadata", File.ReadAllText(Path.Combine(renamed, "level.dat")));

        string dest = Saves.InstallDatapackIntoSave(instance, "trees.zip", "NewName", selectedVersion);
        Assert.Equal(Path.Combine(renamed, "datapacks", "trees.zip"), dest);
        Assert.Equal("current pack", File.ReadAllText(dest));
        File.WriteAllText(source, "updated pack");
        Assert.Equal(dest, Saves.InstallDatapackIntoSave(instance, "trees.zip", "NewName", selectedVersion));
        Assert.Equal("updated pack", File.ReadAllText(dest));
    }

    [Theory]
    [InlineData(true, "version content")]
    [InlineData(false, "shared content")]
    public void VersionScopedInstallUsesSelectedPackWithSharedFallback(bool localPack, string expected)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var api = new BackendApi(new EventBus());
            var rpc = new RpcDispatcher(api);
            const string name = "version-datapack";
            const string version = "test-version";
            rpc.Call("create_instance", PyDict.Of("name", name));
            var instance = new Instance(name);
            string game = Directory.CreateDirectory(Path.Combine(instance.path, "versions", version)).FullName;
            File.WriteAllText(Path.Combine(game, version + ".json"), PyJson.Dumps(PyDict.Of("id", version)));
            VersionSettings.Save(instance, version, PyDict.Of("isolation", "all"));
            string world = Directory.CreateDirectory(Path.Combine(game, "saves", "Moon")).FullName;
            string shared = Directory.CreateDirectory(Path.Combine(instance.path, "datapacks")).FullName;
            File.WriteAllText(Path.Combine(shared, "trees.zip"), "shared content");
            if (localPack)
            {
                string scoped = Directory.CreateDirectory(Path.Combine(game, "datapacks")).FullName;
                File.WriteAllText(Path.Combine(scoped, "trees.zip"), "version content");
                Assert.Contains("trees.zip", Py.ListOr(rpc.Call("get_installed_datapacks", PyDict.Of("instance", name, "version", version))));
            }
            string dest = (string)rpc.Call("install_datapack_into_save",
                PyDict.Of("instance", name, "version", version, "filename", "trees.zip", "save_name", "Moon"));
            Assert.Equal(Path.Combine(world, "datapacks", "trees.zip"), dest);
            Assert.Equal(expected, File.ReadAllText(dest));
        }
        finally { Config.Reset(); }
    }
}
