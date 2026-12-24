using System.Collections.Generic;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ServerInstanceScopeTests
{
    [Theory]
    [InlineData("add_server")]
    [InlineData("update_server")]
    [InlineData("delete_server")]
    [InlineData("import_servers")]
    public void RemovedExplicitInstanceNeverWritesRootServerList(string method)
    {
        using var home = new TestHome(); Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName()); root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            rpc.Call("create_instance", PyDict.Of("name", "Old"));
            rpc.Call("add_server", PyDict.Of("instance", root.name, "name", "Existing", "ip", "one.example.test"));
            rpc.Call("delete_instance", PyDict.Of("name", "Old"));
            string file = Path.Combine(root.path, Servers.GAME_FILE);
            string notes = Path.Combine(root.path, Servers.SERVER_FILE);
            byte[] before = File.ReadAllBytes(file), priorNotes = File.ReadAllBytes(notes);
            var args = method switch
            {
                "add_server" => PyDict.Of("instance", "Old", "name", "Added", "ip", "added.example.test"),
                "update_server" => PyDict.Of("instance", "Old", "index", 0L, "name", "Renamed"),
                "delete_server" => PyDict.Of("instance", "Old", "index", 0L),
                _ => PyDict.Of("instance", "Old", "text", "new.example.test")
            };
            var error = Record.Exception(() => rpc.Call(method, args));
            Assert.Equal(before, File.ReadAllBytes(file));
            Assert.Equal(priorNotes, File.ReadAllBytes(notes));
            Assert.IsType<InstanceError>(error);
            Assert.False(Directory.Exists(Instances.GetInstancePath("Old")));
            Assert.Empty(Assert.IsType<List<object>>(rpc.Call("list_servers", PyDict.Of("instance", "Old"))));
            Assert.DoesNotContain("one.example.test", Assert.IsType<string>(rpc.Call("export_servers", PyDict.Of("instance", "Old"))));
        }
        finally { Config.Reset(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingManagedTargetsStillWork(bool named)
    {
        using var home = new TestHome(); Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName()); root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            if (named) rpc.Call("create_instance", PyDict.Of("name", "North"));
            var instance = named ? "North" : root.name;
            rpc.Call("add_server", PyDict.Of("instance", instance, "name", "Selected", "ip", "my.example.test", "description", "Notes"));
            var row = Assert.IsType<PyDict>(Assert.Single(Assert.IsType<List<object>>(rpc.Call("list_servers", PyDict.Of("instance", instance)))));
            Assert.Equal("Notes", row.Get("description"));
            rpc.Call("update_server", PyDict.Of("instance", instance, "index", 0L, "name", "Renamed"));
            row = Assert.IsType<PyDict>(Assert.Single(Assert.IsType<List<object>>(rpc.Call("list_servers", PyDict.Of("instance", instance)))));
            Assert.Equal("Renamed", row.Get("name"));
            rpc.Call("delete_server", PyDict.Of("instance", instance, "index", 0L));
            Assert.Empty(Assert.IsType<List<object>>(rpc.Call("list_servers", PyDict.Of("instance", instance))));
        }
        finally { Config.Reset(); }
    }
}
