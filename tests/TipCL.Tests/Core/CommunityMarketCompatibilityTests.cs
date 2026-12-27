using System;
using System.IO;
using System.Linq;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class CommunityMarketCompatibilityTests
{
    [Theory]
    [InlineData("node", ">=9999", false)]
    [InlineData("node", "*", true)]
    // The Avalonia kernel can retain .NET packages without running them;
    // this predicate concerns the declared launcher-version range only.
    [InlineData("dotnet", "*", true)]
    public void OnlyAnInstallableReleaseCanBeAnUpdate(string runtime, string engine, bool compatible)
    {
        const string id = "market-candidate";
        var entry = PyDict.Of("id", id, "version", "2.0.0", "runtime", runtime,
            "engines", PyDict.Of("tipcl", engine),
            "download", PyDict.Of("url", "https://example.invalid/package.zip", "sha256", new string('1', 64)));
#if WPF_CLIENT_TESTS
        using var home = new TestHome();
        var dirs = new PluginDirs(home.Dir);
        var previousDirs = PluginAttachments.Dirs;
        var previousHook = PluginHooks.OnError;
        var host = new PluginManager(null, null, dirs);
        try
        {
            string directory = Directory.CreateDirectory(dirs.PluginDir(id)).FullName;
            File.WriteAllText(Path.Combine(directory, PluginManifest.FileName), PyJson.Dumps(PyDict.Of(
                "id", id, "runtime", "node", "main", "index.js", "version", "1.0.0")));
            host.Discover();
            var market = host.Market;
#else
        string temp = Directory.CreateTempSubdirectory("tipcl-market-").FullName;
        try
        {
            using var host = new PluginHost(new PluginDirs(temp));
            var market = new PluginMarket { InstalledVersionOf = _ => "1.0.0" };
#endif
            market.FetchJson = _ => PyDict.Of("plugins", new object[] { entry });
            var row = Py.ListOr(market.Rows(true).Get("plugins")).OfType<PyDict>().Single(x => Equals(x.Get("id"), id));
            Assert.Equal(compatible, row.Get("compatible"));
            Assert.Equal(compatible, row.Get("updatable"));
#if WPF_CLIENT_TESTS
            market.CheckUpdates(false);
            Assert.Equal(compatible ? "2.0.0" : "", host.InfoRow(host.Get(id)).Get("updateAvailable"));
#endif
            if (!compatible)
            {
                // Unverified synthetic entry: neither the old nor the new route downloads anything.
#if WPF_CLIENT_TESTS
                var error = Assert.Throws<ValueError>(() => market.InstallFromMarket(null, id));
#else
                var error = Assert.Throws<ValueError>(() => host.Management().PrepareMarket(entry));
#endif
                Assert.Contains(I18nCore.Tr("不兼容"), error.Message);
            }
        }
        finally
        {
#if WPF_CLIENT_TESTS
            host.Shutdown(TimeSpan.FromSeconds(1));
            PluginAttachments.Dirs = previousDirs;
            PluginHooks.OnError = previousHook;
#else
            Directory.Delete(temp, true);
#endif
        }
    }
}
