using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Models;
using TipCL.Services;
using Xunit;

namespace TipCL.Tests;

public class BackupListBridgeTests
{
    [Fact]
    public async Task RestorePickerShowsTheSizeAndLocalTimeOfTheActualBackup()
    {
        using var home = new TestHome(); Config.Reset();
        var instance = Instances.CreateUniqueInstance("backup-rows");
        string world = Directory.CreateDirectory(Path.Combine(instance.path, "saves", "My World")).FullName;
        File.WriteAllBytes(Path.Combine(world, "level.dat"), new byte[] {1,2,3});
        var result = Saves.BackupSave(instance, "My World");
        string file = (string)result.Get("path");
        var bus = new EventBus();
        using var server = new BridgeServer(new BackendApi(bus), bus);
        using var client = new BridgeClient(new Uri("http://127.0.0.1:" + server.Start()), server.Token);
        var rows = await client.CallAsync<List<BackupRow>>("list_save_backups", new { instance = instance.name, name = "My World" });
        var row = Assert.Single(rows!);
        Assert.Equal(Path.GetFileName(file), row.Name);
        Assert.Equal(Fmt.Size(new FileInfo(file).Length), row.Size);
        Assert.Equal(File.GetLastWriteTime(file).ToString("g"), row.Date);
    }
}
