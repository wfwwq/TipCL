using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Plugins;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public class PendingMarketReplacementTests
{
    // Loading this no-op fixture uses the normal .NET loader and consent dialog.
    public sealed class NoOpPlugin : ITipCLPlugin { public void Apply(IPluginContext ctx) { } }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedQueueWriteKeepsTheLastAcceptedPackage(bool existingQueue)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        var events = manager.Bus.Subscribe();
        const string id = "queued-review";
        string src = Directory.CreateDirectory(Path.Combine(home.Dir, "source")).FullName;
        string pending = Path.Combine(dirs.PluginsRoot, ".pending", id);
        string dll = Path.GetFileName(typeof(NoOpPlugin).Assembly.Location);
        File.Copy(typeof(NoOpPlugin).Assembly.Location, Path.Combine(src, dll));
        void WriteVersion(string version)
        {
            File.WriteAllText(Path.Combine(src, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                "id", id, "version", version, "runtime", "dotnet", "assembly", dll,
                "entryType", typeof(NoOpPlugin).FullName)));
        }
        string Install() => manager.Market.InstallPackage(null, src, new PluginMarket.InstallOptions());
        try
        {
            WriteVersion("1.0.0");
            var install = Task.Factory.StartNew(Install, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            string request = "";
            Assert.True(SpinWait.SpinUntil(() =>
            {
                while (events.TryTake(out var ev))
                    if (Equals(ev.Get("event"), "plugins.confirm") && ev.Get("data") is PyDict prompt &&
                        Equals(prompt.Get("plugin"), id)) request = Py.S(prompt.Get("request_id"));
                return request.Length > 0;
            }, TimeSpan.FromSeconds(10)));
            Assert.True(manager.Reply(request, true));
            install.GetAwaiter().GetResult();
            Assert.True(manager.Get(id).DotNetLoaded, manager.Get(id).Error);
            if (existingQueue) { WriteVersion("2.0.0"); Install(); }
            WriteVersion("3.0.0");
            string blocked = dirs.StateFile + ".tmp";
            Directory.CreateDirectory(blocked);
            var error = Record.Exception(() => Install());
            Assert.True(error is IOException || error is UnauthorizedAccessException, error?.ToString());
            Assert.Equal("1.0.0", PluginManifest.LoadDir(dirs.PluginDir(id)).Version);
            Assert.Equal(existingQueue, Directory.Exists(pending));
            if (existingQueue) Assert.Equal("2.0.0", PluginManifest.LoadDir(pending).Version);
            Assert.Equal("1.0.0", new PluginStateStore(dirs.StateFile).Get(id).Version);
            Directory.Delete(blocked);
            Install();
            Assert.Equal("3.0.0", PluginManifest.LoadDir(pending).Version);
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(2));
            manager.Bus.Unsubscribe(events);
            events.Dispose();
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }

    [Fact]
    public void FailedStateWriteKeepsTheInstalledFilesAndQueuedUpdateUntilRetry()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        const string id = "sample";
        string current = dirs.PluginDir(id), pending = Path.Combine(dirs.PluginsRoot, ".pending", id);
        static void Package(string directory, string version)
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, PluginManifest.FileName),
                "{\"id\":\"sample\",\"version\":\"" + version +
                "\",\"runtime\":\"dotnet\",\"assembly\":\"Sample.dll\",\"entryType\":\"Sample.Entry\"}");
            File.WriteAllText(Path.Combine(directory, "asset.txt"), version);
        }
        try
        {
            Package(current, "1.0.0");
            Package(pending, "2.0.0");
            manager.State.Update(id, r => { r.Enabled = false; r.Version = "1.0.0"; });
            // Deterministic on Windows and Unix, even when tests run with elevated privileges.
            string blocked = dirs.StateFile + ".tmp";
            Directory.CreateDirectory(blocked);
            manager.Market.ApplyPending();
            Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(current, "asset.txt")));
            Assert.Equal("2.0.0", File.ReadAllText(Path.Combine(pending, "asset.txt")));
            Assert.Equal("1.0.0", manager.State.Get(id).Version);
            Assert.Equal("1.0.0", new PluginStateStore(dirs.StateFile).Get(id).Version);

            Directory.Delete(blocked);
            manager.Market.ApplyPending();
            Assert.False(Directory.Exists(pending));
            Assert.Equal("2.0.0", File.ReadAllText(Path.Combine(current, "asset.txt")));
            Assert.Equal("2.0.0", new PluginStateStore(dirs.StateFile).Get(id).Version);
            Assert.False(manager.State.Get(id).Enabled);
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }
}
