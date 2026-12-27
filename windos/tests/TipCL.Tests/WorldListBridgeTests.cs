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

public class WorldListBridgeTests
{
    [Fact]
    public async Task ARealWorldWithAnIntegerTimestampReachesTheDesktopPicker()
    {
        using var home = new TestHome(); Config.Reset();
        var instance = Instances.CreateUniqueInstance("picker");
        string world = Directory.CreateDirectory(Path.Combine(instance.path, "saves", "My World")).FullName;
        File.WriteAllBytes(Path.Combine(world,"level.dat"), new byte[] {1,2,3});
        var bus = new EventBus();
        using var server = new BridgeServer(new BackendApi(bus), bus);
        int port = server.Start();
        using var client = new BridgeClient(new Uri("http://127.0.0.1:" + port),server.Token);
        var rows = await client.CallAsync<List<SaveRow>>("list_saves", new { instance = instance.name });
        var row = Assert.Single(Assert.IsType<List<SaveRow>>(rows));
        Assert.Equal("My World", row.Name);
    }
}
