using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class MarketRollbackTests
{
    public sealed class Good : ITipCLPlugin { public void Apply(IPluginContext ctx) { } }
    public sealed class Broken : ITipCLPlugin
    {
        internal static Action BeforeFailure;
        public void Apply(IPluginContext ctx)
        {
            BeforeFailure?.Invoke();
            throw new InvalidOperationException("fixture activation failed");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedUpdateKeepsPackageAndReceiptPairedEvenWhenRollbackWriteIsRejected(bool rejectRollback)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var host = new PluginManager(null, null, dirs);
        const string id = "recover-update", installedAt = "2025-04-03 12:00:00";
        string target = dirs.PluginDir(id), incoming = Path.Combine(home.Dir, "next");
        string block = dirs.StateFile + ".tmp";
        void Package(string path, string version, Type entry)
        {
            Directory.CreateDirectory(path);
            string dll = Path.GetFileName(entry.Assembly.Location);
            File.Copy(entry.Assembly.Location, Path.Combine(path, dll), true);
            File.WriteAllText(Path.Combine(path, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                "id", id, "version", version, "runtime", "dotnet", "assembly", dll, "entryType", entry.FullName)));
        }
        try
        {
            Package(target, "1.0.0", typeof(Good));
            Package(incoming, "2.0.0", typeof(Broken));
            host.State.Update(id, r => { r.Enabled = true; r.Source = "market"; r.Version = "1.0.0"; r.InstalledAt = installedAt; });
            host.Discover(); // Active preference; not loaded yet, so this is a live replacement, not a restart queue.
            if (rejectRollback) Broken.BeforeFailure = () => Directory.CreateDirectory(block);
            var error = Assert.Throws<RuntimeError>(() => host.Market.InstallPackage(null, incoming, new PluginMarket.InstallOptions()));
            Assert.Contains("fixture activation failed", error.Message);
            var record = new PluginStateStore(dirs.StateFile).Get(id);
            string version = rejectRollback ? "2.0.0" : "1.0.0";
            Assert.Equal(version, record.Version);
            Assert.Equal(version, PluginManifest.LoadDir(target).Version);
            if (rejectRollback)
            {
                string backup = Directory.EnumerateDirectories(dirs.BackupRoot).Single();
                Assert.Contains(backup, error.Message);
                Assert.Equal("1.0.0", PluginManifest.LoadDir(backup).Version);
                Assert.Equal("error", host.Get(id).State);
                Directory.Delete(block);
                Package(incoming, "3.0.0", typeof(Good));
                host.Market.InstallPackage(null, incoming, new PluginMarket.InstallOptions());
                Assert.Equal("3.0.0", host.State.Get(id).Version);
                Assert.True(host.Get(id).DotNetLoaded);
            }
            else
            {
                Assert.Equal(installedAt, record.InstalledAt);
                Assert.Equal("market", record.Source);
                Assert.True(host.Get(id).DotNetLoaded);
            }
        }
        finally
        {
            Broken.BeforeFailure = null;
            host.Shutdown(TimeSpan.FromSeconds(2));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }
}
