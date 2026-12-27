using System.IO.Compression;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class CatalogMutationLifetimeTests
{
    [Theory]
    [InlineData("delete_mod", "mods", "same.jar")]
    [InlineData("enable_mod", "mods", "same.jar.disabled")]
    [InlineData("disable_mod", "mods", "same.jar")]
    [InlineData("delete_resourcepack", "resourcepacks", "same.zip")]
    [InlineData("delete_shader", "shaderpacks", "same.zip")]
    [InlineData("delete_datapack", "datapacks", "same.zip")]
    public async Task RemovedProfileCannotMutateSharedNeighbor(string method, string dir, string file)
    {
        using var f = new ImportFixture();
        Config.CONFIG.Set("default_isolation", "none");
        Directory.Delete(Path.Combine(f.Game, "versions", ImportFixture.Version), true);
        ImportFixture.Write(f.Game, $"{dir}/{file}", "untouched shared data");
        string target = Path.Combine(f.Game, dir, file);
        Task<object?> Call(string version) => InProcessApi.Instance.CallAsync<object>(method,
            new { instance = Instances.RootName(), version, filename = file });
        var failure = await Record.ExceptionAsync(() => Call(ImportFixture.Version));
        Assert.True(File.Exists(target), $"Removed version changed shared {file}.");
        Assert.Equal("untouched shared data", File.ReadAllText(target));
        Assert.IsType<InstanceError>(failure);
        await Call("");
        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData("install_mod", "mods", "drop.jar")]
    [InlineData("install_resourcepack", "resourcepacks", "drop.zip")]
    [InlineData("install_shader", "shaderpacks", "drop.zip")]
    [InlineData("install_datapack", "datapacks", "drop.zip")]
    public async Task RemovedProfileCannotInstallIntoSharedNeighbor(string method, string dir, string file)
    {
        using var f = new ImportFixture();
        Config.CONFIG.Set("default_isolation", "none");
        Directory.Delete(Path.Combine(f.Game, "versions", ImportFixture.Version), true);
        string path = Path.Combine(f.Dir, file), shared = Path.Combine(f.Game, dir, file);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var entry = new StreamWriter(archive.CreateEntry("pack.mcmeta").Open())) entry.Write("{}");
        async Task<bool> Install(string version)
        {
            var api = InProcessApi.Instance;
            string id = (await api.CallAsync<string>(method, new
                { instance = Instances.RootName(), name = file, extra = new { path, version, source = "本地" } }))!;
            try
            {
                await api.CallAsync<PyDict>("wait_task", new { task_id = id, timeout = 10 });
                return TaskStore.Get(id)!.Success;
            }
            finally { TaskStore.Remove(id); }
        }
        bool stale = await Install(ImportFixture.Version);
        Assert.False(File.Exists(shared), $"Removed version wrote {file} into shared {dir}.");
        Assert.False(stale);
        Assert.True(await Install(""));
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(shared));
    }
}
