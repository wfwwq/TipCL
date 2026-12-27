using System;
using System.IO;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.App;

public class RemovedWorldInstanceTests
{
    [Theory]
    [InlineData("list_saves")]
    [InlineData("list_save_backups")]
    [InlineData("list_media")]
    [InlineData("delete_save")]
    [InlineData("export_save")]
    [InlineData("backup_save")]
    [InlineData("restore_save_backup")]
    [InlineData("delete_save_backup")]
    [InlineData("install_datapack_into_save")]
    public async Task RemovedNamedInstanceNeverResolvesToRoot(string method)
    {
        string old = Utils.ROOT;
        string? prev = Environment.GetEnvironmentVariable("TIPCL_HOME");
        string home = Directory.CreateTempSubdirectory("tipcl-missing-world-instance-").FullName;
        try
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", home);
            Utils.SetRoot(home);
            Config.Reset();
            var root = new Instance(Instances.RootName());
            root.Create();
            var retired = Instances.CreateUniqueInstance("retired");
            Directory.Delete(retired.path, true);
            string world = Directory.CreateDirectory(Path.Combine(root.path, "saves", "Town")).FullName;
            string level = Path.Combine(world, "level.dat");
            File.WriteAllBytes(level, new byte[] { 10, 0, 0, 0 });
            string backup = (string)Saves.BackupSave(root, "Town")["name"];
            string backupPath = Path.Combine(Saves.BackupsDir(root), backup);
            byte[] oldZip = File.ReadAllBytes(backupPath);
            byte[] current = { 10, 0, 0, 1, 0, 1, 110, 2, 0 };
            File.WriteAllBytes(level, current);
            string data = Directory.CreateDirectory(Path.Combine(root.path, "datapacks")).FullName;
            File.WriteAllText(Path.Combine(data, "pack.zip"), "fixture");
            string dest = Path.Combine(home, "export.zip");
            var args = PyDict.Of("instance", retired.name, "name", "Town", "save_name", "Town", "backup_name", backup,
                "overwrite", true, "target_name", "Town", "dest", dest, "filename", "pack.zip", "kind", "logs");
            var api = InProcessApi.Instance;
            if (method == "backup_save")
            {
                string? id = await api.CallAsync<string>(method, args);
                await api.CallAsync<object>("wait_task", new { task_id = id, timeout = 10 });
                Assert.False(TaskStore.Get(id!)!.Success);
            }
            else await Assert.ThrowsAsync<InstanceError>(() => api.CallAsync<object>(method, args));
            Assert.Equal(current, File.ReadAllBytes(level));
            Assert.Equal(oldZip, File.ReadAllBytes(backupPath));
            Assert.Single(Directory.EnumerateFiles(Saves.BackupsDir(root), "*.zip"));
            Assert.False(File.Exists(Path.Combine(world, "datapacks", "pack.zip")));
            Assert.False(File.Exists(dest));
            Assert.False(Directory.Exists(retired.path));
            Assert.NotNull(await api.CallAsync<object>("list_saves", new { instance = root.name }));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TIPCL_HOME", prev);
            Utils.SetRoot(old);
            Config.Reset();
            Directory.Delete(home, true);
        }
    }
}
