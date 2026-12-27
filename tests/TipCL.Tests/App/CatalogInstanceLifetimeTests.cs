using System.IO.Compression;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CatalogInstanceLifetimeTests
{
    [Theory]
    [InlineData("delete_mod")]
    [InlineData("export_content")]
    [InlineData("export_contents")]
    public async Task RemovedCatalogInstanceCannotUseMatchingRootFile(string method)
    {
        using var fixture = new ImportFixture();
        var api = InProcessApi.Instance;
        const string removed = "Removed", file = "same.jar";
        await api.CallAsync<object>("create_instance", new { name = removed });
        string oldPath = new Instance(removed).path;
        await api.CallAsync<object>("delete_instance", new { name = removed });
        ImportFixture.Write(fixture.Game, "mods/" + file, "actual root file");
        string dest = Path.Combine(fixture.Dir, "out");
        var error = await Record.ExceptionAsync(() => api.CallAsync<object>(method,
            new { instance = removed, version = "", filename = file, name = file, names = new[] { file }, kind = "mod", dest_dir = dest }));
        Assert.False(Directory.Exists(dest), "Root content was exported for the deleted instance.");
        Assert.True(File.Exists(Path.Combine(fixture.Game, "mods", file)), "The deleted instance's action removed a root file.");
        Assert.Equal("actual root file", File.ReadAllText(Path.Combine(fixture.Game, "mods", file)));
        Assert.IsType<InstanceError>(error);
        Assert.False(Directory.Exists(oldPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorldImportCannotReplaceRootWorldWhenItsTargetIsRemoved(bool removeInstance)
    {
        using var fixture = new ImportFixture();
        var api = InProcessApi.Instance;
        Config.CONFIG.Set("default_isolation", "none");
        string instance = Instances.RootName(), version = ImportFixture.Version;
        if (removeInstance)
        {
            instance = "Removed";
            await api.CallAsync<object>("create_instance", new { name = instance });
            await api.CallAsync<object>("delete_instance", new { name = instance });
            version = "";
        }
        else Directory.Delete(Path.Combine(fixture.Game, "versions", version), true);
        string path = Path.Combine(fixture.Dir, "sample.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var file = new StreamWriter(zip.CreateEntry("Demo/level.dat").Open())) file.Write("imported foreign level");
        ImportFixture.Write(fixture.Game, "saves/Demo/level.dat", "keep existing root level");
        string task = (await api.CallAsync<string>("install_world", new { instance, version, name = "sample", extra = new { path } }))!;
        try
        {
            await api.CallAsync<PyDict>("wait_task", new { task_id = task, timeout = 10 });
            Assert.Equal("keep existing root level", File.ReadAllText(Path.Combine(fixture.Game, "saves", "Demo", "level.dat")));
            Assert.False(TaskStore.Get(task)!.Success);
        }
        finally { TaskStore.Remove(task); }
    }
}
