using System;
using System.Collections.Generic;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

public sealed class MarketUpdateCompatibilityTests
{
    [Fact]
    public void IncompatibleCatalogRefreshClearsTheWpfInstalledOfferWithoutChangingIdentity()
    {
        const string id = "sample-e05";
        const string index = "https://example.invalid/synthetic-e05-index";
        using var home = new TipCL.Tests.TestHome();
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var config = Config.CONFIG;
        var before = config.data;
        long revision = config.revision;
        var dirs = new PluginDirs(home.Dir);
        var manager = new PluginManager(null, null, dirs);
        try
        {
            // An ordinary disabled local record, discovered from metadata alone.
            // There is no script, runtime activation, grant or package.
            string manifest = Path.Combine(Directory.CreateDirectory(dirs.PluginDir(id)).FullName, PluginManifest.FileName);
            File.WriteAllText(manifest, """{"id":"sample-e05","version":"1.0.0","name":"Synthetic","runtime":"node","main":"never-created.js"}""");
            manager.Discover();
            var plugin = Assert.IsType<PluginInstance>(manager.Get(id));
            Assert.NotNull(plugin.Manifest);
            var state = File.ReadAllBytes(dirs.StateFile);
            config.data = before.Copy();
            config.Set(PluginMarket.SettingIndexes, new List<object> { index });
            const string candidate = "2.0.0";
            string? offered = candidate;
            string? engine = null;
            manager.Market.FetchJson = url =>
            {
                Assert.Equal(index, url);
                var plugins = new List<object>();
                if (offered != null)
                {
                    var row = PyDict.Of("id", id, "version", offered, "verified", false,
                        "download", PyDict.Of("url", "unused-package", "sha256", new string('0', 64)));
                    if (engine != null) row["engines"] = PyDict.Of("tipcl", engine);
                    plugins.Add(row);
                }
                return PyDict.Of("schema", 1, "plugins", plugins);
            };

            Check("=" + PluginManager.TipclVersion, candidate, true);
            Check(">" + PluginManager.TipclVersion, "", false);
            Check(null, candidate, true); // Omitted engine metadata keeps existing behavior.
            offered = "1.0.0";
            Check(null, "", true);
            offered = null;
            Check(null, "", true);

            void Check(string? requirement, string expected, bool compatible)
            {
                engine = requirement;
                manager.Market.CheckUpdates(refresh: true);
                var info = manager.InfoRow(plugin);
                Assert.Equal(expected, info.Get("updateAvailable"));
                var response = manager.Market.Rows(refresh: false);
                Assert.Empty(Py.ListOr(response.Get("errors")));
                if (offered is null) Assert.Empty(Py.ListOr(response.Get("plugins")));
                else
                {
                    var row = Assert.IsType<PyDict>(Assert.Single(Py.ListOr(response.Get("plugins"))));
                    Assert.Equal(expected != "", Py.Truthy(row.Get("updatable")));
                    Assert.Equal(compatible, Py.Truthy(row.Get("compatible")));
                    Assert.False(Py.Truthy(row.Get("verified")));
                    Assert.Equal(index, row.Get("market"));
                }
                Assert.Equal("1.0.0", info.Get("version"));
                Assert.Equal("local", info.Get("source"));
                Assert.Empty(manager.Granted(id));
                Assert.False(Py.Truthy(info.Get("enabled")));
                Assert.False(manager.HostRunning);
                Assert.False(Directory.Exists(dirs.StagingRoot));
                Assert.Equal(state, File.ReadAllBytes(dirs.StateFile));
            }
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
            config.data = before;
            config.revision = revision;
        }
    }
}
