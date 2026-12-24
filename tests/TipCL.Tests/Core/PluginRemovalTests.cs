using System;
using System.IO;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class PluginRemovalTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedUninstallKeepsPackageDataAndQueueAndCanBeRetried(bool deleteData)
    {
        const string id = "remove-example";
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        var store = manager.State;
        void Remove() => manager.Market.Uninstall(id, deleteData);
        string queued = Path.Combine(dirs.PluginsRoot, ".pending", id, "sample.txt");
        string neighbor = Path.Combine(dirs.PluginsRoot, ".pending", "neighbor", "sample.txt");
#else
        string root = Path.Combine(Path.GetTempPath(), "tipcl-remove-" + Guid.NewGuid().ToString("N"));
        var dirs = new PluginDirs(root);
        var manager = new PluginHost(dirs);
        var store = manager.StateStore;
        void Remove() => manager.Uninstall(id, deleteData);
#endif
        void Put(string path, string value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, value);
        }
        try
        {
            string package = dirs.PluginDir(id);
            string worker = Path.Combine(package, "main.js"), data = Path.Combine(dirs.DataDir(id), "notes.txt");
            Put(Path.Combine(package, PluginManifest.FileName), "{\"id\":\"remove-example\",\"runtime\":\"node\",\"version\":\"1.0.0\",\"main\":\"main.js\"}");
            Put(worker, "exports.apply=()=>{};");
            Put(data, "fixture notes");
            store.Update(id, r => { r.Source = "local"; r.Version = "1.0.0"; r.Enabled = false; });
            manager.Discover();
#if WPF_CLIENT_TESTS
            Put(queued, "queued v2");
            Put(neighbor, "unrelated queue");
#endif
            Directory.CreateDirectory(dirs.StateFile + ".tmp");
            var error = Record.Exception(Remove);
            Assert.True(error is IOException || error is UnauthorizedAccessException);
            Assert.Equal("exports.apply=()=>{};", File.ReadAllText(worker));
            Assert.Equal("fixture notes", File.ReadAllText(data));
            Assert.Equal("1.0.0", new PluginStateStore(dirs.StateFile).Get(id).Version);
#if WPF_CLIENT_TESTS
            Assert.Equal("queued v2", File.ReadAllText(queued));
            Assert.Equal("unrelated queue", File.ReadAllText(neighbor));
#endif
            Directory.Delete(dirs.StateFile + ".tmp");
            Remove();
            Assert.Null(new PluginStateStore(dirs.StateFile).Get(id));
            Assert.False(Directory.Exists(package));
            Assert.Equal(!deleteData, File.Exists(data));
#if WPF_CLIENT_TESTS
            Assert.False(File.Exists(queued));
            Assert.Equal("unrelated queue", File.ReadAllText(neighbor));
#endif
        }
        finally
        {
#if WPF_CLIENT_TESTS
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
#else
            manager.Dispose();
            Directory.Delete(root, true);
#endif
        }
    }
}
