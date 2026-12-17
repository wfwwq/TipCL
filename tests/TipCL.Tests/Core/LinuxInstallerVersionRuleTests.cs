using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

#if !WPF_CLIENT_TESTS
[Collection(GlobalStateCollection.Name)]
#endif
public sealed class LinuxInstallerVersionRuleTests
{
    [Fact]
    public async Task LinuxInstallerUsesKernelReleaseForVersionGatedLibraries()
    {
        const string releaseFile = "/proc/sys/kernel/osrelease";
        if (!OperatingSystem.IsLinux() || !File.Exists(releaseFile)) return;
        string release = File.ReadAllText(releaseFile).Trim();
        Assert.NotEmpty(release);
        Assert.Equal(release, Utils.OS_VERSION);
        var home = Directory.CreateTempSubdirectory("tipcl-kernel-rule-");
        string previous = Utils.ROOT;
        try
        {
            Utils.SetRoot(home.FullName);
            Config.Reset();
            Config.CONFIG.Set("instances_dir", Path.Combine(home.FullName, "game"));
            Config.CONFIG.Set("shared_libraries", false);
            const string url = "https://libraries.minecraft.net/test/required/1/required-1.jar";
            const string name = "test:required:1";
            const string body = "inert tagged jar fixture";
            string digest = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

            PyDict Library(string id, string address, string version) =>
                PyDict.Of("name", id, "rules",
                    Py.L(PyDict.Of("action", "allow", "os",
                        PyDict.Of("name", "linux", "version", version))),
                    "downloads", PyDict.Of("artifact", PyDict.Of("url", address, "sha1", digest, "size", (long)body.Length)));

            var expected = Library(name, url, Regex.Escape(release) + "$");
            var excluded = Library("test:excluded:1", "https://libraries.minecraft.net/test/excluded/1/excluded-1.jar",
                Regex.Escape(release + "-does-not-match") + "$");
            var instance = Instances.CreateUniqueInstance("KernelRule");
            await using var replay = new LoaderInventoryTests.Replay(request => request == url ? body : null);
            new Installer(instance, new DownloadManager(1L))._install_libraries(
                PyDict.Of("libraries", Py.L(expected, excluded)), "1.20.1");
            Assert.Equal(url, Assert.Single(replay.Requests));
            string artifact = Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath(name));
            Assert.Equal(digest, Utils.Sha1File(artifact).ToLowerInvariant());
            Assert.False(File.Exists(Path.Combine(instance.LibrariesDir(), Utils.MavenArtifactPath("test:excluded:1"))));
        }
        finally { Utils.SetRoot(previous); Config.Reset(); home.Delete(true); }
    }
}
