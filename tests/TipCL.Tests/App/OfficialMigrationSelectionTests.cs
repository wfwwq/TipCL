using System;
using System.IO;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public class OfficialMigrationSelectionTests
{
    [Theory]
    [InlineData("empty")]
    [InlineData("gone")]
    [InlineData("picked")]
    [InlineData("omitted")]
    public async Task MigrationTaskCopiesOnlyTheUsersSelection(string mode)
    {
        string home = Directory.CreateTempSubdirectory("tipcl-official-migration-").FullName;
        string key = OperatingSystem.IsWindows() ? "APPDATA" : "HOME";
        string? oldHome = Environment.GetEnvironmentVariable(key);
        string oldRoot = Utils.ROOT;
        var settings = Config.CONFIG.data.Copy();
        try
        {
            Environment.SetEnvironmentVariable(key, home);
            Utils.SetRoot(Path.Combine(home, "launcher"));
            Config.CONFIG.Set("instances_dir", Path.Combine(home, "instances"));
            var instance = Instances.CreateUniqueInstance("migration-target");
            string source = Path.Combine(home, OperatingSystem.IsMacOS() ? "Library/Application Support/minecraft" : ".minecraft");
            foreach (string name in new[] { "selected", "neighbor" })
            {
                string folder = Directory.CreateDirectory(Path.Combine(source, "versions", name)).FullName;
                File.WriteAllText(Path.Combine(folder, name + ".json"), "{\"id\":\"" + name + "\"}");
            }
            var args = PyDict.Of("instance", instance.name);
            if (mode != "omitted") args["versions"] = mode == "empty" ? Py.L() : Py.L(mode == "gone" ? "gone" : "selected");
            string? id = await InProcessApi.Instance.CallAsync<string>("migrate_official_launcher", args);
            Assert.NotNull(id);
            for (int i = 0; i < 300 && TaskStore.Get(id!)?.Finished != true; i++) await Task.Delay(20);
            var row = TaskStore.Get(id!);
            Assert.NotNull(row);
            Assert.True(row!.Finished, row.Log.ToString());
            bool selected = mode == "picked" || mode == "omitted";
            Assert.Equal(selected, row.Success);
            Assert.Equal(selected, File.Exists(Path.Combine(instance.VersionsDir(), "selected", "selected.json")));
            Assert.Equal(mode == "omitted", File.Exists(Path.Combine(instance.VersionsDir(), "neighbor", "neighbor.json")));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, oldHome);
            Utils.SetRoot(oldRoot); Config.CONFIG.Update(settings); Directory.Delete(home, true);
        }
    }
}
