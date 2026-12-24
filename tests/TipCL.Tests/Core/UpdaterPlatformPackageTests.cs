using System;
using System.IO;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(GlobalStateCollection.Name)]
public class UpdaterPlatformPackageTests
{
    [Fact]
    public void LinuxAppImageCanOnlyBeOfferedAndReusedOnMatchingLinux()
    {
        string previous = Utils.ROOT;
        var fetch = Updater.JsonFetcher;
        string root = Directory.CreateTempSubdirectory("tipcl-update-platform-").FullName;
        try
        {
            Utils.SetRoot(root);
            Config.Reset();
            const string version = "99.0.0";
            const string url = "https://updates.invalid/TIPCL-linux-x64.AppImage?asset=1#package";
            string cached = Path.Combine(root, "cache", "TipCL-" + version + ".bin");
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            File.WriteAllText(cached, "offline update package");
            string digest = Utils.Sha256File(cached);
            var incoming = PyDict.Of("version", version, "url", url, "sha256", digest);
            Updater.JsonFetcher = _ => incoming;
            bool supported = Utils.OS_NAME == "linux" && Utils.ARCH == "x64";
            var info = Updater.Check();
            Assert.Equal(supported, Py.Truthy(info["has_update"]));
            Assert.Equal(supported, Py.Truthy(info["ok"]));
            if (supported)
                Assert.Equal(cached, Updater.Download(info));
            else
            {
                Assert.Contains("github.com/wfwwq/TipCL/releases", Py.S(info["message"]));
                Assert.Throws<RuntimeError>(() => Updater.Download(info));
            }
            Assert.Equal("offline update package", File.ReadAllText(cached));
        }
        finally { Updater.JsonFetcher = fetch; Utils.SetRoot(previous); Config.Reset(); Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("TipCL-osx-arm64.dmg")]
    [InlineData("TipCL-win-x64.zip")]
    [InlineData("tipcl_99.0.0_amd64.deb")]
    [InlineData("TipCL.exe")]
    [InlineData("TipCL-test.bin")]
    [InlineData("https://github.com/wfwwq/TipCL/releases/download/v1.4.0/TipCL.exe")]
    public void OnlyStandalonePackagesReachTheAutomaticUpdater(string file)
    {
        string previous = Utils.ROOT;
        var fetch = Updater.JsonFetcher;
        string root = Directory.CreateTempSubdirectory("tipcl-release-format-").FullName;
        try
        {
            Utils.SetRoot(root); Config.Reset();
            const string version = "99.0.0";
            string cached = Path.Combine(root, "cache", "TipCL-" + version + ".bin");
            Directory.CreateDirectory(Path.GetDirectoryName(cached)!);
            File.WriteAllText(cached, "inert cached fixture");
            bool officialWpf = file.StartsWith("https://", StringComparison.Ordinal);
            string address = officialWpf ? file : "https://updates.invalid/" + file + "?source=feed";
            var incoming = PyDict.Of("version", version, "url", address, "sha256", Utils.Sha256File(cached));
            Updater.JsonFetcher = _ => incoming;
            bool supported = file.EndsWith(".bin", StringComparison.Ordinal) ||
                             file.EndsWith(".exe", StringComparison.Ordinal) && Utils.OS_NAME == "windows" && !officialWpf;
            var result = Updater.Check();
            Assert.Equal(supported, Py.Truthy(result["ok"]));
            Assert.Equal(supported, Py.Truthy(result["has_update"]));
            if (supported) Assert.Equal(cached, Updater.Download(result));
            else
            {
                Assert.Contains("github.com/wfwwq/TipCL/releases", Py.S(result["message"]));
                Assert.Throws<RuntimeError>(() => Updater.Download(result));
            }
            Assert.Equal("inert cached fixture", File.ReadAllText(cached));
        }
        finally { Updater.JsonFetcher = fetch; Utils.SetRoot(previous); Config.Reset(); Directory.Delete(root, true); }
    }
}
