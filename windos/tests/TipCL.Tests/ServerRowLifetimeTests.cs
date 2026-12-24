using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests;

public sealed class ServerRowLifetimeTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void OpenDialogOnlyModifiesItsOriginalServer(bool edit, bool removedWhileOpen)
    {
        using var home = new TestHome(); Config.Reset();
        try
        {
            var root = new Instance(Instances.RootName()); root.Create();
            var rpc = new RpcDispatcher(new BackendApi(new EventBus()));
            foreach (var name in new[] { "Original", "Neighbor" })
                rpc.Call("add_server", PyDict.Of("instance", root.name, "name", name, "ip", name.ToLowerInvariant() + ".example.test", "description", "Note " + name));
            var rows = Assert.IsType<List<object>>(rpc.Call("list_servers", PyDict.Of("instance", root.name)));
            var original = Assert.IsType<PyDict>(rows[0]);
            // These are the same row values sent by the ordinary WPF edit/delete dialogs.
            var expected = PyDict.Of("name", original["name"], "ip", original["ip"], "port", original["port"], "description", original["description"]);
            string gameFile = Path.Combine(root.path, Servers.GAME_FILE);
            if (removedWhileOpen)
            {
                var vanilla = Terracotta.ReadGameServers(gameFile); vanilla.RemoveAt(0);
                Terracotta.WriteGameServers(gameFile, vanilla);
            }
            byte[] before = File.ReadAllBytes(gameFile);
            var args = PyDict.Of("instance", root.name, "index", 0L, "expected", expected);
            if (edit) args["name"] = "Changed";
            var error = Record.Exception(() => rpc.Call(edit ? "update_server" : "delete_server", args));
            rows = Assert.IsType<List<object>>(rpc.Call("list_servers", PyDict.Of("instance", root.name)));
            var names = rows.Cast<PyDict>().Select(row => (string)row["name"]).ToArray();
            if (removedWhileOpen)
            {
                Assert.Equal(before, File.ReadAllBytes(gameFile));
                Assert.Equal(new[] { "Neighbor" }, names);
                Assert.IsType<ServerError>(error);
            }
            else
            {
                Assert.Null(error);
                Assert.Equal(edit ? new[] { "Changed", "Neighbor" } : new[] { "Neighbor" }, names);
            }
        }
        finally { Config.Reset(); }
    }
}
