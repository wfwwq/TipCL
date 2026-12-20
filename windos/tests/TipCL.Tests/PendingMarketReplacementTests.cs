using System;
using System.IO;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public class PendingMarketReplacementTests
{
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
