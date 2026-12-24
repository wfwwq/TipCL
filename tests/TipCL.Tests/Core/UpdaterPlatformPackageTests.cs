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
}
