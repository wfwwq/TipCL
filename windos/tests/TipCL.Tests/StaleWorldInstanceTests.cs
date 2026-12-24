using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class StaleWorldInstanceTests
{
    [Theory]
    [InlineData("delete_save")]
    [InlineData("restore_save_backup")]
    [InlineData("delete_save_backup")]
    [InlineData("install_datapack_into_save")]
    [InlineData("backup_save")]
    public void ExistingWorldActionsRejectRemovedNamedInstance(string method)
    {
        using var home = new TestHome();
        Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName());
            root.Create();
            var bus = new EventBus();
            using var events = bus.Subscribe();
            var api = new BackendApi(bus);
            var rpc = new RpcDispatcher(api);
            rpc.Call("create_instance", PyDict.Of("name", "viewed"));
            var viewed = new Instance("viewed");
            string world = Directory.CreateDirectory(Path.Combine(root.path, "saves", "same-world")).FullName;
            string level = Path.Combine(world, "level.dat");
            File.WriteAllText(level, "old world snapshot");
            string backup = (string)Saves.BackupSave(root, "same-world")["name"];
            string backupPath = Path.Combine(Saves.BackupsDir(root), backup);
            byte[] backupBytes = File.ReadAllBytes(backupPath);
            File.WriteAllText(level, "current root world");
            string pack = Path.Combine(root.path, "datapacks", "fixture.zip");
            File.WriteAllText(pack, "datapack");
            rpc.Call("delete_instance", PyDict.Of("name", viewed.name));
            PyDict args = method switch
            {
                "delete_save" or "backup_save" => PyDict.Of("instance", viewed.name, "name", "same-world"),
                "restore_save_backup" => PyDict.Of("instance", viewed.name, "backup_name", backup, "overwrite", true),
                "delete_save_backup" => PyDict.Of("instance", viewed.name, "backup_name", backup),
                "install_datapack_into_save" => PyDict.Of("instance", viewed.name, "filename", "fixture.zip", "save_name", "same-world"),
                _ => throw new ArgumentException(method)
            };
            if (method == "backup_save")
            {
                string task = (string)rpc.Call(method, args);
                bool finished = false;
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline)
                {
                    if (!events.TryTake(out var ev, TimeSpan.FromSeconds(1))) continue;
                    if (!Equals(ev["event"], "finished") || ev["data"] is not PyDict data || !Equals(data.Get("task_id"), task)) continue;
                    finished = true;
                    Assert.False(Py.Truthy(data.Get("success")));
                    Assert.Contains("viewed", Py.S(data.Get("message")));
                    break;
                }
                Assert.True(finished, "Backup task did not finish");
            }
            else
                Assert.Throws<InstanceError>(() => rpc.Call(method, args));

            Assert.Equal("current root world", File.ReadAllText(level));
            Assert.Equal(backupBytes, File.ReadAllBytes(backupPath));
            Assert.Single(Directory.GetFiles(Saves.BackupsDir(root), "*.zip"));
            Assert.False(File.Exists(Path.Combine(world, "datapacks", "fixture.zip")));
            Assert.False(Directory.Exists(viewed.path));
        }
        finally { Config.Reset(); }
    }
}
