using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class CrashActionTargetTests
{
    [Theory]
    [InlineData("disable_mods", true)] [InlineData("disable_mods", false)]
    [InlineData("open_mods_folder", true)] [InlineData("open_mods_folder", false)]
    [InlineData("reset_jvm_args", true)] [InlineData("reset_jvm_args", false)]
    public Task RemovedCrashTargetNeverChangesTheRemainingGame(string id, bool removeInstance) => Fixture(async api =>
    {
        var root = new Instance(""); root.Create(); Seed(root);
        await api.CallAsync<object>("create_instance", new { name = "Pack" });
        var pack = new Instance("Pack"); Seed(pack);
        var report = Report(pack); var action = Action(report, pack, id);
        if (removeInstance) await api.CallAsync<object>("delete_instance", new { name = pack.name });
        else Directory.Delete(Path.Combine(pack.VersionsDir(), "Game"), true);
        string? opened = null; var previous = Crash.ShellOpenHook;
        try
        {
            Crash.ShellOpenHook = path => opened = path;
            Assert.False(await Apply(api, action, report));
            Assert.Null(opened);
            Assert.Equal("fixture", File.ReadAllText(Path.Combine(root.path, "mods", "example.jar")));
            Assert.Equal("selected", VersionSettings.Load(root, "Game").Get("jvm_args"));
            Assert.Equal("default", new LauncherConfig().Get("default_jvm_args"));
            if (!removeInstance) Assert.Equal("fixture", File.ReadAllText(Path.Combine(pack.path, "mods", "example.jar")));
            Assert.False(Directory.Exists(Path.Combine(pack.VersionsDir(), "Game")));
        }
        finally { Crash.ShellOpenHook = previous; }
    });

    [Fact]
    public Task FailedVersionResetLeavesGlobalArgumentsIntactAndCanBeRetried() => Fixture(async api =>
    {
        var target = new Instance(""); target.Create(); Seed(target);
        var report = Report(target); var action = Action(report, target, "reset_jvm_args");
        string settings = VersionSettings._file(target, "Game");
        File.Move(settings, settings + ".held"); Directory.CreateDirectory(settings);
        Assert.False(await Apply(api, action, report));
        Assert.Equal("default", new LauncherConfig().Get("default_jvm_args"));
        Directory.Delete(settings); File.Move(settings + ".held", settings);
        Assert.True(await Apply(api, action, report));
        Assert.Equal("", new LauncherConfig().Get("default_jvm_args"));
        Assert.Equal("", VersionSettings.Load(target, "Game").Get("jvm_args"));
        Assert.Equal(5376L, VersionSettings.Load(target, "Game").Get("memory_mb"));
    });

    [Fact]
    public Task InstalledNamedTargetStillDisablesOnlyItsOwnMod() => Fixture(async api =>
    {
        var root = new Instance(""); root.Create(); Seed(root);
        await api.CallAsync<object>("create_instance", new { name = "Pack" });
        var pack = new Instance("Pack"); Seed(pack);
        var report = Report(pack);
        Assert.True(await Apply(api, Action(report, pack, "disable_mods"), report));
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(pack.path, "mods", "example.jar.disabled")));
        Assert.Equal("fixture", File.ReadAllText(Path.Combine(root.path, "mods", "example.jar")));
    });

    private static PyDict Report(Instance inst) => PyDict.Of("instance", inst.name, "version", "Game", "reasons",
        Py.L(PyDict.Of("code", "mod_suspect", "extra", Py.L("example.jar")), PyDict.Of("code", "mod_unzipped"), PyDict.Of("code", "jvm_args")));
    private static PyDict Action(PyDict report, Instance inst, string id) =>
        Crash.BuildActions(report, inst.path).OfType<PyDict>().Single(a => Equals(a.Get("id"), id));
    private static async Task<bool> Apply(InProcessApi api, PyDict action, PyDict report)
    {
        try { return Py.Truthy((await api.CallAsync<PyDict>("apply_crash_action", new { action, report }))?.Get("ok")); }
        catch (InstanceError) { return false; }
        catch (IOException) { return false; }
        catch (PermissionError) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void Seed(Instance inst)
    {
        string ver = Directory.CreateDirectory(Path.Combine(inst.VersionsDir(), "Game")).FullName;
        File.WriteAllText(Path.Combine(ver, "Game.json"), """{"id":"Game","type":"release","libraries":[]}""");
        string mods = Directory.CreateDirectory(Path.Combine(inst.path, "mods")).FullName;
        File.WriteAllText(Path.Combine(mods, "example.jar"), "fixture");
        VersionSettings.Save(inst, "Game", PyDict.Of("jvm_args", "selected", "isolation", "none", "memory_mb", 5376L));
    }

    private static async Task Fixture(Func<InProcessApi, Task> run)
    {
        string previous = Utils.ROOT, home = Directory.CreateTempSubdirectory("tipcl-crash-actions-").FullName;
        try
        {
            Utils.SetRoot(home); Config.Reset();
            Config.CONFIG.UpdateAndSave(PyDict.Of("default_jvm_args", "default", "default_isolation", "none"));
            await run(new InProcessApi());
        }
        finally { Utils.SetRoot(previous); Config.Reset(); Directory.Delete(home, true); }
    }
}
