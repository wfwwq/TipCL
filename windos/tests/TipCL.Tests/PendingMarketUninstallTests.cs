using System;
using System.IO;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public class PendingMarketUninstallTests
{
    [Fact]
    public void DeferredRemovalUsesTheDurableStateNotJustTheMarker()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        const string id = "pending-removal";
        string dir = dirs.PluginDir(id);
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
                "{\"id\":\"pending-removal\",\"runtime\":\"dotnet\",\"version\":\"1.0.0\",\"assembly\":\"Test.dll\",\"entryType\":\"Test.Entry\"}");
            File.WriteAllText(Path.Combine(dir, ".tipcl-uninstall"), "1");
            manager.State.Update(id, r => { r.Enabled = false; r.Version = "1.0.0"; });
            manager.Market.CleanupUninstalled();
            Assert.True(Directory.Exists(dir)); // An uncommitted removal must not erase the installation.

            manager.State.Remove(id);
            manager.Discover();
            Assert.Null(manager.State.Get(id)); // Do not re-import a committed, still-locked removal.
            manager.Market.CleanupUninstalled();
            Assert.False(Directory.Exists(dir));
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingUpgradeDoesNotUndoUninstallOrResurrectAnOrphan(bool alreadyRemoved)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        void Manifest(string location, string id, string version)
        {
            Directory.CreateDirectory(location);
            // Inert metadata only; no DLL is provided or loaded.
            File.WriteAllText(Path.Combine(location, PluginManifest.FileName),
                "{\"id\":\"" + id + "\",\"name\":\"Test\",\"version\":\"" + version +
                "\",\"runtime\":\"dotnet\",\"assembly\":\"Sample.dll\",\"entryType\":\"Sample.Entry\"}");
        }
        string Pending(string id) => Path.Combine(dirs.PluginsRoot, ".pending", id);
        try
        {
            foreach (string id in new[] { "sample", "neighbor" })
            {
                Manifest(Pending(id), id, "2.0.0");
                if (id == "sample" && alreadyRemoved) continue;
                Manifest(dirs.PluginDir(id), id, "1.0.0");
                manager.State.Update(id, r => { r.Version = "1.0.0"; r.Enabled = false; });
            }
            manager.Discover();
            if (!alreadyRemoved) manager.Market.Uninstall("sample", false);
            bool cancelledBeforeRestart = !Directory.Exists(Pending("sample"));
            manager.Market.CleanupUninstalled();
            manager.Market.ApplyPending();
            manager.Discover();
            Assert.False(Directory.Exists(dirs.PluginDir("sample")));
            Assert.Null(manager.State.Get("sample"));
            if (!alreadyRemoved) Assert.True(cancelledBeforeRestart);
            Assert.Equal("2.0.0", manager.State.Get("neighbor").Version);
            Assert.False(manager.State.Get("neighbor").Enabled);
            Assert.False(Directory.Exists(Pending("neighbor")));
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }
}
