using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Plugins;
using TipCL.Pages.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginHostIsolationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyAnOwnedInstalledExtensionOffersAMarketplaceUpgrade(bool foreign)
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        string dir = Directory.CreateDirectory(dirs.PluginDir("sample")).FullName;
        File.WriteAllText(Path.Combine(dir, PluginManifest.FileName),
            """{"id":"sample","version":"1.0.0","runtime":"node","main":"main.js"}""");
        File.WriteAllText(dirs.StateFile, PyJson.Dumps(PyDict.Of("version", 1L, "plugins",
            PyDict.Of("sample", PyDict.Of("enabled", false, "managed", foreign)))));
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        try
        {
            manager.Discover();
            int fetches = 0;
            manager.Market.FetchJson = _ =>
            {
                fetches++;
                return PyDict.Of("plugins", new object[] { PyDict.Of("id", "sample", "version", "2.0.0",
                    "download", PyDict.Of("url", "https://example.invalid/pkg", "sha256", new string('1', 64))) });
            };
            if (foreign)
            {
                Assert.Throws<ValueError>(() => manager.Market.InstallFromMarket(null, "sample"));
                Assert.Equal(0, fetches);
            }
            var rows = manager.Market.Rows(true);
            var card = Py.ListOr(rows.Get("plugins")).OfType<PyDict>().Single(x => Equals(x.Get("id"), "sample"));
            Assert.Equal(!foreign, card.Get("updatable"));
            manager.Market.CheckUpdates(false);
            var installed = manager.InfoRow(manager.Get("sample"));
            Assert.Equal(foreign ? "" : "2.0.0", installed.Get("updateAvailable"));
            // Parse with the same STJ assembly as the net48 host; the net8 test
            // runner can bind a different JsonElement with the same full name.
            var from = typeof(PluginInfo).GetMethod(nameof(PluginInfo.From))!;
            var docType = from.GetParameters()[0].ParameterType.Assembly.GetType("System.Text.Json.JsonDocument")!;
            var parse = docType.GetMethods().Single(m => m.Name == "Parse" && m.GetParameters()[0].ParameterType == typeof(string));
            using var doc = (IDisposable)parse.Invoke(null, new object[] { PyJson.Dumps(installed), Type.Missing })!;
            var model = (PluginInfo)from.Invoke(null, new[] { docType.GetProperty("RootElement")!.GetValue(doc) })!;
            Assert.Equal(!foreign, model.UpdateAvailable);
            Assert.Equal("1.0.0", PluginManifest.LoadDir(dir).Version);
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
        }
    }

    [Fact]
    public void SharedHomeKeepsAvaloniaConsentAndHostBoundaryAcrossUnrelatedSaves()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var review = PyDict.Of("managed", true, "requiresConsent", true, "pinnedVersion", "1.0.0",
            "contentHash", new string('a', 64), "manifestHash", new string('b', 64), "hostMode", "isolated");
        File.WriteAllText(dirs.StateFile, PyJson.Dumps(PyDict.Of("version", 1L, "plugins",
            PyDict.Of("sample", review))));
        var store = new PluginStateStore(dirs.StateFile);
        store.Load();
        store.Update("unrelated", r => r.Enabled = false);
        var reopened = new PluginStateStore(dirs.StateFile);
        reopened.Load();
        var saved = reopened.Get("sample").ToDict();
        foreach (var kv in review) Assert.Equal(kv.Value, saved[kv.Key]);
        Assert.False(reopened.Get("unrelated").Enabled);
    }

    [Fact]
    public void SharedHomeCannotReloadReplaceOrReactivateAVerifiedPeerInstallation()
    {
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        Directory.CreateDirectory(dirs.PluginDir("sample"));
        File.WriteAllText(Path.Combine(dirs.PluginDir("sample"), PluginManifest.FileName),
            "{\"id\":\"sample\",\"name\":\"Example\",\"version\":\"1.0.0\",\"runtime\":\"node\",\"main\":\"main.js\"}");
        File.WriteAllText(dirs.StateFile, PyJson.Dumps(PyDict.Of("version", 1L, "plugins",
            PyDict.Of("sample", PyDict.Of("enabled", true, "managed", true, "hostMode", "isolated")))));
        var attachments = PluginAttachments.Dirs;
        var hook = PluginHooks.OnError;
        var manager = new PluginManager(null, null, dirs);
        try
        {
            manager.Discover();
            Assert.NotNull(manager.Get("sample").Manifest);
            Assert.Throws<ValueError>(() => manager.SetEnabled("sample", true));
            Assert.Throws<ValueError>(() => manager.Market.Uninstall("sample", true));
            Assert.Equal("unsupported", Assert.Throws<PluginRpcException>(() => manager.Reload("sample")).Code);
            Assert.Equal("unsupported", Assert.Throws<PluginRpcException>(() =>
                manager.Api.Invoke("sample", "plugin.reload", new PyDict())).Code);
            Assert.False(manager.HostRunning);
            Assert.True(manager.State.Get("sample").Enabled);
            Assert.True(Directory.Exists(dirs.PluginDir("sample")));
        }
        finally
        {
            manager.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = attachments;
            PluginHooks.OnError = hook;
        }
    }
}
