using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using TipCL.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class QueuedMarketOfferTests
{
    public sealed class NoOp : ITipCLPlugin { public void Apply(IPluginContext ctx) { } }

    [Theory]
    [InlineData("2.0.0", false)]
    [InlineData("1.5.0", false)]
    [InlineData("3.0.0", true)]
    public void AQueuedUpgradeIsAdvertisedAsPendingNotDownloadedAgain(string offered, bool newer)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var oldDirs = PluginAttachments.Dirs;
        var oldHook = PluginHooks.OnError;
        var host = new PluginManager(null, null, dirs);
        const string id = "queued-offer";
        void Package(string path, string version)
        {
            Directory.CreateDirectory(path);
            string dll = Path.GetFileName(typeof(NoOp).Assembly.Location);
            File.Copy(typeof(NoOp).Assembly.Location, Path.Combine(path, dll));
            File.WriteAllText(Path.Combine(path, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                "id", id, "version", version, "runtime", "dotnet", "assembly", dll, "entryType", typeof(NoOp).FullName)));
        }
        try
        {
            Package(dirs.PluginDir(id), "1.0.0");
            host.State.Update(id, r => { r.Source = "local"; r.Enabled = true; r.Version = "1.0.0"; });
            host.Discover();
            host.LoadEnabled();
            Assert.True(host.Get(id).DotNetLoaded);
            string next = Path.Combine(home.Dir, "v2");
            Package(next, "2.0.0");
            host.Market.FetchJson = _ => PyDict.Of("plugins", new object[] { PyDict.Of("id", id, "version", offered,
                "runtime", "dotnet", "download", PyDict.Of("url","https://example.invalid/release.zip", "sha256", new string('1',64))) });
            host.Market.CheckUpdates(true);
            host.Market.InstallPackage(null, next, new PluginMarket.InstallOptions());
            Assert.Equal(newer ? offered : "", host.Get(id).UpdateAvailable);
            var row = Py.ListOr(host.Market.Rows(false).Get("plugins")).OfType<PyDict>().Single(x => Equals(x.Get("id"), id));
            Assert.Equal("1.0.0", row.Get("installedVersion"));
            Assert.Equal("2.0.0", row.Get("pendingVersion"));
            Assert.Equal(newer, row.Get("updatable"));
            host.Market.CheckUpdates(false);
            Assert.Equal(newer ? offered : "", host.InfoRow(host.Get(id)).Get("updateAvailable"));
            if (offered == "2.0.0")
                Assert.Contains(I18nCore.Tr("需重启"), Assert.Throws<ValueError>(() => host.Market.InstallFromMarket(null, id)).Message);
            else if (!newer)
                Assert.Contains("2.0.0", Assert.Throws<ValueError>(() => host.Market.InstallFromMarket(null, id)).Message);
            Assert.Equal("2.0.0", PluginManifest.LoadDir(Path.Combine(dirs.PluginsRoot, ".pending", id)).Version);
        }
        finally
        {
            host.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = oldDirs;
            PluginHooks.OnError = oldHook;
        }
    }
}
