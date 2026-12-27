using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class MarketVersionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MarketCannotSilentlyDowngradeButSameVersionRepairAndExplicitLocalRollbackStillWork(bool alreadyDownloaded)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var oldDirs = PluginAttachments.Dirs;
        var oldHook = PluginHooks.OnError;
        var host = new PluginManager(null, null, dirs);
        const string id = "upgrade-only";
        string target = dirs.PluginDir(id), incoming = Path.Combine(home.Dir, "package");
        void Package(string path, string version, string text)
        {
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                "id", id, "version", version, "runtime", "node", "main", "index.js")));
            File.WriteAllText(Path.Combine(path, "index.js"), text);
        }
        try
        {
            Package(target, "2.0.0", "// installed");
            Package(incoming, "1.0.0", "// older");
            host.State.Update(id, r =>
            {
                r.Enabled = false; r.Version = "2.0.0"; r.Source = "market"; r.GrantedPermissions.Add(PluginPermissions.System);
            });
            host.Discover();
            var market = new PluginMarket.InstallOptions { Source = "market" };
            // Catalog refreshed after the UI advertised an upgrade; never use a network transfer.
            host.Market.FetchJson = _ => PyDict.Of("plugins", new object[] { PyDict.Of("id", id, "version", "1.0.0",
                "download", PyDict.Of("url", "https://example.invalid/package.zip", "sha256", new string('1', 64))) });
            Exception? error = alreadyDownloaded
                // An intervening installation may have advanced after the catalog check.
                ? Record.Exception(() => host.Market.InstallPackage(null, incoming, market))
                : Record.Exception(() => host.Market.InstallFromMarket(null, id));
            Assert.Equal("2.0.0", PluginManifest.LoadDir(target).Version);
            Assert.Contains(I18nCore.Tr("已是最新版本"), Assert.IsType<ValueError>(error).Message);
            Assert.Equal("// installed", File.ReadAllText(Path.Combine(target, "index.js")));
            Assert.Equal("2.0.0", new PluginStateStore(dirs.StateFile).Get(id).Version);
            Package(incoming, "2.0.0", "// repaired");
            host.Market.InstallPackage(null, incoming, market);
            Assert.Equal("// repaired", File.ReadAllText(Path.Combine(target, "index.js")));
            Package(incoming, "1.0.0", "// explicit rollback");
            host.Market.InstallPackage(null, incoming, new PluginMarket.InstallOptions { Source = "local" });
            Assert.Equal("// explicit rollback", File.ReadAllText(Path.Combine(target, "index.js")));
            Assert.Equal("1.0.0", new PluginStateStore(dirs.StateFile).Get(id).Version);
            Assert.False(host.State.Get(id).Enabled);
        }
        finally
        {
            host.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = oldDirs;
            PluginHooks.OnError = oldHook;
        }
    }
}
